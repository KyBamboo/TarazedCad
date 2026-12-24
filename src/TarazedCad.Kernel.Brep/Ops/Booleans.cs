using TarazedCad.Mathematics;

namespace TarazedCad.Kernel.Brep;

// Join, cut and intersect of two bodies.
//
// The same four moves as the split by a plane (PlaneSplit), with the second body in the plane's place:
//
//  1. Edges. Every edge of each body is cut where it passes through a face of the other body.
//  2. Faces. For every face of A and face of B that could meet, the curves in which their surfaces cut each other
//     are worked out and trimmed to the stretches inside both faces. Each stretch becomes one new edge, drawn into
//     both faces. Where an edge of one body already lies in a face of the other (a boss standing on a plate), that
//     edge itself is drawn into the face instead.
//  3. Each face's boundary pieces and the edges drawn into it are a map in its (u, v) plane; walking round the
//     regions of the map gives the pieces the face falls into (PlaneSplit does the walking).
//  4. Every piece is inside the other body, outside it, or lies in one of its faces (facing the same way or the
//     opposite way). Which pieces are kept decides the operation:
//        join        A outside B, B outside A, and where faces coincide facing the same way one of the two
//        intersect   A inside B, B inside A, and the same
//        cut A − B   A outside B, B inside A turned inside out, and A's pieces lying against B face to face
//
// Bodies that touch are joined up first: corners at the same place become one corner, an edge is divided where any
// corner lies on it, and where edge pieces of the two bodies then run along each other, one edge is used for both.
// Faces of the two bodies on one surface (two flat faces in a plane, a pin's side in its hole) have their boundaries
// drawn into each other, in place of step 2. If the pieces kept leave four faces meeting in one edge (two parts
// touching along a line and nothing more), each pair with material between it gets the edge to itself.
//
// Faces that only touch (a post lying on a plate) are cut along the line they share like faces that cross; the
// tidying at the end (Unify) takes the extra edge out again wherever both sides of it are kept.
//
// What is covered: flat faces against anything Sections can cut; curved faces against each other when they share an
// axis (a bore in a boss, a countersink), are cylinders with parallel axes, two spheres, two cylinders of one size
// whose axes cross, or one is a cylinder or cone passing through the other, right through or in part; faces on the
// same surface. Everything else is refused with a KernelException, as is any result that does not come out as a
// proper closed solid; the combined kernel then lets OpenCascade do the operation.

/// <summary>Booleans of two shapes of the Tarazed kernel.</summary>
internal static partial class Booleans
{
    private static KernelException NotYet(string what) => new($"The Tarazed kernel cannot combine these bodies yet: {what}.");

    private enum Where { Outside, Inside, OnSame, OnOpposite }

    /// <summary>
    /// The corners of the two bodies and the points found since, in the cells of a grid: the corner at a place
    /// (the first one put there, when several are within reach), and the corners in a box.
    /// </summary>
    private sealed class Corners
    {
        private readonly Dictionary<(int, int, int), List<(Vertex V, int Order)>> _cells = new();
        private readonly Vec3d _origin;
        private readonly double _cell, _reach;
        private int _count;

        /// <param name="reach">Two points this close are one corner.</param>
        public Corners(Box3d box, int expected, double reach)
        {
            _origin = box.Min; _reach = reach;
            _cell = Math.Max(8 * reach, box.Diagonal / Math.Max(1, Math.Cbrt(expected)));
        }

        private int Index(double v, double origin) => (int)Math.Floor((v - origin) / _cell);

        public void Add(Vertex v)
        {
            var key = (Index(v.P.X, _origin.X), Index(v.P.Y, _origin.Y), Index(v.P.Z, _origin.Z));
            if (!_cells.TryGetValue(key, out var list)) _cells[key] = list = new List<(Vertex, int)>(2);
            list.Add((v, _count++));
        }

        /// <summary>The corner within reach of p that was put in first, or null.</summary>
        public Vertex? Find(Vec3d p)
        {
            Vertex? best = null; int order = int.MaxValue;
            for (int x = Index(p.X - _reach, _origin.X); x <= Index(p.X + _reach, _origin.X); x++)
                for (int y = Index(p.Y - _reach, _origin.Y); y <= Index(p.Y + _reach, _origin.Y); y++)
                    for (int z = Index(p.Z - _reach, _origin.Z); z <= Index(p.Z + _reach, _origin.Z); z++)
                        if (_cells.TryGetValue((x, y, z), out var list))
                            foreach (var (v, o) in list)
                                if (o < order && Vec3d.Distance(v.P, p) <= _reach) { best = v; order = o; }
            return best;
        }

        /// <summary>The corners in the box widened by pad all round, in the order they were put in.</summary>
        public List<Vertex> Within(Box3d box, double pad)
        {
            var found = new List<(Vertex V, int Order)>();
            int x0 = Index(box.Min.X - pad, _origin.X), x1 = Index(box.Max.X + pad, _origin.X), y0 = Index(box.Min.Y - pad, _origin.Y), y1 = Index(box.Max.Y + pad, _origin.Y),
                z0 = Index(box.Min.Z - pad, _origin.Z), z1 = Index(box.Max.Z + pad, _origin.Z);
            bool In(Vec3d p) => p.X >= box.Min.X - pad && p.X <= box.Max.X + pad && p.Y >= box.Min.Y - pad && p.Y <= box.Max.Y + pad && p.Z >= box.Min.Z - pad && p.Z <= box.Max.Z + pad;
            // (A box that covers more cells than are in use is looked through cell by cell in use.)
            if ((double)(x1 - x0 + 1) * (y1 - y0 + 1) * (z1 - z0 + 1) > _cells.Count)
            {
                foreach (var list in _cells.Values) foreach (var entry in list) if (In(entry.V.P)) found.Add(entry);
            }
            else
                for (int x = x0; x <= x1; x++)
                    for (int y = y0; y <= y1; y++)
                        for (int z = z0; z <= z1; z++)
                            if (_cells.TryGetValue((x, y, z), out var list))
                                foreach (var entry in list) if (In(entry.V.P)) found.Add(entry);
            found.Sort((p, q) => p.Order.CompareTo(q.Order));
            return found.Select(x => x.V).ToList();
        }
    }

    /// <summary>One face of one of the two bodies, with the map its pieces are found from.</summary>
    private sealed class Side
    {
        public required Face Face; public required bool OfA; public required Box3d Box;
        /// <summary>The face's own outline in (u, v), as a polygon.</summary>
        public required List<(Vec2d A, Vec2d B)> Outline;
        /// <summary>The same outline with the curves its sides are chords of, for "is this point in the face" (true to the curves: see PlaneSplit.Inside).</summary>
        public required List<PlaneSplit.Chord> Chords;
        public Vec2d Centre; public double ULo, UHi, VLo, VHi;
        public readonly List<PlaneSplit.Node> Nodes = new(); public readonly List<PlaneSplit.Half> Halves = new();
        public bool Cut;
        /// <summary>The cut edges that are a side of one of the face's pieces (set when the pieces are made): a cut drawn into the face that is not among them was a loose end and was dropped.</summary>
        public HashSet<Edge>? KeptCuts;
        /// <summary>The boundary loops as they stand in the map (on pieces and shared edges), and whether any edge in them is not the face's own.</summary>
        public readonly List<List<PlaneSplit.Half>> Boundary = new();
        public bool Changed;
        /// <summary>Faces of the other body lying on the same surface, and whether they face the same way.</summary>
        public readonly List<(Side Other, bool Same)> Coplanar = new();
        public Surface S => Face.Surface;
        /// <summary>The nets of points made over the face so far, by how many cells (see <see cref="Net"/>): made once, asked for many times.</summary>
        public Dictionary<int, (List<Vec3d> Points, double Reach)>? Nets;
    }

    /// <param name="touchOnly">
    /// Set where the caller knows that the two bodies do no more than touch, and only in faces that lie on one
    /// and the same surface (two bars cut off on one plane, to be joined there). No pair of other faces is then
    /// asked where it cuts: none does, and the surfaces such faces lie on can meet in curves that are hard to
    /// follow and beside the point (a ring and a cylinder that end on the same cut).
    /// </param>
    /// <param name="onlyCutter">
    /// Set where the caller knows that this one face of the second body is all of it that reaches the first (a
    /// block set against a plane to cut a bar off on it: its other five faces stand clear). No other face of the
    /// second body is then asked where it cuts the first, and none of its edges where it passes through. Asking
    /// costs a search along every free-form face whose box the block's faces reach into, which, for a block that
    /// stands at a slant, is most of them.
    /// </param>
    public static List<Solid> Run(BrepShape a, BrepShape b, BooleanOp op, bool touchOnly = false, Face? onlyCutter = null)
    {
        var boxA = Bounds.Of(a); var boxB = Bounds.Of(b);
        var all = boxA; all.Add(boxB);
        double size = Math.Max(1, all.Diagonal), tol = 1e-8 * size;
        var kernel = (BrepKernel)a.Kernel;

        // Points found more than once (an edge of A through a face of B is met from both faces at that edge, and
        // again as the end of the cut curves there) have to be one vertex: every new point is looked up here first.
        // Corners of the two bodies at the same place are one corner: the first one met stands for the others.
        // (Kept in the cells of a grid: a body made from a mesh has tens of thousands of corners, and looking through
        // all of them for every point takes minutes.)
        var edgesOfBoth = a.Edges().Concat(b.Edges()).ToList();
        var known = new Corners(all, 2 * edgesOfBoth.Count, 8 * tol);
        var standsFor = new Dictionary<Vertex, Vertex>(ReferenceEqualityComparer.Instance);
        foreach (var e in edgesOfBoth)
            foreach (var v in new[] { e.V0, e.V1 })
            {
                if (standsFor.ContainsKey(v)) continue;
                var found = known.Find(v.P);
                if (found == null) known.Add(found = v);
                standsFor[v] = found;
            }
        Vertex Rep(Vertex v) => standsFor.TryGetValue(v, out var r) ? r : v;
        Vertex At(Vec3d p)
        {
            if (known.Find(p) is { } there) return there;
            var made = new Vertex(p);
            known.Add(made);
            return made;
        }

        Side SideOf(Face f, bool ofA)
        {
            var outline = f.Loops.SelectMany(PlaneSplit.Polygon).ToList();
            var s = new Side { Face = f, OfA = ofA, Box = Bounds.Of(new BrepShape(kernel, new[] { new Solid(new[] { f }) })), Outline = outline, Chords = f.Loops.SelectMany(PlaneSplit.Chords).ToList() };
            s.ULo = outline.Min(x => x.A.X); s.UHi = outline.Max(x => x.A.X); s.VLo = outline.Min(x => x.A.Y); s.VHi = outline.Max(x => x.A.Y);
            s.Centre = new Vec2d(0.5 * (s.ULo + s.UHi), 0.5 * (s.VLo + s.VHi));
            return s;
        }
        var sidesA = a.Faces.Select(f => SideOf(f, true)).ToList(); var sidesB = b.Faces.Select(f => SideOf(f, false)).ToList();

        bool Overlap(Box3d p, Box3d q) =>
            p.Min.X <= q.Max.X + 100 * tol && q.Min.X <= p.Max.X + 100 * tol && p.Min.Y <= q.Max.Y + 100 * tol && q.Min.Y <= p.Max.Y + 100 * tol && p.Min.Z <= q.Max.Z + 100 * tol && q.Min.Z <= p.Max.Z + 100 * tol;
        // Is the point (known to be on the face's surface) inside the face, or within a hair of its boundary?
        bool In(Side s, Vec3d p) { var uv = s.S.Inverse(p, s.Centre); return PlaneSplit.Inside(s.Chords, uv); }
        bool NearEdge(Side s, Vec3d p)
        {
            foreach (var l in s.Face.Loops)
                foreach (var c in l.Coedges)
                {
                    if (c.Edge.IsDegenerate) { if (Vec3d.Distance(c.Edge.V0.P, p) <= 20 * tol) return true; continue; }
                    if (!Bounds.Of(c.Edge).Contains(p, 20 * tol)) continue;
                    double t = Math.Clamp(c.Edge.Curve!.ParamOf(p, 0.5 * (c.Edge.T0 + c.Edge.T1)), c.Edge.T0, c.Edge.T1);
                    if (Vec3d.Distance(c.Edge.Curve.At(t), p) <= 20 * tol) return true;
                }
            return false;
        }
        bool OnSurface(Surface s, Vec3d p, Vec2d near) { var uv = s.Inverse(p, near); return Vec3d.Distance(s.At(uv.X, uv.Y), p) <= 20 * tol; }

        // Faces of the two bodies lying on one and the same surface (two flat faces in a plane, a pin's side in its
        // hole), and whether they face the same way.
        var shared = new List<(Side A, Side B, bool Same)>();
        foreach (var sa in sidesA)
            foreach (var sb in sidesB)
            {
                if (!Overlap(sa.Box, sb.Box) || !OneSurface(sa, sb, tol)) continue;
                var at = sa.S.At(sa.Centre.X, sa.Centre.Y);
                var there = sb.S.Inverse(at, sb.Centre);
                shared.Add((sa, sb, Vec3d.Dot(sa.Face.Outward(sa.Centre.X, sa.Centre.Y), sb.Face.Outward(there.X, there.Y)) > 0));
            }
        // On a shared curved surface an edge of one face can cross the seam of the other, where no third face is
        // there to cut it: a corner is made at such a crossing, which then divides both the edge and the seam.
        void SeamCrossings()
        {
            foreach (var (sa, sb, _) in shared)
                foreach (var (x, y) in new[] { (sa, sb), (sb, sa) })
                {
                    if (x.S is PlaneSurface) continue;
                    var all = x.Face.Loops.SelectMany(l => l.Coedges).Where(c => !c.Edge.IsDegenerate).ToList();
                    foreach (var seam in all.Where(c => c.Forward && all.Count(o => ReferenceEquals(o.Edge, c.Edge)) == 2).Select(c => c.Edge))
                        foreach (var e in y.Face.Loops.SelectMany(l => l.Coedges).Select(c => c.Edge).Where(e => !e.IsDegenerate).Distinct(ReferenceEqualityComparer.Instance).Cast<Edge>())
                        {
                            // How far the edge's point lies to one side of the seam, measured within the surface.
                            (double Tau, double Off) Beside(double t)
                            {
                                var p = e.Curve!.At(t);
                                double tau = Math.Clamp(seam.Curve!.ParamOf(p, 0.5 * (seam.T0 + seam.T1)), seam.T0, seam.T1);
                                var on = seam.Curve.At(tau);
                                var uv = x.S.Inverse(on, x.Centre);
                                return (tau, Vec3d.Dot(p - on, Vec3d.Cross(x.S.Normal(uv.X, uv.Y, x.Centre.Y), seam.Curve.Deriv(tau).Normalized())));
                            }
                            var steps = new List<double>();
                            for (int i = 0; i <= 64; i++) steps.Add(e.T0 + (e.T1 - e.T0) * i / 64);
                            // An edge running along the seam does not cross it.
                            if (steps.All(t => Math.Abs(Beside(t).Off) <= 8 * tol)) continue;
                            foreach (double t in Geo.Roots(steps, t => Beside(t).Off))
                            {
                                var p = e.Curve!.At(t);
                                double tau = Beside(t).Tau;
                                if (Vec3d.Distance(seam.Curve!.At(tau), p) <= 8 * tol) At(p);
                            }
                        }
                }
        }

        StageClock.Inner("cutting: faces on one surface (OneSurface)");
        // The faces and edges the two bodies have in common: the very same face or edge in both (the one body was
        // made from the other). See where the faces' curves are worked out, and where edges are cut.
        var inBoth = new HashSet<Face>(a.Faces, ReferenceEqualityComparer.Instance);
        inBoth.IntersectWith(b.Faces);
        var edgesInBoth = new HashSet<Edge>(ReferenceEqualityComparer.Instance);
        if (inBoth.Count > 0) { edgesInBoth.UnionWith(a.Edges()); edgesInBoth.IntersectWith(b.Edges()); }
        static bool Fitted(Surface s) => s is not (PlaneSurface or CylinderSurface or SphereSurface or TorusSurface or ConeSurface);

        // The curves in which the faces of the two bodies cut each other, worked out before anything is divided:
        // where two curves of one pair of faces cross each other (two pipes of one size) a corner is needed, and an
        // edge that passes through that very point (a seam) must be divided there with the others.
        var meets = new Dictionary<(Side, Side), (List<Curve3> Curves, List<Vec3d> Cross)>();
        foreach (var sa in sidesA)
            foreach (var sb in sidesB)
            {
                KernelWork.Check(); // (a long cut of two spline bodies stops here when it is no longer wanted)
                if (!Overlap(sa.Box, sb.Box) || shared.Any(x => ReferenceEquals(x.A, sa) && ReferenceEquals(x.B, sb))) continue;
                if (touchOnly || onlyCutter != null && !ReferenceEquals(sb.Face, onlyCutter)) { meets[(sa, sb)] = (new List<Curve3>(), new List<Vec3d>()); continue; }
                // A flat face does not cut a face whose box lies wholly to one side of its plane. (The boxes of the
                // two can overlap all the same, a flat face that stands at a slant having a box as large as a room;
                // and finding out the long way that a free-form face is not cut costs as much as cutting it.)
                if (Beside(sa, sb) || Beside(sb, sa)) { meets[(sa, sb)] = (new List<Curve3>(), new List<Vec3d>()); continue; }
                // A face that is a face of both bodies (the very same face: one body was made from the other, and
                // this face was left as it was) is not cut by any face of either: the two are faces of one sound
                // body, and the faces of a sound body do not cut each other.
                if (inBoth.Contains(sa.Face) || inBoth.Contains(sb.Face)) { meets[(sa, sb)] = (new List<Curve3>(), new List<Vec3d>()); continue; }
                // A fitted face (one whose curve with another is searched for, not worked out) that is certainly
                // clear of the other face has no curve with it: found out by the two faces' nets of points
                // (Apart), which costs a hundredth of the search that would find nothing. (The boxes of two
                // faces that wind round one axis, the flanks of a thread, overlap from end to end of it.)
                if ((Fitted(sa.S) || Fitted(sb.S)) && Apart(sa, sb, 2)) { meets[(sa, sb)] = (new List<Curve3>(), new List<Vec3d>()); continue; }
                var crossAt = new List<Vec3d>();
                List<Curve3> curves;
                try { curves = Meet(sa, sb, tol, crossAt); }
                // A pair of surfaces whose curve cannot be followed is no obstacle when the two faces are nowhere
                // near each other (their boxes overlap readily in a body that lies at a slant).
                // Nor when one of the faces lies wholly on one side of the other's surface: they may touch (in a
                // point: the round along one edge and the round that carries on from it bent the other way share
                // one corner, where both leave the flat face between them), but they do not cut each other.
                catch (KernelException) when (Apart(sa, sb) || OnOneSide(sa, sb, tol) || OnOneSide(sb, sa, tol)) { curves = new List<Curve3>(); crossAt.Clear(); }
                meets[(sa, sb)] = (curves, crossAt);
                foreach (var point in crossAt) At(point);
            }

        bool Beside(Side flat, Side other)
        {
            if (flat.S is not PlaneSurface plane) return false;
            Vec3d o = plane.At(0, 0), n = plane.Normal(0, 0);
            int above = 0, below = 0;
            for (int k = 0; k < 8; k++)
            {
                var corner = new Vec3d((k & 1) == 0 ? other.Box.Min.X : other.Box.Max.X, (k & 2) == 0 ? other.Box.Min.Y : other.Box.Max.Y, (k & 4) == 0 ? other.Box.Min.Z : other.Box.Max.Z);
                double d = Vec3d.Dot(corner - o, n);
                if (d > 20 * tol) above++; else if (d < -20 * tol) below++;
            }
            return above == 8 || below == 8;
        }

        StageClock.Inner("cutting: where pairs of faces meet (Meet)");
        // ---- 1. edges: cut where they pass through a face of the other body ----
        var cuts = new Dictionary<Edge, List<(double T, Vertex V)>>(ReferenceEqualityComparer.Instance);
        void CutEdges(BrepShape shape, List<Side> others, HashSet<Edge>? only = null)
        {
            foreach (var e in shape.Edges())
            {
                if (e.IsDegenerate || only != null && !only.Contains(e)) continue;
                // An edge of both bodies passes through no face of either (each is a sound body, and no face of a
                // sound body passes through one of its edges).
                if (edgesInBoth.Contains(e)) continue;
                Box3d box;
                // A straight edge and an arc have their boxes exactly. (A rim circle padded by guesswork reaches a
                // long way up the side of its cylinder, and every face there would be searched for crossings.)
                if (e.Curve is Line3 or Ellipse3) box = Bounds.Of(e);
                else
                {
                    box = Box3d.Empty;
                    for (int k = 0; k <= 16; k++) box.Add(e.Curve!.At(e.T0 + (e.T1 - e.T0) * k / 16));
                    // A curve bulges past its sample points by at most the sample spacing.
                    double pad = Vec3d.Distance(box.Min, box.Max) / 8;
                    box.Min -= new Vec3d(pad, pad, pad); box.Max += new Vec3d(pad, pad, pad);
                }
                var list = new List<(double T, Vertex V)>();
                foreach (var o in others)
                {
                    if (!Overlap(box, o.Box)) continue;
                    // (Nor does an edge of the one body pass through a face that is a face of both: that face is
                    // a face of the edge's own body.)
                    if (inBoth.Contains(o.Face)) continue;
                    // An edge certainly clear of a fitted face does not pass through it: by the face's net of
                    // points and points along the edge, as for two faces (Apart).
                    if (Fitted(o.S) && EdgeApart(e, o)) continue;
                    // An edge lying in the surface does not pass through it.
                    if (Enumerable.Range(0, 9).All(k => OnSurface(o.S, e.Curve!.At(e.T0 + (e.T1 - e.T0) * k / 8), o.Centre))) continue;
                    foreach (double t in Crossings(e, o, tol))
                    {
                        var p = e.Curve!.At(t);
                        if (!In(o, p) && !NearEdge(o, p)) continue;
                        // A crossing at an end of the edge is that end's own vertex, not a cut.
                        if (Vec3d.Distance(p, e.V0.P) <= 8 * tol || Vec3d.Distance(p, e.V1.P) <= 8 * tol) continue;
                        // An edge that only touches the face there is divided all the same: it does no harm, and if
                        // the faces lie against each other along a line through that point, the line needs the corner.
                        // (Where it touches, the place is found only to the root of the tolerance: a straight edge
                        // that lies along a round a nanometre off true is "met" two ten-thousandths of a millimetre
                        // to either side of where they touch. If a corner of the face lies on the edge within that
                        // reach, it is the place: the tool of a round has its corner exactly there, and a second
                        // corner beside it leaves a scrap of edge between the two that belongs to nothing.)
                        Vertex? touched = null;
                        {
                            var uv = o.S.Inverse(p, o.Centre);
                            var along = e.Curve.Deriv(t);
                            if (along.Length > 0 && Math.Abs(Vec3d.Dot(along.Normalized(), o.S.Normal(uv.X, uv.Y))) <= 1e-2)
                            {
                                double reach = 2 * Math.Sqrt(size * tol), nearest = double.MaxValue;
                                foreach (var corner in o.Face.Loops.SelectMany(l => l.Coedges).Select(c => Rep(c.Forward ? c.Edge.V0 : c.Edge.V1)))
                                {
                                    double far = Vec3d.Distance(corner.P, p);
                                    if (far > reach || far >= nearest) continue;
                                    double on = Math.Clamp(e.Curve.ParamOf(corner.P, t), e.T0, e.T1);
                                    if (Vec3d.Distance(e.Curve.At(on), corner.P) > 8 * tol) continue;
                                    touched = corner; nearest = far;
                                }
                                // (Or it is the edge's own end that lies in the face: the arc a round's tool ends in
                                // at a mitre sets off along the face beside it, and is "met" again a hair further on.)
                                foreach (var end in new[] { e.V0, e.V1 })
                                {
                                    double far = Vec3d.Distance(end.P, p);
                                    if (far > reach || far >= nearest) continue;
                                    var foot = o.S.Inverse(end.P, o.Centre);
                                    if (Vec3d.Distance(o.S.At(foot.X, foot.Y), end.P) > 8 * tol) continue;
                                    touched = Rep(end); nearest = far;
                                }
                            }
                        }
                        // (A corner that is the edge's own end is no cut.)
                        if (touched != null && (ReferenceEquals(touched, Rep(e.V0)) || ReferenceEquals(touched, Rep(e.V1)))) continue;
                        var v = touched ?? At(p);
                        if (list.Any(x => ReferenceEquals(x.V, v))) continue;
                        // The cut is where the corner is. The corner may be one that was there already, a hair
                        // from the crossing as found (a touch is found less closely than a crossing), and an edge
                        // piece must end on its corner, not beside it.
                        double where = e.Curve.ParamOf(v.P, t);
                        list.Add((where > e.T0 && where < e.T1 && (touched != null || Vec3d.Distance(e.Curve.At(where), v.P) <= Vec3d.Distance(p, v.P)) ? where : t, v));
                    }
                }
                if (list.Count > 0) cuts[e] = list;
            }
        }
        // (Bodies that only touch in faces on one surface: no edge of either passes through any other face of the
        // other. And of a body with one face that cuts, only that face is passed through.)
        // (Of a body with one face that cuts, only that face is passed through, and none of its edges passes through
        // the other. Of bodies that only touch in faces on one surface, only the edges of those faces can pass
        // through a face of the other: where the two outlines cross.)
        if (onlyCutter != null) CutEdges(a, sidesB.Where(s => ReferenceEquals(s.Face, onlyCutter)).ToList());
        else if (touchOnly)
        {
            HashSet<Edge> Of(IEnumerable<Side> sides)
            {
                var set = new HashSet<Edge>(ReferenceEqualityComparer.Instance);
                foreach (var side in sides) foreach (var l in side.Face.Loops) foreach (var c in l.Coedges) set.Add(c.Edge);
                return set;
            }
            CutEdges(a, sidesB, Of(shared.Select(x => x.A)));
            CutEdges(b, sidesA, Of(shared.Select(x => x.B)));
        }
        else { CutEdges(a, sidesB); CutEdges(b, sidesA); }
        SeamCrossings();
        // Any corner lying on an edge divides it as well: a corner of the other body (the bodies meet edge to corner,
        // or edge along edge, where each edge is divided at the other's ends), or the cut just made in an edge of the
        // other body that crosses this one.
        foreach (var e in a.Edges().Concat(b.Edges()))
        {
            if (e.IsDegenerate) continue;
            cuts.TryGetValue(e, out var list);
            double middle = 0.5 * (e.T0 + e.T1);
            var reach = Box3d.Empty;
            var along = new Vec3d[17];
            for (int k = 0; k <= 16; k++) reach.Add(along[k] = e.Curve!.At(e.T0 + (e.T1 - e.T0) * k / 16));
            double pad = Vec3d.Distance(reach.Min, reach.Max) / 8 + 8 * tol;
            Vertex end0 = Rep(e.V0), end1 = Rep(e.V1);
            bool straight = e.Curve is Line3;
            foreach (var w in known.Within(reach, pad))
            {
                if (ReferenceEquals(w, end0) || ReferenceEquals(w, end1) || (list != null && list.Any(x => ReferenceEquals(x.V, w)))) continue;
                // (A curved edge's box is mostly empty, a helix's holds the whole shaft: the corner must be near one
                // of the edge's sixteen stretches before the nearest point of the curve is looked for.)
                if (!straight && !Validity.NearAStretch(along, w.P, 8 * tol)) continue;
                double t = e.Curve!.ParamOf(w.P, middle);
                if (!(t > e.T0 && t < e.T1) || Vec3d.Distance(e.Curve.At(t), w.P) > 8 * tol) continue;
                if (Vec3d.Distance(w.P, e.V0.P) <= 8 * tol || Vec3d.Distance(w.P, e.V1.P) <= 8 * tol) continue;
                (list ??= cuts[e] = new()).Add((t, w));
            }
            list?.Sort((p, q) => p.T.CompareTo(q.T));
        }
        var pieces = new Dictionary<Edge, List<Edge>>(ReferenceEqualityComparer.Instance);
        List<Edge> PiecesOf(Edge e)
        {
            if (pieces.TryGetValue(e, out var done)) return done;
            var list = new List<Edge>();
            cuts.TryGetValue(e, out var at);
            if (at == null && ReferenceEquals(Rep(e.V0), e.V0) && ReferenceEquals(Rep(e.V1), e.V1)) list.Add(e);
            else
            {
                var ts = new List<double> { e.T0 }; var vs = new List<Vertex> { Rep(e.V0) };
                foreach (var (t, v) in at ?? new()) { ts.Add(t); vs.Add(v); }
                ts.Add(e.T1); vs.Add(Rep(e.V1));
                for (int i = 0; i + 1 < ts.Count; i++) list.Add(e.Part(ts[i], ts[i + 1], vs[i], vs[i + 1]));
            }
            return pieces[e] = list;
        }

        // Where an edge piece of B runs exactly along an edge piece of A (same ends, same middle), A's piece is
        // used in B's faces too, so that the bodies are joined there and not merely touching.
        var twin = new Dictionary<Edge, (Edge Of, bool SameWay)>(ReferenceEqualityComparer.Instance);
        // (How far B's piece strays from A's along it, where that is more than a body's check allows an edge to be
        // off its face: see below.)
        var strays = new Dictionary<Edge, double>(ReferenceEqualityComparer.Instance);
        var piecesA = a.Edges().Where(e => !e.IsDegenerate).SelectMany(PiecesOf).ToList();
        foreach (var eb in b.Edges())
        {
            if (eb.IsDegenerate) continue;
            foreach (var pb in PiecesOf(eb))
                foreach (var pa in piecesA)
                {
                    bool along = ReferenceEquals(pa.V0, pb.V0) && ReferenceEquals(pa.V1, pb.V1), against = ReferenceEquals(pa.V0, pb.V1) && ReferenceEquals(pa.V1, pb.V0);
                    if (!along && !against) continue;
                    double ra = pa.T1 - pa.T0, rb = pb.T1 - pb.T0;
                    var mid = pb.Curve!.At(pb.T0 + 0.5 * rb);
                    double off = Vec3d.Distance(pa.Curve!.At(Math.Clamp(pa.Curve.ParamOf(mid, pa.T0 + 0.5 * ra), pa.T0, pa.T1)), mid);
                    // (Or further apart than that, if they are no further apart than a ten-thousandth of a
                    // millimetre at five places along them: two outlines in one plane that agree to that from one
                    // corner to the next and are not quite one curve, as the two sections of a bar's two halves
                    // cut on one plane are on the side of the bend where they all but agree. Left as two, they
                    // have a face between them that no mesh has a triangle for and that OpenCascade, which works
                    // to that same ten-thousandth, takes for no face at all. What they are apart is kept as the
                    // piece's slack, below.)
                    double wide = Math.Max(100 * tol, 1e-4);
                    if (off > wide) continue;
                    if (off > 20 * tol)
                    {
                        bool along5 = true;
                        foreach (double part in new[] { 0.1, 0.3, 0.7, 0.9 })
                        {
                            var at = pb.Curve.At(pb.T0 + part * rb);
                            double there = pa.Curve.ParamOf(at, pa.T0 + (along ? part : 1 - part) * ra);
                            if (Vec3d.Distance(pa.Curve.At(Math.Clamp(there, pa.T0, pa.T1)), at) > wide) { along5 = false; break; }
                        }
                        if (!along5) continue;
                    }
                    if (ReferenceEquals(pa.V0, pa.V1))
                    {
                        // Closed pieces have the same end either way: the quarter point tells which way B's runs.
                        double tq = pa.Curve.ParamOf(pb.Curve.At(pb.T0 + 0.25 * rb), pa.T0 + 0.25 * ra);
                        along = Math.Abs(tq - (pa.T0 + 0.25 * ra)) < 0.2 * ra;
                    }
                    twin[pb] = (pa, along);
                    double stray = 0;
                    foreach (double part in new[] { 0.1, 0.3, 0.5, 0.7, 0.9 })
                    {
                        var at = pb.Curve.At(pb.T0 + part * rb);
                        stray = Math.Max(stray, Vec3d.Distance(pa.Curve.At(Math.Clamp(pa.Curve.ParamOf(at, pa.T0 + (along ? part : 1 - part) * ra), pa.T0, pa.T1)), at));
                    }
                    if (stray > 4 * tol) strays[pa] = Math.Max(stray, strays.GetValueOrDefault(pa));
                    break;
                }
        }
        // Two pieces are taken for one up to twice as far apart as a body's own check lets an edge be from its face
        // (where two outlines in one plane part company as gently as a ring's section leaves a cylinder's, the last
        // stretch before they are apart for good is of that kind: 0.2 mm long and four millionths of a millimetre
        // wide, on a bar 25 mm long). A's piece, put into B's faces, then lies that far off them, and the joined body
        // failed its check for an edge that was where it was meant to be. Such a piece is given the gap as its slack
        // (see Edge.Slack), half as much again for the places between the five where it was measured.
        foreach (var (pa, stray) in strays)
        {
            var loose = new Edge(pa.Curve, pa.T0, pa.T1, pa.V0, pa.V1, Math.Max(pa.Slack, 1.5 * stray));
            foreach (var list in pieces.Values)
                for (int i = 0; i < list.Count; i++)
                    if (ReferenceEquals(list[i], pa)) list[i] = loose;
            foreach (var pb in twin.Where(x => ReferenceEquals(x.Value.Of, pa)).Select(x => x.Key).ToList()) twin[pb] = (loose, twin[pb].SameWay);
        }

        StageClock.Inner("cutting: edges cut by faces");
        // ---- the map of every face: its boundary, on the pieces of its edges ----
        PlaneSplit.Node NodeAt(Side s, Vertex v, Vec2d uv)
        {
            foreach (var x in s.Nodes)
                if (ReferenceEquals(x.V, v) && Vec2d.Distance(x.Uv, uv) <= 1e-7 * (1 + uv.Length)) return x;
            // The same corner a hair away on the map: a cut curve that is a fitted spline ends within the tolerance
            // of its corner in space, which on the map can be more than the hair allowed above (measured: 1.7e-7
            // where 1.6e-7 was allowed). Taken for a place of its own, the cut would hang loose at that end and be
            // dropped as a slit, and the face stay undivided. It is the corner's own place if it is no further from
            // it in space than corners are told apart at all. (Not the same place: the other side of a seam, a
            // whole turn away, and another way into a pole.)
            foreach (var x in s.Nodes)
            {
                if (!ReferenceEquals(x.V, v)) continue;
                var apart = x.Uv - uv;
                if (apart.Length > 1e-3) continue;
                s.S.Eval(uv.X, uv.Y, out _, out var su, out var sv);
                if ((su * apart.X + sv * apart.Y).Length <= 100 * tol) return x;
            }
            var made = new PlaneSplit.Node { V = v, Uv = uv };
            s.Nodes.Add(made);
            return made;
        }
        PlaneSplit.Half AddHalf(Side s, Edge e, bool forward, Curve2 pc, bool cut)
        {
            var h = new PlaneSplit.Half
            {
                E = e, Forward = forward, Pc = pc, Cut = cut,
                From = NodeAt(s, forward ? e.V0 : e.V1, pc.At(forward ? e.T0 : e.T1)), To = NodeAt(s, forward ? e.V1 : e.V0, pc.At(forward ? e.T1 : e.T0)),
            };
            h.From.Out.Add(h); s.Halves.Add(h);
            return h;
        }
        foreach (var s in sidesA.Concat(sidesB))
            foreach (var l in s.Face.Loops)
            {
                var loop = new List<PlaneSplit.Half>();
                foreach (var c in l.Coedges)
                    foreach (var p in c.Forward ? PiecesOf(c.Edge) : Enumerable.Reverse(PiecesOf(c.Edge)))
                    {
                        if (twin.TryGetValue(p, out var t))
                        {
                            // A's edge in B's face: its trace there is worked out afresh (it has A's parameter),
                            // on the side of the face where B's own edge was.
                            var hint = c.Pcurve.At(0.5 * (p.T0 + p.T1));
                            loop.Add(AddHalf(s, t.Of, t.SameWay ? c.Forward : !c.Forward, PlaneSplit.Pcurve(s.S, t.Of.Curve!, t.Of.T0, t.Of.T1, hint), false));
                        }
                        else loop.Add(AddHalf(s, p, c.Forward, c.Pcurve, false));
                        if (!ReferenceEquals(loop[^1].E, c.Edge)) s.Changed = true;
                    }
                // A face that reaches a place where a whole side of its surface's (u, v) rectangle is one point (a
                // ball's pole, a cone's tip) goes round that side by an edge of no length, and the walk round the
                // face follows it on the map from where the edge before arrives to where the edge after leaves.
                // Faces are made whose pole edge does not do that: the dome that a round as big as a cylinder's top
                // leaves has one drawn from u = 2 pi to 0, while the slanted seam beside it arrives at the pole at
                // u = 6.216 and leaves at -0.067 (the same dome made thinner by Shell likewise), and a face may have
                // no pole edge at all. The walk then stopped at the pole ("a cut leads nowhere") and any cut in such
                // a face, a pipe through an igloo's wall nowhere near the pole, was handed to OpenCascade. Here, on
                // the map only: a pole edge that does not join its neighbours is drawn again from the one to the
                // other, and a missing one is put in, wherever two pieces follow each other at one corner in space
                // but at two places on the map and the surface does not move along the way between them.
                bool Still(Vertex v, Vec2d from, Vec2d to)
                {
                    foreach (double w in new[] { 0.0, 0.5, 1.0 })
                    {
                        s.S.Eval(from.X + (to.X - from.X) * w, from.Y + (to.Y - from.Y) * w, out var at, out var su, out var sv);
                        if ((su * (to.X - from.X) + sv * (to.Y - from.Y)).Length > 100 * tol || Vec3d.Distance(at, v.P) > 100 * tol) return false;
                    }
                    return true;
                }
                for (int k = 0; k < loop.Count && loop.Count >= 3; k++)
                {
                    var pole = loop[k];
                    if (!pole.E.IsDegenerate) continue;
                    var before = loop[(k + loop.Count - 1) % loop.Count]; var after = loop[(k + 1) % loop.Count];
                    if (before.E.IsDegenerate || after.E.IsDegenerate) continue;
                    if (ReferenceEquals(before.To, pole.From) && ReferenceEquals(pole.To, after.From)) continue;
                    if (!ReferenceEquals(before.To.V, pole.From.V) || !ReferenceEquals(after.From.V, pole.From.V)) continue;
                    Vec2d from = before.To.Uv, to = after.From.Uv;
                    if (!Still(pole.From.V, from, to)) continue;
                    // The same edge, drawn on the map from the one neighbour to the other (at its own parameters).
                    double t0 = pole.E.T0, t1 = pole.E.T1;
                    var along = (pole.Forward ? to - from : from - to) / (t1 - t0);
                    var between = new Line2((pole.Forward ? from : to) - along * t0, along);
                    pole.From.Out.Remove(pole); s.Halves.Remove(pole);
                    loop[k] = AddHalf(s, pole.E, pole.Forward, between, false);
                }
                for (int k = 0; k < loop.Count; k++)
                {
                    var before = loop[k]; var after = loop[(k + 1) % loop.Count];
                    if (ReferenceEquals(before.To, after.From) || !ReferenceEquals(before.To.V, after.From.V)) continue;
                    if (!Still(before.To.V, before.To.Uv, after.From.Uv)) continue;
                    loop.Insert(k + 1, AddHalf(s, new Edge(null, 0, 1, before.To.V, before.To.V), true, new Line2(before.To.Uv, after.From.Uv - before.To.Uv), false));
                    k++;
                }
                s.Boundary.Add(loop);
            }

        // Draws an edge into a face's map (both directions), once.
        void Draw(Side s, Edge e, Curve2 pc)
        {
            if (s.Halves.Any(h => ReferenceEquals(h.E, e))) return;
            foreach (var (v, uv) in new[] { (e.V0, pc.At(e.T0)), (e.V1, pc.At(e.T1)) }) PlaneSplit.DividePole(s.Halves, s.Nodes, v, uv);
            AddHalf(s, e, true, pc, true); AddHalf(s, e, false, pc, true);
            s.Cut = true;
        }
        Curve2 TraceOf(Side s, Edge e) => PlaneSplit.Pcurve(s.S, e.Curve!, e.T0, e.T1, s.S.Inverse(e.Curve!.At(0.5 * (e.T0 + e.T1)), s.Centre));
        // A boundary piece of the face that runs through the point (an edge already lying along a cut curve), the
        // way the cut is going there.
        // (The way matters for a short piece of a cut. A cut that crosses an edge has a corner there, and where a
        // curve that comes round to itself happens to begin a ten-thousandth of a millimetre from that corner,
        // the piece between the two is so short that its middle is within reach of the edge it is crossing. Taken
        // for a piece lying along that edge, it was left out and the edge drawn into the other face in its place:
        // neither face's cut closed, both were dropped as loose ends, and the two bodies came out uncut with
        // nothing said. Found with a ball of 0.04 mm on a lofted wall, its cut begun 0.0001 mm from the ball's
        // own seam.)
        PlaneSplit.Half? Along(Side s, Vec3d p, Vec3d going)
        {
            foreach (var h in s.Halves)
            {
                if (h.Cut || h.E.IsDegenerate) continue;
                // (Not an edge whose box the point is outside of: the nearest point of a spline takes a search,
                // and a face cut by many curves is asked this for every one of them.)
                if (!Bounds.Of(h.E).Contains(p, 20 * tol)) continue;
                double t = Math.Clamp(h.E.Curve!.ParamOf(p, 0.5 * (h.E.T0 + h.E.T1)), h.E.T0, h.E.T1);
                if (Vec3d.Distance(h.E.Curve.At(t), p) > 20 * tol) continue;
                var its = h.E.Curve.Deriv(t);
                if (going.Length > 0 && its.Length > 0 && Math.Abs(Vec3d.Dot(going.Normalized(), its.Normalized())) < 0.9) continue;
                return h;
            }
            return null;
        }

        // (Every cut drawn into two faces, to be looked at again once the faces' pieces are made: see below.)
        var drawn = new List<(Edge E, Side A, Side B)>();
        StageClock.Inner("cutting: the map of every face");
        // ---- 2. faces: the cut curves of every pair that could meet ----
        foreach (var sa in sidesA)
            foreach (var sb in sidesB)
            {
                KernelWork.Check();
                if (!Overlap(sa.Box, sb.Box)) continue;
                var one = shared.FirstOrDefault(x => ReferenceEquals(x.A, sa) && ReferenceEquals(x.B, sb));
                if (one.A != null)
                {
                    // Two faces on one surface: each one's boundary is drawn into the other where it runs inside it.
                    bool same = one.Same;
                    sa.Coplanar.Add((sb, same)); sb.Coplanar.Add((sa, same));
                    foreach (var (from, to) in new[] { (sa, sb), (sb, sa) })
                        foreach (var h in from.Halves.ToList())
                        {
                            if (h.Cut || h.E.IsDegenerate) continue;
                            var mid = h.E.Curve!.At(0.5 * (h.E.T0 + h.E.T1));
                            if (In(to, mid) && !NearEdge(to, mid)) Draw(to, h.E, TraceOf(to, h.E));
                        }
                    continue;
                }
                var (curves, crossAt) = meets[(sa, sb)];
                foreach (var found in curves)
                {
                    var curve = found;
                    // Where the curve can start and stop: the corners of either face that lie on it, and the points
                    // where it crosses another curve of the same two faces.
                    var stops = new List<(double T, Vertex V)>();
                    foreach (var point in crossAt)
                    {
                        double t = curve.ParamOf(point, curve is Ellipse3 ? Math.PI : double.NaN);
                        if (Vec3d.Distance(curve.At(t), point) <= 20 * tol) stops.Add((t, At(point)));
                    }
                    // (A spline lies within the box of its control points: corners outside that are not asked about.
                    // A face a hundred letters are cut into has thousands of corners, a few of them on any one curve.)
                    Box3d? reach = null;
                    if (curve is BSpline3 within)
                    {
                        var box = Box3d.Empty;
                        foreach (var pole in within.Poles) box.Add(pole);
                        reach = box;
                    }
                    foreach (var x in sa.Nodes.Concat(sb.Nodes))
                    {
                        if (reach is { } r && !r.Contains(x.V.P, 20 * tol)) continue;
                        if (stops.Any(q => ReferenceEquals(q.V, x.V))) continue;
                        double t = curve.ParamOf(x.V.P, curve is Ellipse3 ? Math.PI : double.NaN);
                        if (Vec3d.Distance(curve.At(t), x.V.P) <= 20 * tol) stops.Add((t, x.V));
                    }
                    // A curve that was followed step by step can pass through a pole or a tip twice: where a cone
                    // leans into another body from a tip that lies in that body's surface, the cut on the cone is a
                    // loop that leaves the tip and comes back to it (and, as it was followed, carries on a little
                    // way past the tip at either end, onto the cone's other half, which is no part of the face). One
                    // stop for the tip leaves that loop with one end and no piece, nothing is drawn, and the two
                    // bodies came out as having nothing in common. So the other places where the curve passes
                    // through the same point are looked for (at 512 places along it, and from the nearest of each
                    // run of near ones), and each is a stop.
                    if (curve is BSpline3 followed)
                        foreach (var (t0, v) in stops.ToList())
                        {
                            if (!sa.Halves.Concat(sb.Halves).Any(h => h.E.IsDegenerate && ReferenceEquals(h.E.V0, v))) continue;
                            double span = followed.Last - followed.First, far = Vec3d.Distance(followed.At(followed.First), v.P), least = far, best = followed.First;
                            for (int i = 1; i <= 512; i++)
                            {
                                double t = followed.First + span * i / 512, d = Vec3d.Distance(followed.At(t), v.P);
                                bool rising = d > least, last = i == 512;
                                if (d < least) { least = d; best = t; }
                                // (The end of a run of places coming nearer: looked at closely if it is at all near.)
                                if ((rising || last) && least < far && least <= 2 * span / 512 * followed.Deriv(best).Length + 20 * tol)
                                {
                                    double exact = Math.Clamp(followed.ParamOf(v.P, best), followed.First, followed.Last);
                                    if (Vec3d.Distance(followed.At(exact), v.P) <= 20 * tol && !stops.Any(x => ReferenceEquals(x.V, v) && Math.Abs(x.T - exact) <= 1e-3 * span)) stops.Add((exact, v));
                                }
                                if (rising || last) { far = d; least = d; best = t; }
                                else far = Math.Max(far, d);
                            }
                        }
                    stops.Sort((p, q) => p.T.CompareTo(q.T));
                    // A fitted curve that runs through a pole of either face (a ball's pole, a cone's tip) is made to
                    // run through it exactly: see BSpline3.Through. Whether such a cut could be put into the face
                    // used to turn on whether the fit happened to pass the pole within a ten-thousand-millionth of
                    // the ball's size. (Runs through: not a curve that comes to rest there, as the cut of a cone
                    // whose own tip lies in the other surface does. That one has a corner at the tip, and is left
                    // as it was made.)
                    if (curve is BSpline3 fitted)
                        foreach (var (t, v) in stops)
                        {
                            if (!sa.Halves.Concat(sb.Halves).Any(h => h.E.IsDegenerate && ReferenceEquals(h.E.V0, v))) continue;
                            // (At rest: moving, by its parameter, at under a thousandth of the pace that would take
                            // it across its own extent.)
                            double extent = fitted.Poles.Max(x => Vec3d.Distance(x, fitted.Poles[0]));
                            if (!(fitted.Deriv(t).Length * (fitted.Last - fitted.First) > 1e-3 * extent)) continue;
                            if (fitted.At(t) == v.P || fitted.Through(t, v.P) is not { } through) continue;
                            curve = fitted = through;
                        }
                    bool closed = curve is Ellipse3;
                    if (curve is BSpline3 ring && Vec3d.Distance(ring.At(ring.First), ring.At(ring.Last)) <= tol)
                    {
                        // A closed spline cannot be run past the end of its parameter the way a circle can, so the
                        // point where it closes is made a stop of its own, at both ends.
                        // (A corner found on the curve right at that point is that stop, whatever parameter it was
                        // given: where the curve has a corner of its own, a pinch, it comes to rest there and its
                        // parameter cannot be told closely from a point.)
                        double eps = 1e-9 * (ring.Last - ring.First);
                        var closes = ring.At(ring.First);
                        var atEnds = stops.Where(x => x.T - ring.First <= eps || ring.Last - x.T <= eps || Vec3d.Distance(x.V.P, closes) <= 8 * tol).ToList();
                        var joint = atEnds.Count > 0 ? atEnds[0].V : At(closes);
                        stops.RemoveAll(x => x.T - ring.First <= eps || ring.Last - x.T <= eps || ReferenceEquals(x.V, joint));
                        stops.Insert(0, (ring.First, joint)); stops.Add((ring.Last, joint));
                    }
                    // A curve that was followed step by step and does not come round to itself has to end somewhere:
                    // at a corner, or where it leaves one of the two faces. Only what lies between two corners is
                    // drawn, so the stretch before its first corner and the one after its last have to lie outside
                    // one of the faces. Where the middle of such a stretch is inside both, the curve was not followed
                    // to its end, or a corner on it was not found (a cut that runs through a cone's tip twice,
                    // where the cone has no direction to follow it by): what is drawn then closes on nothing, or
                    // nothing is drawn at all, and the bodies come out uncut where they do cut each other.
                    //   One way a corner is not found: the curve ends at a corner of one of the faces where the two
                    // surfaces touch (the round a ball left, cut by the very cone the ball touched at its last
                    // place: the cut runs across the round and ends at the round's corner, in a touching). A line
                    // in which two surfaces cross is only known, near a place where they touch, to the square root
                    // of what the surfaces themselves are known to, a ten-thousandth of a millimetre for a fitted
                    // round and not the millionths a corner is asked to lie within. So, only where the cut would
                    // be declined for this: a corner of one face that lies on the other face's surface (so on
                    // both, and on the true line whatever was followed) and within 0.0002 mm of the curve along
                    // such a stretch is the curve's end, and the curve is made to run through it. Then the
                    // stretches are asked again. A cut that was made before is made as before: this is never
                    // come to.
                    for (int again = 0; curve is BSpline3 open && !(Vec3d.Distance(open.At(open.First), open.At(open.Last)) <= tol); again++)
                    {
                        (double From, double To)? loose = null;
                        foreach (var (from, to) in new[] { (open.First, stops.Count > 0 ? stops[0].T : open.Last), (stops.Count > 0 ? stops[^1].T : open.Last, open.Last) })
                        {
                            if (!(to - from > 1e-6 * (open.Last - open.First))) continue;
                            var at = open.At(0.5 * (from + to));
                            if (Vec3d.Distance(open.At(from), at) + Vec3d.Distance(at, open.At(to)) <= 100 * tol) continue;
                            if (In(sa, at) && In(sb, at) && !NearEdge(sa, at) && !NearEdge(sb, at)) { loose = (from, to); break; }
                        }
                        if (loose is not { } stretch) break;
                        // (Said that faces lie against the other surface along their edges, see AlongEdges: the curve
                        // was ended up to two thousandths short of such a corner on purpose.)
                        (double T, Vertex V)? touch = null; double nearest = AlongEdges ? 4e-3 : 2e-4;
                        if (again < 2)
                            foreach (var (mine, other) in new[] { (sa, sb), (sb, sa) })
                                foreach (var x in mine.Nodes)
                                {
                                    if (stops.Any(q => ReferenceEquals(q.V, x.V))) continue;
                                    double t = Math.Clamp(open.ParamOf(x.V.P, 0.5 * (stretch.From + stretch.To)), stretch.From, stretch.To);
                                    double d = Vec3d.Distance(open.At(t), x.V.P);
                                    if (!(d < nearest)) continue;
                                    // (On the other face's surface as closely as a corner on the curve is asked to be: then
                                    // it is a point of both surfaces, whatever the curve says.)
                                    var there = other.Face.Surface.Inverse(x.V.P, other.Centre);
                                    if (Vec3d.Distance(other.Face.Surface.At(there.X, there.Y), x.V.P) > 20 * tol) continue;
                                    touch = (t, x.V); nearest = d;
                                }
                        if (touch is not { } end) throw NotYet("a cut between two faces was not followed to its end");
                        if (open.Through(end.T, end.V.P) is { } through) curve = through;
                        stops.Add(end);
                        stops.Sort((p, q) => p.T.CompareTo(q.T));
                    }
                    var spans = new List<(double Ta, double Tb, Vertex? Va, Vertex? Vb)>();
                    if (closed && stops.Count == 0) spans.Add((0, MathX.TwoPi, null, null));
                    for (int i = 0; i < stops.Count; i++)
                    {
                        if (i + 1 < stops.Count) spans.Add((stops[i].T, stops[i + 1].T, stops[i].V, stops[i + 1].V));
                        else if (closed) spans.Add((stops[i].T, stops[0].T + MathX.TwoPi, stops[i].V, stops[0].V));
                    }
                    foreach (var (ta, tb, va, vb) in spans)
                    {
                        if (!(tb - ta > 1e-12)) continue;
                        var mid = curve.At(0.5 * (ta + tb));
                        // Two stops that are one corner, with nothing of the curve between them: no piece.
                        if (va != null && ReferenceEquals(va, vb) && Vec3d.Distance(mid, va.P) <= 20 * tol) continue;
                        var going = curve.Deriv(0.5 * (ta + tb));
                        var ha = Along(sa, mid, going); var hb = Along(sb, mid, going);
                        // An edge the two bodies share already is in both maps.
                        if (ha != null && hb != null && ReferenceEquals(ha.E, hb.E)) continue;
                        // Or each has an edge of its own there, from end to end in the same place: a body whose
                        // parts touch along that line has one edge for each part (Unpinch), and the other body's
                        // edge was made one with the first of them only. Nothing to cut there either.
                        if (ha != null && hb != null && InOnePlace(ha.E, hb.E)) continue;
                        if (ha != null && hb != null) throw NotYet("an edge of one runs along an edge of the other without their ends meeting");
                        // An edge of one body lying in the other's face is itself the cut there.
                        if (ha != null) { if (In(sb, mid)) Draw(sb, ha.E, TraceOf(sb, ha.E)); continue; }
                        if (hb != null) { if (In(sa, mid)) Draw(sa, hb.E, TraceOf(sa, hb.E)); continue; }
                        if (!In(sa, mid) || !In(sb, mid)) continue;
                        var start = va ?? At(curve.At(ta));
                        var edge = new Edge(curve, ta, tb, start, vb ?? start);
                        Draw(sa, edge, PlaneSplit.Pcurve(sa.S, curve, ta, tb, sa.S.Inverse(mid, sa.Centre)));
                        Draw(sb, edge, PlaneSplit.Pcurve(sb.S, curve, ta, tb, sb.S.Inverse(mid, sb.Centre)));
                        drawn.Add((edge, sa, sb));
                    }
                }
            }

        StageClock.Inner("cutting: the cut curves laid on the faces");
        // ---- 3. and 4. the pieces of every face, and where each lies ----
        bool InOnePlace(Edge x, Edge y)
        {
            if (x.IsDegenerate || y.IsDegenerate) return false;
            if (!(ReferenceEquals(x.V0, y.V0) && ReferenceEquals(x.V1, y.V1)) && !(ReferenceEquals(x.V0, y.V1) && ReferenceEquals(x.V1, y.V0))) return false;
            foreach (double part in new[] { 0.25, 0.5, 0.75 })
            {
                var p = x.Curve!.At(x.T0 + part * (x.T1 - x.T0));
                double t = Math.Clamp(y.Curve!.ParamOf(p, y.T0 + (ReferenceEquals(x.V0, y.V0) ? part : 1 - part) * (y.T1 - y.T0)), y.T0, y.T1);
                if (Vec3d.Distance(y.Curve.At(t), p) > 20 * tol) return false;
            }
            return true;
        }
        var kept = new List<Face>();
        foreach (var (sides, others, ofA) in new[] { (sidesA, sidesB, true), (sidesB, sidesA, false) })
            foreach (var s in sides)
            {
                // Faces that by the caller's word stand clear of the other body are not asked whether they are
                // inside it: no face of bodies that only touch, and of a body with one face that cuts, none of
                // its other faces. (Asking is a ray through every face of the other body, and against a free-form
                // face a ray is a search: for two twisted bars joined end to end, half the time of the join.)
                bool clear = touchOnly || !ofA && onlyCutter != null && !ReferenceEquals(s.Face, onlyCutter);
                foreach (var (face, inside) in Pieces(s))
                {
                    Where w = Where.Outside;
                    var hit = s.Coplanar.Where(c => In(c.Other, inside)).ToList();
                    // A point where the other body merely touches this face (a ball resting on the middle of a
                    // plate) says nothing about the face: another point of it is taken.
                    bool OnSkin(Vec3d p) => others.Any(o => !s.Coplanar.Any(c => ReferenceEquals(c.Other, o)) && o.Box.Contains(p, 100 * tol) && OnSurface(o.S, p, o.Centre) && (In(o, p) || NearEdge(o, p)));
                    var at = inside;
                    if (hit.Count == 0 && !clear && OnSkin(at))
                        at = PlaneSplit.InteriorPoint(face.Surface, face.Loops[0].Coedges.Select(c => (c.Pcurve, c.Forward ? c.Edge.T0 : c.Edge.T1, c.Forward ? c.Edge.T1 : c.Edge.T0)).ToList(), face.Loops.SelectMany(PlaneSplit.Chords).ToList(), OnSkin);
                    if (hit.Count > 0) w = hit[0].Same ? Where.OnSame : Where.OnOpposite;
                    else if (!clear && InsideBody(at, others, size, tol, In, NearEdge)) w = Where.Inside;
                    bool keep = op switch
                    {
                        BooleanOp.Union => w == Where.Outside || (ofA && w == Where.OnSame),
                        BooleanOp.Intersect => w == Where.Inside || (ofA && w == Where.OnSame),
                        _ => ofA ? w == Where.Outside || w == Where.OnOpposite : w == Where.Inside,
                    };
                    if (!keep) continue;
                    // (The one face that cuts was to be passed through within its own outline. A piece of it kept
                    // that has part of that outline for a side says otherwise: the first body reaches the face's
                    // rim, and so the faces beyond the rim, which were not asked.)
                    if (!ofA && onlyCutter != null)
                        foreach (var c in face.Loops.SelectMany(l => l.Coedges))
                            if (!c.Edge.IsDegenerate && NearEdge(s, c.Edge.Curve!.At(0.5 * (c.Edge.T0 + c.Edge.T1))))
                                throw NotYet("the body reaches past the face it was to be cut with");
                    // What is cut away leaves its skin behind facing the other way: into the hole.
                    kept.Add(op == BooleanOp.Subtract && !ofA ? new Face(face.Surface, !face.Sense, face.Loops) : face);
                }
            }
        // A cut that was drawn into both its faces and is a side of no piece of one of them was a loose end there:
        // an end of it met nothing, it was dropped, and that face is as it was. Where the two surfaces only touch
        // along it, that is as it should be (a slit divides nothing). Where they cross each other there, at an
        // angle, a cut has gone missing: the bodies do cut each other along that curve, and what would come out
        // of this is one of them uncut where the other is cut, or both uncut: as often as not a body sound to
        // look at and wrong (a ball of 0.04 mm on a lofted wall: the whole ball "in common"; a cone with its tip
        // in a ring's surface: "nothing in common", where a tenth of the cone is). Better said than made.
        StageClock.Inner("cutting: the pieces, and where each lies (InsideBody)");
        foreach (var (e, sa, sb) in drawn)
        {
            if (sa.KeptCuts == null || sb.KeptCuts == null || sa.KeptCuts.Contains(e) && sb.KeptCuts.Contains(e)) continue;
            double tm = 0.5 * (e.T0 + e.T1);
            var at = e.Curve!.At(tm);
            // (Not a piece too short to matter: under a hundred tolerances from end to end by way of its middle.)
            if (Vec3d.Distance(e.Curve.At(e.T0), at) + Vec3d.Distance(at, e.Curve.At(e.T1)) <= 100 * tol) continue;
            Vec2d ua = sa.S.Inverse(at, sa.Centre), ub = sb.S.Inverse(at, sb.Centre);
            Vec3d na = sa.S.Normal(ua.X, ua.Y).Normalized(), nb = sb.S.Normal(ub.X, ub.Y).Normalized();
            if (Vec3d.Cross(na, nb).Length > 0.05) throw NotYet("a cut between two faces that cross each other did not close on one of them");
        }
        var unified = Unify(Unpinch(kept), tol);
        StageClock.Inner("cutting: faces made one again (Unify)");
        var solids = PlaneSplit.Solids(a, unified);
        StageClock.Inner("cutting: the solids");
        return solids;
    }

    /// <summary>Whether every one of the curves lies on the ring, at 257 places along each.</summary>
    private static bool OnTheRing(List<Curve3> curves, Surface ring, double within)
    {
        var anywhere = new Vec2d(double.NaN, double.NaN);
        foreach (var curve in curves)
        {
            if (curve is not BSpline3 spline) continue;
            for (int i = 0; i <= 256; i++)
                if (!(Math.Abs(ring.Offset(spline.At(spline.First + (spline.Last - spline.First) * i / 256), anywhere)) <= within)) return false;
        }
        return true;
    }

    /// <summary>
    /// Where four of the kept faces meet in one edge (two bodies, or two parts of one, touching along a line with
    /// nothing joining them there), the edge is given to each pair of faces with material between them separately:
    /// one pair keeps it and the other gets a copy, so every edge again has its two faces. The same for six
    /// faces, or eight (three or four parts touching along the one line): each pair gets an edge of its own. An
    /// odd number, or faces whose material does not pair off going round the edge, is no solid's skin and is
    /// declined.
    /// </summary>
    private static List<Face> Unpinch(List<Face> faces)
    {
        var uses = new Dictionary<Edge, List<(Face F, Coedge C)>>(ReferenceEqualityComparer.Instance);
        foreach (var f in faces)
            foreach (var l in f.Loops)
                foreach (var c in l.Coedges)
                {
                    if (c.Edge.IsDegenerate) continue;
                    if (!uses.TryGetValue(c.Edge, out var list)) uses[c.Edge] = list = new();
                    list.Add((f, c));
                }
        var swap = new Dictionary<Coedge, Edge>(ReferenceEqualityComparer.Instance);
        foreach (var (e, list) in uses)
        {
            if (list.Count <= 2) continue;
            int n = list.Count;
            if (n % 2 != 0) throw NotYet("more than two faces are left meeting in one edge");
            // Looking along the edge at its middle: the direction in which each face leaves it, as an angle, and
            // the way round from there in which that face's material lies.
            double tm = 0.5 * (e.T0 + e.T1);
            var along = e.Curve!.Deriv(tm).Normalized();
            var e1 = Vec3d.Cross(along, Math.Abs(along.X) < 0.9 ? Vec3d.UnitX : Vec3d.UnitY).Normalized();
            var e2 = Vec3d.Cross(along, e1);
            var around = list.Select(x =>
            {
                var uv = x.C.Pcurve.At(tm);
                var natural = x.F.Surface.Normal(uv.X, uv.Y);
                var solid = x.F.Sense ? -natural : natural;
                // The direction is taken to a point a little way into the face, not at the edge itself: faces that
                // lie against each other along the edge (a post lying on a plate) leave it in the same direction
                // and only part further in.
                var travel = x.C.Pcurve.Deriv(tm) * (x.C.Forward ? 1 : -1);
                var inward = new Vec2d(-travel.Y, travel.X).Normalized();
                var here = e.Curve.At(tm);
                double far = 1e-3 * e.Curve.Deriv(tm).Length * (e.T1 - e.T0);
                var probe = x.F.Surface.At(uv.X + inward.X * 1e-6, uv.Y + inward.Y * 1e-6) - here;
                double reach = probe.Length > 0 ? 1e-6 * far / probe.Length : 0;
                var into = x.F.Surface.At(uv.X + inward.X * reach, uv.Y + inward.Y * reach) - here;
                into -= along * Vec3d.Dot(into, along);
                if (!(into.Length > 0)) into = Vec3d.Cross(natural, x.C.Forward ? along : -along);
                return (x.C, Angle: Math.Atan2(Vec3d.Dot(into, e2), Vec3d.Dot(into, e1)), Turn: Vec3d.Dot(Vec3d.Cross(into, solid), along) > 0 ? 1 : -1);
            }).OrderBy(x => x.Angle).ToList();
            // Each face pairs with the next one round on its material side, and that one must pair back.
            for (int k = 0; k < n; k++)
                if (around[(k + around[k].Turn + n) % n].Turn != -around[k].Turn) throw NotYet("more than two faces are left meeting in one edge");
            // The pair the first face is in keeps the edge; every other pair gets a copy of its own.
            var paired = new bool[n];
            paired[0] = paired[(around[0].Turn + n) % n] = true;
            for (int k = 1; k < n; k++)
            {
                if (paired[k]) continue;
                int other = (k + around[k].Turn + n) % n;
                paired[k] = paired[other] = true;
                var copy = e.Part(e.T0, e.T1, e.V0, e.V1);
                swap[around[k].C] = copy; swap[around[other].C] = copy;
            }
        }
        if (swap.Count == 0) return faces;
        return faces.Select(f => !f.Loops.Any(l => l.Coedges.Any(swap.ContainsKey)) ? f
            : new Face(f.Surface, f.Sense, f.Loops.Select(l => new Loop(l.Coedges.Select(c => swap.TryGetValue(c, out var mine) ? new Coedge(mine, c.Forward, c.Pcurve) : c))))).ToList();
    }

    /// <summary>
    /// A cut walked along and then back again divides nothing: it is a slit in the face (where another body only
    /// touches it along a line, say) or a bridge from the outline to a hole. Both directions of it are taken out of
    /// the walk, which leaves the loops the face has without it.
    /// </summary>
    private static IEnumerable<List<PlaneSplit.Half>> WithoutSlits(List<PlaneSplit.Half> walk)
    {
        for (int i = 0; i < walk.Count; i++)
        {
            if (!walk[i].Cut) continue;
            int j = walk.FindIndex(i + 1, o => ReferenceEquals(o.E, walk[i].E) && ReferenceEquals(o.Pc, walk[i].Pc));
            if (j < 0) continue;
            var between = walk.GetRange(i + 1, j - i - 1);
            var rest = walk.GetRange(j + 1, walk.Count - j - 1).Concat(walk.GetRange(0, i)).ToList();
            foreach (var part in WithoutSlits(between).Concat(WithoutSlits(rest))) yield return part;
            yield break;
        }
        if (walk.Count > 0) yield return walk;
    }

    /// <summary>
    /// A loop's coedges with every pole edge (an edge of no length: a ball's pole, a cone's tip) drawn on the
    /// surface's map from where the edge before it arrives to where the edge after it leaves. In space a pole is one
    /// place whatever u is; on the map it is a whole side of the rectangle, and a loop that reaches it at one u and
    /// leaves at another has to go along that side between the two, or it is not closed there. Whoever moves the
    /// edges beside a pole edge (hollowing moves the end of a dome's seam) has to move the pole edge with them.
    /// </summary>
    /// <param name="fill">Also put a pole edge in where a loop has none: between two coedges that follow each other at
    /// one corner in space but at two places on the map, the surface not moving along the way between them.</param>
    internal static List<Coedge> PolesJoined(Surface s, List<Coedge> list, bool fill = false)
    {
        static Vec2d Start(Coedge c) => c.Pcurve.At(c.Forward ? c.Edge.T0 : c.Edge.T1);
        static Vec2d End(Coedge c) => c.Pcurve.At(c.Forward ? c.Edge.T1 : c.Edge.T0);
        if (list.Count < 3) return list;
        for (int k = 0; k < list.Count; k++)
        {
            var pole = list[k];
            if (!pole.Edge.IsDegenerate) continue;
            var before = list[(k + list.Count - 1) % list.Count]; var after = list[(k + 1) % list.Count];
            if (before.Edge.IsDegenerate || after.Edge.IsDegenerate) continue;
            Vec2d from = End(before), to = Start(after);
            if (Vec2d.Distance(from, Start(pole)) <= 1e-9 * (1 + from.Length) && Vec2d.Distance(to, End(pole)) <= 1e-9 * (1 + to.Length)) continue;
            // Only along the pole's own side of the map: the surface stays at the pole all the way between the two.
            bool still = true;
            foreach (double w in new[] { 0.0, 0.5, 1.0 })
            {
                s.Eval(from.X + (to.X - from.X) * w, from.Y + (to.Y - from.Y) * w, out var at, out var su, out var sv);
                if ((su * (to.X - from.X) + sv * (to.Y - from.Y)).Length > 1e-5 || Vec3d.Distance(at, pole.Edge.V0.P) > 1e-5) { still = false; break; }
            }
            if (!still) continue;
            double t0 = pole.Edge.T0, t1 = pole.Edge.T1;
            var along = (pole.Forward ? to - from : from - to) / (t1 - t0);
            list[k] = new Coedge(pole.Edge, pole.Forward, new Line2((pole.Forward ? from : to) - along * t0, along));
        }
        for (int k = 0; fill && k < list.Count; k++)
        {
            var before = list[k]; var after = list[(k + 1) % list.Count];
            if (before.Edge.IsDegenerate || after.Edge.IsDegenerate) continue;
            Vec2d from = End(before), to = Start(after);
            if (Vec2d.Distance(from, to) <= 1e-9 * (1 + from.Length)) continue;
            var corner = before.Forward ? before.Edge.V1 : before.Edge.V0;
            if (!ReferenceEquals(corner, after.Forward ? after.Edge.V0 : after.Edge.V1)) continue;
            bool still = true;
            foreach (double w in new[] { 0.0, 0.5, 1.0 })
            {
                s.Eval(from.X + (to.X - from.X) * w, from.Y + (to.Y - from.Y) * w, out var at, out var su, out var sv);
                if ((su * (to.X - from.X) + sv * (to.Y - from.Y)).Length > 1e-5 || Vec3d.Distance(at, corner.P) > 1e-5) { still = false; break; }
            }
            if (!still) continue;
            list.Insert(k + 1, new Coedge(new Edge(null, 0, 1, corner, corner), true, new Line2(from, to - from)));
            k++;
        }
        return list;
    }

    /// <summary>The pieces a face falls into, each with a point strictly inside it.</summary>
    private static IEnumerable<(Face Face, Vec3d Inside)> Pieces(Side s)
    {
        var face = s.Face;
        if (!s.Cut)
        {
            // Not cut: the face as it is, or rebuilt on the pieces of its edges and the edges it shares with the other body.
            var whole = s.Changed ? new Face(face.Surface, face.Sense, s.Boundary.Select(l => new Loop(l.Select(h => new Coedge(h.E, h.Forward, h.Pc))))) : face;
            yield return (whole, PlaneSplit.InteriorPoint(face.Surface, s.Boundary[0].Select(h => (h.Pc, h.TStart, h.TEnd)).ToList(), s.Chords));
            yield break;
        }
        // The walk round every region of the map. At a corner the next piece is the first one met turning from
        // the way back, by the directions the pieces have at the corner; pieces that leave within a hundred-
        // thousandth of a radian of each other, or of the way back, are told apart a little further on instead
        // (PlaneSplit.Next). That is as near as two pieces that truly leave together are usually found to. Not
        // always, where one of them is the line in which a fitted surface that runs smoothly into the face's
        // neighbour crosses the face: the strip a round adds along a thread's root, joined back on where a ball
        // crosses the groove. On the ball, the round's line leaves each of its two corners along the line of the
        // face the round runs into there (the two touch, by what a round is), but the round's surface is fitted,
        // and at one of the corners the two lines were found 1.12 hundred-thousandths of a radian apart, on the
        // wrong side, where the other three were within half of one. Decided at the corner, the walk went the
        // wrong way round and the regions did not close ("the cuts in a face do not close into regions"). So
        // where they do not close, the walk is made once more with every such choice within a thousandth of a
        // radian put off to the look further on, where the two lines have bent apart by their own bends. A
        // face whose regions closed the first time is walked the once, as it always was.
        List<List<PlaneSplit.Half>> Walked(double alongside)
        {
            var found = new List<List<PlaneSplit.Half>>();
            foreach (var h in s.Halves) h.Used = false;
            foreach (var start in s.Halves)
            {
                if (start.Used) continue;
                var walk = new List<PlaneSplit.Half>();
                var cur = start;
                do
                {
                    if (cur.Used || walk.Count > s.Halves.Count) throw NotYet("the cuts in a face do not close into regions");
                    cur.Used = true; walk.Add(cur);
                    cur = PlaneSplit.Next(cur, alongside);
                } while (!ReferenceEquals(cur, start));
                found.AddRange(WithoutSlits(walk));
            }
            return found;
        }
        List<List<PlaneSplit.Half>> loops;
        try { loops = Walked(1e-5); }
        catch (KernelException first) when (first.Message.Contains("do not close into regions"))
        {
            try { loops = Walked(1e-3); }
            catch (KernelException) { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(first).Throw(); throw; }
        }
        s.KeptCuts = new HashSet<Edge>(loops.SelectMany(w => w).Where(h => h.Cut).Select(h => h.E), ReferenceEqualityComparer.Instance);
        var made = loops.Select(w => (Walk: w, Loop: new Loop(w.Select(h => new Coedge(h.E, h.Forward, h.Pc))))).Select(x => (x.Walk, x.Loop, Area: x.Loop.UvArea())).ToList();
        var outlines = made.Where(x => x.Area > 0).OrderBy(x => x.Area).ToList();
        var holesOf = outlines.Select(_ => new List<(List<PlaneSplit.Half> Walk, Loop Loop)>()).ToList();
        // (Each outline's polygon is made once: a face with many holes asks about every outline for every hole.)
        var polygons = outlines.Select(o => PlaneSplit.Polygon(o.Walk)).ToList();
        double extent = Math.Max(s.UHi - s.ULo, s.VHi - s.VLo);
        foreach (var hole in made.Where(x => x.Area <= 0))
        {
            // A point just outside the hole (see PlaneSplit) finds the piece the hole is in.
            int owner = PlaneSplit.Owner(hole.Walk[0], extent, at => polygons.FindIndex(o => PlaneSplit.Inside(o, at)));
            if (owner < 0) throw NotYet("a hole in a face ended up outside every piece of the face");
            holesOf[owner].Add((hole.Walk, hole.Loop));
        }
        for (int i = 0; i < outlines.Count; i++)
        {
            var allHalves = outlines[i].Walk.Concat(holesOf[i].SelectMany(h => h.Walk)).ToList();
            var point = PlaneSplit.InteriorPoint(face.Surface, outlines[i].Walk.Select(h => (h.Pc, h.TStart, h.TEnd)).ToList(), PlaneSplit.Chords(allHalves));
            yield return (new Face(face.Surface, face.Sense, new[] { outlines[i].Loop }.Concat(holesOf[i].Select(h => h.Loop))), point);
        }
    }

    /// <summary>
    /// Whether a point is inside the body whose faces are given: a ray from the point crosses the body's skin an odd
    /// number of times. A ray that grazes the boundary of a face cannot be counted reliably and another direction is
    /// taken.
    /// </summary>
    private static bool InsideBody(Vec3d p, List<Side> skin, double size, double tol, Func<Side, Vec3d, bool> inFace, Func<Side, Vec3d, bool> nearEdge)
    {
        var directions = new[] { new Vec3d(0.5377, 0.2912, 0.7911), new Vec3d(-0.3127, 0.8344, 0.4539), new Vec3d(0.7216, -0.6101, 0.3271), new Vec3d(-0.2203, -0.4418, 0.8696), new Vec3d(0.1234, 0.9741, -0.1893) };
        foreach (var raw in directions)
        {
            var dir = raw.Normalized();
            var ray = new Line3(p, dir);
            int crossings = 0; bool sure = true;
            foreach (var s in skin)
            {
                // Skip faces whose box the ray misses.
                double lo = 0, hi = 4 * size;
                for (int k = 0; k < 3 && lo <= hi; k++)
                {
                    double o = k == 0 ? p.X : k == 1 ? p.Y : p.Z, d = k == 0 ? dir.X : k == 1 ? dir.Y : dir.Z;
                    double a = (k == 0 ? s.Box.Min.X : k == 1 ? s.Box.Min.Y : s.Box.Min.Z) - 100 * tol, b = (k == 0 ? s.Box.Max.X : k == 1 ? s.Box.Max.Y : s.Box.Max.Z) + 100 * tol;
                    double t1 = (a - o) / d, t2 = (b - o) / d;
                    lo = Math.Max(lo, Math.Min(t1, t2)); hi = Math.Min(hi, Math.Max(t1, t2));
                }
                if (lo > hi) continue;
                foreach (double t in s.S.LineRoots(ray) ?? (s.S as LoftSurface)?.RulingRoots(ray) ?? Searched(s.S, ray, lo, hi, s.Centre, tol))
                {
                    if (t <= 50 * tol) continue;
                    var q = ray.At(t);
                    if (nearEdge(s, q)) { sure = false; break; }
                    if (inFace(s, q)) crossings++;
                }
                if (!sure) break;
            }
            if (sure) return crossings % 2 == 1;
        }
        throw NotYet("it could not be told whether a face of one is inside the other");
    }

    /// <summary>Crossings of a line with a surface that has no formula for it: sign changes of the offset, checked to be on the surface.</summary>
    private static List<double> Searched(Surface s, Line3 line, double a, double b, Vec2d near, double tol)
    {
        var steps = new List<double>();
        for (int i = 0; i <= 512; i++) steps.Add(a + (b - a) * i / 512);
        return Passing(s, steps, line.At, near).Where(t => { var uv = s.Inverse(line.At(t), near); return Vec3d.Distance(s.At(uv.X, uv.Y), line.At(t)) <= 100 * tol; }).ToList();
    }

    /// <summary>
    /// Where the offset from a surface changes sign between consecutive steps along a line or a curve. On a
    /// free-form surface the offset at a point is a search for the nearest point of the surface, and a ray through
    /// a body asks it at 513 points for every face in its way; but the sign can only change between two steps that
    /// are both within a step's length of the surface. So the search is made only at such steps (told by a quick
    /// lower bound on the distance, FreeSurface.AtLeast), in the rows of them that follow each other.
    /// </summary>
    private static List<double> Passing(Surface s, List<double> steps, Func<double, Vec3d> at, Vec2d near)
    {
        if (s is not FreeSurface free || steps.Count < 3) return Geo.Roots(steps, t => s.Offset(at(t), near));
        var points = steps.Select(at).ToList();
        var roots = new List<double>();
        var row = new List<double>();
        for (int i = 0; i < steps.Count; i++)
        {
            double step = Math.Max(i > 0 ? Vec3d.Distance(points[i], points[i - 1]) : 0, i + 1 < steps.Count ? Vec3d.Distance(points[i], points[i + 1]) : 0);
            if (free.AtLeast(points[i]) <= 1.01 * step) { row.Add(steps[i]); if (i + 1 < steps.Count) continue; }
            if (row.Count > 0) roots.AddRange(Geo.Roots(row, t => s.Offset(at(t), near)));
            row.Clear();
        }
        return roots;
    }

    /// <summary>
    /// Steps along a curve with one more put in wherever the curve dips through a surface and comes back between two
    /// of them, at the bottom of the dip: so that a search for changes of sign from step to step sees both crossings.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The rim of a shaft 100 mm across is walked in 256 steps, 1.2 mm apart. A pin of 0.4 mm standing in the
    /// shaft's side, half in and half out, crosses the rim twice within one step as often as not: the rim was then
    /// taken not to meet the pin, the shaft's end face was not cut by it, and the body did not close. (Or closed
    /// wrongly, with no error: a small ball on the rim.)
    /// </para>
    /// <para>
    /// Where to look. The distance from a round surface cannot change by more than the way gone, so between two
    /// steps on the same side that are together farther from the surface than from each other there is nothing.
    /// And a dip between two steps has the curve coming down to the first of them and going up from the second:
    /// the step before is no nearer the surface than the first, the step after no nearer than the second, and
    /// one of the two at least is farther. (Without that every stretch of an edge that runs along beside a
    /// surface, a hair off it, would be gone through: a swept body's edges against the tool that cuts it.)
    /// Between such two (a quarter at a time, by the first rule) the lowest point is looked for, the distance
    /// taken as one valley there; if it lies on the other side, it is a step. (A squashed surface's distance is
    /// not measured squarely and may change faster: the first rule is given half as much again, no more.)
    /// </para>
    /// </remarks>
    private static List<double> Dipped(List<double> steps, Func<double, Vec3d> at, Func<Vec3d, double> off, double tol)
    {
        int n = steps.Count;
        var p = new Vec3d[n]; var f = new double[n];
        for (int i = 0; i < n; i++) { p[i] = at(steps[i]); f[i] = off(p[i]); }
        // Whether the surface could be crossed and crossed back between two places: both on one side of it (and not
        // both on it), and together no farther from it than half as much again as from each other.
        bool Hidden(double f0, double f1, Vec3d p0, Vec3d p1) =>
            (f0 < 0) == (f1 < 0) && Math.Max(Math.Abs(f0), Math.Abs(f1)) > tol && Math.Abs(f0) + Math.Abs(f1) <= 1.5 * Vec3d.Distance(p0, p1);
        var dipped = new List<double>(n) { steps[0] };
        for (int i = 1; i < n; i++)
        {
            double before = i >= 2 ? Math.Abs(f[i - 2]) : double.MaxValue, after = i + 1 < n ? Math.Abs(f[i + 1]) : double.MaxValue;
            bool valley = before >= Math.Abs(f[i - 1]) && after >= Math.Abs(f[i]) && (before > Math.Abs(f[i - 1]) || after > Math.Abs(f[i]));
            if (valley && Hidden(f[i - 1], f[i], p[i - 1], p[i]))
            {
                // In quarters, each by the first rule.
                double ta = steps[i - 1], tb = steps[i];
                var (pl, fl) = (p[i - 1], f[i - 1]);
                for (int k = 1; k <= 4; k++)
                {
                    double tl = ta + (tb - ta) * (k - 1) / 4, tr = k == 4 ? tb : ta + (tb - ta) * k / 4;
                    var pr = k == 4 ? p[i] : at(tr); double fr = k == 4 ? f[i] : off(pr);
                    if (Hidden(fl, fr, pl, pr))
                    {
                        // (Narrowed twenty-four times, to a hundred-thousandth of the quarter; or until a place
                        // on the other side turns up, which is all that is wanted.)
                        double side = fl < 0 ? -1 : 1, lo = tl, hi = tr, through = double.NaN;
                        for (int it = 0; it < 24 && double.IsNaN(through); it++)
                        {
                            double m1 = lo + 0.381966 * (hi - lo), m2 = lo + 0.618034 * (hi - lo), f1 = side * off(at(m1)), f2 = side * off(at(m2));
                            if (f1 < -tol) through = m1; else if (f2 < -tol) through = m2;
                            if (f1 < f2) hi = m2; else lo = m1;
                        }
                        if (!double.IsNaN(through) && through > tl && through < tr) dipped.Add(through);
                    }
                    if (k < 4) dipped.Add(tr);
                    (pl, fl) = (pr, fr);
                }
            }
            dipped.Add(steps[i]);
        }
        return dipped;
    }

    /// <summary>The parameters at which an edge meets a face's surface: passing through it, or (where a formula finds it) only touching it.</summary>
    private static List<double> Crossings(Edge e, Side face, double tol)
    {
        var s = face.S; var curve = e.Curve!;
        List<double> roots;
        if (s is PlaneSurface plane)
        {
            var n = Vec3d.Cross(plane.X, plane.Y).Normalized();
            roots = curve.PlaneRoots(n, Vec3d.Dot(n, plane.O), e.T0, e.T1);
        }
        else if (curve is Line3 line && (s.LineRoots(line) ?? (s as LoftSurface)?.RulingRoots(line)) is { } exact) roots = exact.Where(t => t >= e.T0 && t <= e.T1).ToList();
        else
        {
            // No formula: look for sign changes of the offset at closely spaced steps (knots included), and keep
            // those that really are on the surface (the offset also jumps where the nearest point of the surface
            // jumps, at a cone's tip for one).
            var steps = new List<double> { e.T0 };
            var marks = new List<double> { e.T0 }; marks.AddRange(curve.Breaks(e.T0, e.T1)); marks.Add(e.T1);
            for (int i = 0; i + 1 < marks.Count; i++)
            {
                int n = Math.Max(16, 256 / (marks.Count - 1));
                for (int k = 1; k <= n; k++) steps.Add(k == n ? marks[i + 1] : marks[i] + (marks[i + 1] - marks[i]) * k / n);
            }
            if (s is not FreeSurface) steps = Dipped(steps, curve.At, at => s.Offset(at, face.Centre), tol);
            roots = Passing(s, steps, curve.At, face.Centre).Where(t => { var uv = s.Inverse(curve.At(t), face.Centre); return Vec3d.Distance(s.At(uv.X, uv.Y), curve.At(t)) <= 100 * tol; }).ToList();
            // An edge that leaves the surface smoothly at one of its ends (the straight side of a round running on
            // from the round of a corner) has an offset that is flat there, and its zero cannot be placed any
            // better than somewhere in the first step. A root that close to an end which is itself on the surface
            // is that end.
            foreach (var (end, step) in new[] { (e.T0, steps[1] - steps[0]), (e.T1, steps[^1] - steps[^2]) })
            {
                if (Math.Abs(s.Offset(curve.At(end), face.Centre)) > tol) continue;
                for (int i = 0; i < roots.Count; i++)
                    if (Math.Abs(roots[i] - end) <= step) roots[i] = end;
            }
            roots = roots.Distinct().ToList();
        }
        return roots;
    }

    /// <summary>
    /// Whether two faces lie on one and the same surface: two planes that coincide, or two curved surfaces of a kind
    /// each of which passes through a spread of points of the other's face.
    /// </summary>
    private static bool OneSurface(Side sa, Side sb, double tol)
    {
        if (sa.S is PlaneSurface pa && sb.S is PlaneSurface pb)
        {
            // One plane if neither face leaves the other's plane by more than the tolerance anywhere: at the corners
            // of the box round it, which no point of a flat face is beyond. (Not "their directions agree to twelve
            // digits": two faces drawn from one sketch line, each from its own piece of the line, came with
            // directions four parts in a hundred thousand million apart, which over their fifty millimetres is two
            // millionths of a micron. They were then cut as two planes that cross, and no piece of either had a
            // point that was not on the other.)
            Vec3d na = Vec3d.Cross(pa.X, pa.Y).Normalized(), nb = Vec3d.Cross(pb.X, pb.Y).Normalized();
            if (Vec3d.Cross(na, nb).Length > 1e-6) return false;
            // Each face's box, its corners laid into the face's own plane (a box round a tilted face has corners
            // well off it), against the other's plane.
            bool Within(Side side, Vec3d n, Vec3d o, Vec3d other, Vec3d at)
            {
                for (int i = 0; i < 8; i++)
                {
                    var corner = new Vec3d((i & 1) == 0 ? side.Box.Min.X : side.Box.Max.X, (i & 2) == 0 ? side.Box.Min.Y : side.Box.Max.Y, (i & 4) == 0 ? side.Box.Min.Z : side.Box.Max.Z);
                    var laid = corner - n * Vec3d.Dot(n, corner - o);
                    if (Math.Abs(Vec3d.Dot(other, laid - at)) > tol) return false;
                }
                return true;
            }
            return Within(sa, na, pa.O, nb, pb.O) && Within(sb, nb, pb.O, na, pa.O);
        }
        if (sa.S.GetType() != sb.S.GetType()) return false;
        bool Through(Side from, Side on)
        {
            for (int i = 0; i < 5; i++)
                for (int j = 0; j < 5; j++)
                {
                    var p = from.S.At(from.ULo + (from.UHi - from.ULo) * (i + 0.5) / 5, from.VLo + (from.VHi - from.VLo) * (j + 0.5) / 5);
                    var uv = on.S.Inverse(p, on.Centre);
                    if (Vec3d.Distance(on.S.At(uv.X, uv.Y), p) > tol) return false;
                }
            return true;
        }
        return Through(sa, sb) && Through(sb, sa);
    }

    /// <summary>
    /// A round cylinder whose axis touches the circle that a ring's tube runs along, the tube as thick as the
    /// cylinder: the two surfaces touch all along one circle, the cross-section they share, and run smoothly into
    /// each other there. That circle is given. The two surfaces also cross elsewhere: seen along the cylinder from
    /// the circle, at the distance s where s² = 4 R r cos φ, on the half of the cylinder that faces the ring's
    /// middle (R the tube's distance from the ring's axis, r its radius, φ the angle round the cylinder from the
    /// direction of the ring's middle). Faces that end at the shared circle, as the two halves of such a joint do,
    /// do not reach that curve; if these two do, the case is not this one and nothing is returned.
    /// </summary>
    /// <summary>
    /// Where a round cylinder and a ring of the same thickness meet, when their middle lines lie in one plane and the
    /// ring's middle circle passes exactly two radii beyond the cylinder's axis: the two skins then touch from
    /// outside at one point, and cross in two smooth curves through it. (Two rounds of one radius, one along a
    /// straight edge and one along an arc that touches the edge: at the cusp the face between them is gone and the
    /// rounds meet along this curve, a ridge.) Null for any other cylinder and ring.
    ///
    /// A point is on a tube when it is one radius r from the tube's middle line. At a height h above the plane of
    /// the middle lines that is a distance s = sqrt(r² − h²) from each of them, seen from above; so seen from above
    /// the curve is where the distance e from the straight line equals the distance from the circle. With the ring's
    /// centre a distance d behind the line, its circle of radius m = d + 2r, and x measured along the line from the
    /// place nearest the centre, that is the parabola e = r − x² / (2 (m + d)): it touches the line's offset by r at
    /// x = 0 (the touching point, at h = 0) and falls away from it either way. Going round the cylinder by the angle
    /// phi, e = r cos(phi) and h = r sin(phi), which gives x = ± 2 sqrt(r (m + d)) sin(phi / 2): two curves, smooth
    /// through phi = 0, one for each sign, crossing each other there.
    /// </summary>
    private static List<Curve3>? Ridge(CylinderSurface pipe, TorusSurface ring, double tol, List<Vec3d>? crossings)
    {
        if (!pipe.TryRound(out var along, out double r) || !ring.TryRound(out double scale)) return null;
        double major = ring.R * scale, minor = ring.Rt * scale;
        var up = ring.C.Normalized();
        along = along.Normalized();
        if (Math.Abs(minor - r) > tol || Math.Abs(Vec3d.Dot(along, up)) > 1e-12 || Math.Abs(Vec3d.Dot(pipe.O - ring.O, up)) > tol) return null;
        var foot = pipe.O + along * Vec3d.Dot(ring.O - pipe.O, along);
        double behind = Vec3d.Distance(foot, ring.O);
        if (!(behind > tol) || Math.Abs(major - behind - 2 * r) > tol) return null;
        var away = (foot - ring.O) / behind;
        double reach = 2 * Math.Sqrt(r * (major + behind));
        var curves = new List<Curve3>();
        foreach (double way in new[] { 1.0, -1.0 })
            curves.Add(Followed.Spline(
                phi => foot + along * (way * reach * Math.Sin(phi / 2)) + (away * Math.Cos(phi) + up * Math.Sin(phi)) * r,
                phi => along * (way * reach * 0.5 * Math.Cos(phi / 2)) + (up * Math.Cos(phi) - away * Math.Sin(phi)) * r,
                phi => along * (-way * reach * 0.25 * Math.Sin(phi / 2)) - (away * Math.Cos(phi) + up * Math.Sin(phi)) * r,
                -Math.PI, Math.PI, Array.Empty<double>(), 0.01 * tol,
                () => NotYet("a round along a straight edge and a round along an arc meet in a curve that cannot be followed closely enough")));
        // The two curves cross at the touching point: a place to stop at. So are the four places where a curve is
        // highest or lowest (phi a quarter turn either way): there both tubes touch the flat that lies on them, and
        // a round's face ends in that flat, so a cut along the curve ends exactly there.
        crossings?.Add(foot + away * r);
        foreach (double way in new[] { 1.0, -1.0 })
            foreach (double phi in new[] { Math.PI / 2, -Math.PI / 2 })
                crossings?.Add(foot + along * (way * reach * Math.Sin(phi / 2)) + up * (Math.Sin(phi) * r));
        return curves;
    }

    private static List<Curve3>? Elbow(CylinderSurface pipe, Side pipeSide, TorusSurface ring, Side ringSide, double tol)
    {
        if (!pipe.TryRound(out var along, out double r) || !ring.TryRound(out double scale)) return null;
        double major = ring.R * scale, minor = ring.Rt * scale;
        var up = ring.C.Normalized();
        if (Math.Abs(minor - r) > tol || !(major > tol) || Math.Abs(Vec3d.Dot(along, up)) > 1e-12 || Math.Abs(Vec3d.Dot(pipe.O - ring.O, up)) > tol) return null;
        // Where the cylinder's axis comes nearest the ring's middle: on the tube's circle if the axis touches it.
        var foot = pipe.O + along * Vec3d.Dot(ring.O - pipe.O, along);
        if (Math.Abs(Vec3d.Distance(foot, ring.O) - major) > tol) return null;
        var inward = (ring.O - foot) / Vec3d.Distance(foot, ring.O);
        bool On(Side side, Vec3d point) => PlaneSplit.Inside(side.Chords, side.S.Inverse(point, side.Centre));
        for (int i = -36; i <= 36; i++)
        {
            double phi = Math.PI / 2 * i / 40, s = 2 * Math.Sqrt(major * r * Math.Cos(phi));
            foreach (double way in new[] { 1.0, -1.0 })
            {
                var point = foot + along * (way * s) + (inward * Math.Cos(phi) + up * Math.Sin(phi)) * r;
                if (On(pipeSide, point) && On(ringSide, point)) return null;
            }
        }
        return new List<Curve3> { new Ellipse3(foot, inward * r, up * r) };
    }

    /// <summary>
    /// Two round rings of the same thickness whose tubes run along circles that lie in one plane and touch (from
    /// outside, an S; or one inside the other, a bend that tightens): the rings touch all along the cross-section
    /// they share at that point, and run smoothly into each other there. That circle is given, provided the two
    /// faces lie against each other only: if points of the one are found inside the other ring, they pass through
    /// each other as well, which is not this case (nothing is returned).
    /// </summary>
    private static List<Curve3>? Kiss(TorusSurface a, Side sa, TorusSurface b, Side sb, double tol)
    {
        if (!a.TryRound(out double scaleA) || !b.TryRound(out double scaleB)) return null;
        double ra = a.R * scaleA, rb = b.R * scaleB, thick = a.Rt * scaleA;
        Vec3d up = a.C.Normalized(), between = b.O - a.O;
        double apart = between.Length;
        if (Math.Abs(b.Rt * scaleB - thick) > tol || Math.Abs(Math.Abs(Vec3d.Dot(up, b.C.Normalized())) - 1) > 1e-12 || Math.Abs(Vec3d.Dot(between, up)) > tol || apart < tol) return null;
        // Where the two circles touch: on the line of centres, from outside or with one inside the other.
        Vec3d towards = between / apart, at;
        if (Math.Abs(apart - (ra + rb)) <= tol) at = a.O + towards * ra;
        else if (Math.Abs(apart - Math.Abs(ra - rb)) <= tol) at = a.O + towards * (ra > rb ? ra : -ra);
        else return null;
        foreach (var (own, other) in new[] { (sa, sb), (sb, sa) })
            for (int i = 0; i <= 24; i++)
                for (int j = 0; j <= 24; j++)
                {
                    var point = own.S.At(own.ULo + (own.UHi - own.ULo) * i / 24, own.VLo + (own.VHi - own.VLo) * j / 24);
                    if (other.S.Offset(point, other.Centre) * (other.Face.Sense ? 1 : -1) < -100 * tol && PlaneSplit.Inside(other.Chords, other.S.Inverse(point, other.Centre))) return null;
                }
        var out1 = (at - a.O).Normalized();
        return new List<Curve3> { new Ellipse3(at, out1 * thick, up * thick) };
    }

    /// <summary>
    /// Whether two faces are certainly clear of each other. Each face is covered with a net of points fine enough
    /// that no point of the face is farther than a known distance from one of them; if every point of one net is
    /// farther from every point of the other than those two distances together, the faces cannot touch. Tried with
    /// finer nets twice over before giving up (which says nothing: the faces may still be clear of each other).
    /// </summary>
    private static bool Apart(Side a, Side b, int levels = 3)
    {
        for (int level = 0, cells = 256; level < levels; level++, cells *= 4)
        {
            var (netA, reachA) = Net(a, cells);
            var (netB, reachB) = Net(b, cells);
            double need = reachA + reachB, least = double.MaxValue;
            foreach (var p in netA)
                foreach (var q in netB)
                    least = Math.Min(least, Vec3d.Distance(p, q));
            if (least > need) return true;
            // Each finer net halves what is needed: no use going on when that cannot be enough.
            if (least <= need / (level == 0 ? 4 : 2)) return false;
        }
        return false;
    }

    /// <summary>
    /// Whether an edge is certainly clear of a face: points along the edge close enough together that no point of
    /// it is farther from one of them than a known distance, against the face's net (see <see cref="Apart"/>).
    /// False says nothing.
    /// </summary>
    private static bool EdgeApart(Edge e, Side face)
    {
        const int n = 32;
        var along = new Vec3d[n + 1];
        double step = 0;
        for (int i = 0; i <= n; i++)
        {
            along[i] = e.Curve!.At(e.T0 + (e.T1 - e.T0) * i / n);
            if (i > 0) step = Math.Max(step, Vec3d.Distance(along[i], along[i - 1]));
        }
        // (Half a step at most to the nearest point, and a little over for the curve bending between two.)
        double reachE = 0.6 * step;
        var (net, reach) = Net(face, 256);
        double need = reachE + reach, least = double.MaxValue;
        foreach (var p in along)
            foreach (var q in net)
                least = Math.Min(least, Vec3d.Distance(p, q));
        return least > need;
    }

    /// <summary>
    /// Whether one face lies wholly on one side of another face's surface, touching it at most: asked at a fine net
    /// of points over the face (its whole (u, v) window, so rather more than the face). Such a pair has no curve to
    /// be cut along. (A dip through the surface shallower than the net is fine is not seen; a Boolean's result is
    /// checked as a body and by its volume, which is the guard against that.)
    /// </summary>
    private static bool OnOneSide(Side face, Side of, double tol)
    {
        var (net, _) = Net(face, 4096);
        bool above = false, below = false;
        foreach (var point in net)
        {
            double off = of.S.Offset(point, of.Centre);
            if (double.IsNaN(off)) return false;
            if (off > tol) above = true; else if (off < -tol) below = true;
            if (above && below) return false;
        }
        // And the other way about, for a thing smaller than the net is fine (a ball of 0.2 mm sitting on a shaft's
        // side, between four points of the shaft's net: every one of them is outside the ball, and the shaft's
        // side was taken to lie clear of it). Where the other face has points on both sides of this one's surface,
        // each of them over this face itself, it passes through this face, and this face is not on one side of it.
        bool over = false, under = false;
        foreach (var point in Net(of, 1024).Points)
        {
            double off = face.S.Offset(point, face.Centre);
            if (double.IsNaN(off) || Math.Abs(off) <= tol || (off > 0 ? over : under)) continue;
            var uv = face.S.Inverse(point, face.Centre);
            if (!PlaneSplit.Inside(face.Chords, uv)) continue;
            if (off > 0) over = true; else under = true;
            if (over && under) return false;
        }
        return true;
    }

    /// <summary>Points over a face's stretch of its surface (the whole (u, v) window its outline lies in), and how far from one of them a point of the face can be at most.</summary>
    private static (List<Vec3d> Points, double Reach) Net(Side side, int cells)
    {
        side.Nets ??= new();
        if (!side.Nets.TryGetValue(cells, out var have)) side.Nets[cells] = have = NetMade(side, cells);
        return have;
    }
    private static (List<Vec3d> Points, double Reach) NetMade(Side side, int cells)
    {
        Vec3d At(double i, int n, double j, int m) => side.S.At(side.ULo + (side.UHi - side.ULo) * i / n, side.VLo + (side.VHi - side.VLo) * j / m);
        // How long the window is each way, to make the cells about square.
        double longU = 0, longV = 0;
        for (int i = 0; i <= 8; i++)
        {
            double alongU = 0, alongV = 0;
            for (int j = 0; j < 8; j++) { alongU += Vec3d.Distance(At(j, 8, i, 8), At(j + 1, 8, i, 8)); alongV += Vec3d.Distance(At(i, 8, j, 8), At(i, 8, j + 1, 8)); }
            longU = Math.Max(longU, alongU); longV = Math.Max(longV, alongV);
        }
        int n = (int)Math.Clamp(Math.Round(Math.Sqrt(cells * (longU + 1e-300) / (longV + 1e-300))), 8, cells / 8), m = cells / n;
        var points = new List<Vec3d>((n + 1) * (m + 1));
        var grid = new Vec3d[n + 1, m + 1];
        double stepU = 0, stepV = 0;
        for (int i = 0; i <= n; i++)
            for (int j = 0; j <= m; j++)
            {
                points.Add(grid[i, j] = At(i, n, j, m));
                if (i > 0) stepU = Math.Max(stepU, Vec3d.Distance(grid[i, j], grid[i - 1, j]));
                if (j > 0) stepV = Math.Max(stepV, Vec3d.Distance(grid[i, j], grid[i, j - 1]));
            }
        // Half a cell each way at most, and a little over for the surface bending between the points.
        return (points, 0.6 * (stepU + stepV));
    }

    /// <summary>The curves in which the surfaces of two faces cut each other (faces on one surface are not asked about).</summary>
    /// <param name="crossings">Filled with the points where the curves given cross each other, if they do.</param>
    private static List<Curve3> Meet(Side sa, Side sb, double tol, List<Vec3d>? crossings = null)
    {
        Surface p = sa.S, q = sb.S;
        // Flat faces in parallel planes do not meet.
        if (p is PlaneSurface pa && q is PlaneSurface pb && Vec3d.Cross(Vec3d.Cross(pa.X, pa.Y).Normalized(), Vec3d.Cross(pb.X, pb.Y).Normalized()).Length <= 1e-12) return new List<Curve3>();
        // The wall of an outline wrapped round a cylinder (Wrap) against a cylinder about the same axis: the wall's own
        // line at that radius, which is known exactly. (The wall of an emboss against the face it stands on.)
        foreach (var (wallSide, round) in new[] { (p, q), (q, p) })
            if (round is CylinderSurface c && c.TryRound(out var along, out double radius) && Wrap.AsWall(wallSide) is { } wall
                && Vec3d.Cross(along, wall.Axis).Length <= 1e-12)
            {
                var off = c.O - wall.Origin;
                if ((off - wall.Axis * Vec3d.Dot(off, wall.Axis)).Length > tol) break;
                if (radius < wall.R0 - tol || radius > wall.R1 + tol) return new List<Curve3>();
                return new List<Curve3> { wall.At(radius) };
            }
        // The flank of a thread (Helical) against what is round about its axis (the shaft or bore, a chamfer, a flat
        // end): curves that are known exactly.
        foreach (var (ruled, round) in new[] { (p, q), (q, p) })
            if (ruled is LoftSurface && Helical.Meets(ruled, round, tol) is { } known)
                return known;
        // A surface of straight lines between two curves against a flat face: each line meets the plane where a
        // formula says (Ruled).
        foreach (var (ruled, level, side) in new[] { (p, q, sa), (q, p, sb) })
            if (ruled is LoftSurface or OffsetSurface { Basis: ExtrusionSurface { Basis: BSpline3 } } && level is PlaneSurface across)
            {
                var normal = Vec3d.Cross(across.X, across.Y).Normalized();
                if (Ruled.PlaneSections(ruled, normal, Vec3d.Dot(normal, across.O), side.ULo, side.UHi, side.VLo, side.VHi, tol) is { } sections) return sections;
            }
        // And against a cylinder, a cone or a ball (a hole drilled across a thread, a ball end mill through the side
        // of an extruded spline): each line meets it in two points or none.
        foreach (var (ruled, round, side) in new[] { (p, q, sa), (q, p, sb) })
            if (Ruled.Has(ruled) && round is CylinderSurface or ConeSurface or SphereSurface
                && Ruled.SquareSections(ruled, round, side.ULo, side.UHi, side.VLo, side.VHi, tol) is { } sections)
                return sections;
        // And against a ring (a round along an arc): four points, two or none, by a polynomial.
        foreach (var (ruled, round, side) in new[] { (p, q, sa), (q, p, sb) })
            if (Ruled.Has(ruled) && round is TorusSurface
                && Ruled.PolySections(ruled, round, side.ULo, side.UHi, side.VLo, side.VHi, tol, crossings) is { } sections)
            {
                // The curves are put together from meeting points followed from line to line, and a point followed
                // onto the wrong one of four gives a curve that looks sound and is not where the surfaces meet: the
                // body made with it is whole, and its volume wrong. So every curve is checked against the ring
                // itself before it is used, and where one is off, the pair is followed step by step instead.
                if (OnTheRing(sections, round, 100 * tol)) return sections;
                return General(sa, sb, tol) ?? throw NotYet("a ruled face meets a ring in a curve that cannot be followed yet");
            }
        // A free-form face against anything (a flat face too): there are no formulas for its sections, so the curve
        // is followed step by step.
        if (p is FreeSurface || q is FreeSurface) return General(sa, sb, tol) ?? throw NotYet("a free-form face meets another face in a curve that cannot be followed yet");
        // A flat face at a slant through the surface of a turned curve (the bar of an ellipse swept round an arc, cut
        // off on a plane that neither holds its axis nor stands square to it): no formula for that section, and the
        // curve is followed step by step like a free-form face's.
        foreach (var (level, turned) in new[] { (p, q), (q, p) })
            if (level is PlaneSurface slanted && turned is RevolutionSurface about && !Sections.Covers(about, Vec3d.Cross(slanted.X, slanted.Y).Normalized(), slanted.O))
                return General(sa, sb, tol) ?? throw NotYet("a flat face meets the surface of a turned curve at a slant, in a curve that cannot be followed yet");
        // A flat face against anything: the plane's section of the other surface.
        if (p is PlaneSurface flat) { var n = Vec3d.Cross(flat.X, flat.Y).Normalized(); return Sections.Of(q, n, Vec3d.Dot(n, flat.O), sb.ULo, sb.UHi, sb.VLo, sb.VHi, touching: true, tol: tol, crossings: crossings); }
        if (q is PlaneSurface flat2) { var n = Vec3d.Cross(flat2.X, flat2.Y).Normalized(); return Sections.Of(p, n, Vec3d.Dot(n, flat2.O), sa.ULo, sa.UHi, sa.VLo, sa.VHi, touching: true, tol: tol, crossings: crossings); }

        // Two spheres meet in the circle where the plane of equal power cuts either of them.
        if (p is SphereSurface s1 && q is SphereSurface s2 && s1.TryRound(out double r1) && s2.TryRound(out double r2))
        {
            var between = s2.O - s1.O;
            double dist = between.Length;
            if (dist <= tol) { if (Math.Abs(r1 - r2) <= tol) throw NotYet("the two bodies share a curved face"); return new List<Curve3>(); }
            var n = between / dist;
            return Sections.Of(p, n, Vec3d.Dot(n, s1.O) + (dist * dist + r1 * r1 - r2 * r2) / (2 * dist), sa.ULo, sa.UHi, sa.VLo, sa.VHi);
        }

        // Any line through a sphere's centre is an axis of it, so against another round surface it takes that one's.
        var axisP = Axis(p); var axisQ = Axis(q);
        if (p is SphereSurface ballP && axisQ != null) axisP = (ballP.O, axisQ.Value.Dir);
        if (q is SphereSurface ballQ && axisP != null) axisQ = (ballQ.O, axisP.Value.Dir);
        if (axisP is { } ax && axisQ is { } bx && Vec3d.Cross(ax.Dir, bx.Dir).Length <= 1e-12)
        {
            var apart = bx.Origin - ax.Origin;
            apart -= ax.Dir * Vec3d.Dot(apart, ax.Dir);
            if (apart.Length <= tol)
            {
                // Two cylinders about one axis (the root of a thread's groove inside its shaft): apart all the way
                // round, or one surface.
                if (p is CylinderSurface roundP && q is CylinderSurface roundQ && roundP.TryRound(out _, out double radiusP) && roundQ.TryRound(out _, out double radiusQ) && Math.Abs(radiusP - radiusQ) > tol)
                    return new List<Curve3>();
                // One axis for both: they can only meet in circles round it, at the heights where the outline curve
                // of one (its points at u = 0) passes through the other's surface. The outline is taken from the one
                // that is not a sphere, whose own (u, v) are laid out round this axis.
                var (g, gs, o, os) = p is SphereSurface ? (q, sb, p, sa) : (p, sa, q, sb);
                var steps = new List<double>();
                for (int i = 0; i <= 256; i++) steps.Add(gs.VLo + (gs.VHi - gs.VLo) * i / 256);
                double F(double v) => o.Offset(g.At(0, v), os.Centre);
                if (steps.All(v => Math.Abs(F(v)) <= tol)) throw NotYet("the two bodies share a curved face");
                var circles = new List<Curve3>();
                var heights = Geo.Roots(steps, F);
                // Two crossings with the surfaces no further apart than the tolerance all the way between them are
                // one place where they touch (a ball in a pipe of its own size: by the last digit of its radius the
                // ball's outline dips through the pipe's and comes back a ten-millionth further on).
                heights.Sort();
                for (int i = 0; i + 1 < heights.Count; i++)
                {
                    double between = 0.5 * (heights[i] + heights[i + 1]);
                    if (Math.Abs(F(between)) > tol || Math.Abs(F(0.25 * heights[i] + 0.75 * heights[i + 1])) > tol || Math.Abs(F(0.75 * heights[i] + 0.25 * heights[i + 1])) > tol) continue;
                    heights[i] = between;
                    heights.RemoveAt(i + 1);
                }
                // Where the outline only touches the other surface (a ball in a bore of its own size): the lowest
                // point of the distance between two steps on the same side, if it comes down to nothing. And where
                // it dips through and comes back between two steps (a ball a few thousandths larger than its bore,
                // in a bore a hundred long: the two circles are a third of a millimetre apart, the steps more):
                // both crossings, one on each side of the lowest point. (Looked for as the lowest point of the
                // distance's size, the search came to rest on one of the two crossings and gave that one alone.)
                for (int i = 1; i + 1 < steps.Count; i++)
                {
                    double fa = F(steps[i - 1]), fm = F(steps[i]), fb = F(steps[i + 1]);
                    if ((fa < 0) != (fb < 0) || (fm < 0) != (fa < 0) || Math.Abs(fm) > Math.Abs(fa) || Math.Abs(fm) > Math.Abs(fb)) continue;
                    double side = fa < 0 ? -1 : 1, lo = steps[i - 1], hi = steps[i + 1];
                    for (int it = 0; it < 60; it++)
                    {
                        double m1 = lo + 0.381966 * (hi - lo), m2 = lo + 0.618034 * (hi - lo);
                        if (side * F(m1) < side * F(m2)) hi = m2; else lo = m1;
                    }
                    double least = 0.5 * (lo + hi), depth = side * F(least);
                    bool Known(double v) => heights.Any(h => Math.Abs(h - v) <= 1e-6 * (1 + Math.Abs(v)));
                    if (depth < -tol)
                    {
                        foreach (var (from, to) in new[] { (steps[i - 1], least), (least, steps[i + 1]) })
                            foreach (double crossing in Geo.Roots(new[] { from, to }, F))
                                if (!Known(crossing)) heights.Add(crossing);
                    }
                    else if (Math.Abs(depth) <= tol && !Known(least)) heights.Add(least);
                }
                foreach (double v in heights)
                {
                    var on = g.At(0, v);
                    var uv = o.Inverse(on, os.Centre);
                    if (Vec3d.Distance(o.At(uv.X, uv.Y), on) > 100 * tol) continue;
                    var centre = ax.Origin + ax.Dir * Vec3d.Dot(on - ax.Origin, ax.Dir);
                    // The circle with that surface's own angle as its parameter.
                    if (Vec3d.Distance(on, centre) > tol) circles.Add(new Ellipse3(centre, on - centre, g.At(Math.PI / 2, v) - centre));
                }
                return circles;
            }
            if (p is CylinderSurface c1 && q is CylinderSurface c2 && c1.TryRound(out _, out double ra) && c2.TryRound(out _, out double rb))
            {
                // Parallel cylinders: two straight lines where their circles cross, seen along the axes.
                double dist = apart.Length;
                double along = (dist * dist + ra * ra - rb * rb) / (2 * dist);
                Vec3d x = apart / dist, y = Vec3d.Cross(ax.Dir, x);
                // Touching, one outside or inside the other: the one line they share (no cut, but where bodies
                // lying against each other meet).
                if (Math.Abs(dist - (ra + rb)) <= tol || Math.Abs(dist - Math.Abs(ra - rb)) <= tol) return new List<Curve3> { new Line3(ax.Origin + x * (along > 0 ? ra : -ra), c1.C) };
                if (dist >= ra + rb || dist <= Math.Abs(ra - rb)) return new List<Curve3>();
                double half = Math.Sqrt(ra * ra - along * along);
                return new List<Curve3> { new Line3(ax.Origin + x * along + y * half, c1.C), new Line3(ax.Origin + x * along - y * half, c1.C) };
            }
        }
        // Two cylinders side by side, one or both of them oval: straight lines along both (see Beside).
        if (p is CylinderSurface besideP && q is CylinderSurface besideQ && Beside(besideP, besideQ, tol) is { } lines) return lines;
        // Two cylinders of one size whose axes cross (a tee or a cross of two pipes): they meet in two ellipses, each
        // in the plane through the common perpendicular of the axes and one of the two lines halfway between them.
        // The ellipses cross each other at the two ends of that perpendicular, which are given as points to stop at.
        if (p is CylinderSurface k1 && q is CylinderSurface k2 && k1.TryRound(out _, out double rk1) && k2.TryRound(out _, out double rk2) && Math.Abs(rk1 - rk2) <= tol
            && axisP is { } a1 && axisQ is { } a2)
        {
            Vec3d d1 = a1.Dir.Normalized(), d2 = a2.Dir.Normalized(), across = Vec3d.Cross(d1, d2);
            double sine = across.Length;
            if (sine > 1e-9 && Math.Abs(Vec3d.Dot(a2.Origin - a1.Origin, across / sine)) <= tol)
            {
                var common = across / sine;
                var centre = a1.Origin + d1 * (Vec3d.Dot(Vec3d.Cross(a2.Origin - a1.Origin, d2), across) / (sine * sine));
                var ellipses = new List<Curve3>();
                foreach (var between in new[] { (d1 + d2).Normalized(), (d1 - d2).Normalized() })
                    ellipses.Add(new Ellipse3(centre, common * rk1, between * (rk1 / Vec3d.Cross(between, d1).Length)));
                crossings?.Add(centre + common * rk1); crossings?.Add(centre - common * rk1);
                return ellipses;
            }
        }
        // A cylinder and a ring of the same thickness that touch from outside at one point (the round along a straight
        // edge and the round along an arc that touches that edge, where the face between them narrows to nothing).
        foreach (var (straight, ring) in new[] { (p, q), (q, p) })
            if (straight is CylinderSurface tube && ring is TorusSurface hoop && Ridge(tube, hoop, tol, crossings) is { } ridge) return ridge;
        // A cylinder carried on by a ring of the same thickness (a straight pipe into an elbow, the round along a
        // straight edge into the round of the corner after it).
        foreach (var (straight, ring, ss, rs) in new[] { (p, q, sa, sb), (q, p, sb, sa) })
            if (straight is CylinderSurface pipe && ring is TorusSurface elbow && Elbow(pipe, ss, elbow, rs, tol) is { } joint) return joint;
        // Two rings of the same thickness running smoothly into each other (two elbows of a pipe, one after the
        // other; the rounds along two arcs that go into each other).
        if (p is TorusSurface ringA && q is TorusSurface ringB && Kiss(ringA, sa, ringB, sb, tol) is { } shared) return shared;
        // A cylinder or cone passing right through another surface (a cross-drilled hole), or part of the way
        // through it: followed along its straight rulings.
        // (Not along the lines of a cone whose own tip lies in the other surface: see TipIn.)
        foreach (var (driver, other) in new[] { (p, q), (q, p) })
            if (driver is CylinderSurface or ConeSurface && !TipIn(driver, other, tol) && Through(driver, other, tol) is { } through) return through;
        foreach (var (driver, other) in new[] { (p, q), (q, p) })
            if (driver is CylinderSurface or ConeSurface && !TipIn(driver, other, tol) && PartWay(driver, other, tol, crossings) is { } partly) return partly;
        // Any other pair: followed step by step, where the surfaces cross cleanly (see March.cs).
        if (General(sa, sb, tol) is { } followed) return followed;
        throw NotYet("two curved faces meet in a curve that cannot be followed yet");
    }

    /// <summary>
    /// The straight lines in which two cylinders with the same direction meet, when they are not both round (two
    /// round ones have a formula of their own): seen along that direction they are two ellipses, and the lines stand
    /// where those cross or touch. The first ellipse is walked round, and at each place how far inside or outside
    /// the second it is: (x, y) in the second ellipse's own half axes gives x² + y² − 1, nothing on the ellipse.
    /// Null when the cylinders do not have one direction, or are both round.
    /// </summary>
    private static List<Curve3>? Beside(CylinderSurface p, CylinderSurface q, double tol)
    {
        var along = p.C.Normalized();
        if (Vec3d.Cross(along, q.C.Normalized()).Length > 1e-12) return null;
        if (p.TryRound(out _, out _) && q.TryRound(out _, out _)) return null;
        Vec3d Flat(Vec3d w) => w - along * Vec3d.Dot(w, along);
        Vec3d a = Flat(q.A), b = Flat(q.B), centre = Flat(q.O - p.O);
        double aa = Vec3d.Dot(a, a), ab = Vec3d.Dot(a, b), bb = Vec3d.Dot(b, b), det = aa * bb - ab * ab;
        if (!(det > 1e-18 * aa * bb)) return null;
        double Out(double u)
        {
            var w = Flat(p.A) * Math.Cos(u) + Flat(p.B) * Math.Sin(u) - centre;
            double wa = Vec3d.Dot(w, a), wb = Vec3d.Dot(w, b), x = (wa * bb - wb * ab) / det, y = (wb * aa - wa * ab) / det;
            return x * x + y * y - 1;
        }
        const int n = 1440;
        var steps = new List<double>();
        for (int i = 0; i <= n; i++) steps.Add(MathX.TwoPi * i / n);
        var values = steps.Select(Out).ToList();
        // (One and the same cylinder: its faces are told to be on one surface before this is asked.)
        if (values.All(v => Math.Abs(v) <= 1e-9)) throw NotYet("the two bodies share a curved face");
        var found = Geo.Roots(steps, Out);
        // Touching: where the first ellipse comes nearest to the second without crossing it, if that is within
        // the tolerance (in x² + y² − 1 a distance d shows as about 2·d over the smaller half axis).
        double smaller = Math.Sqrt(Math.Min(aa, bb));
        for (int i = 0; i < n; i++)
        {
            double before = values[(i + n - 1) % n], here = values[i], after = values[i + 1];
            if (here > 0 != before > 0 || here > 0 != after > 0 || Math.Abs(here) > Math.Abs(before) || Math.Abs(here) > Math.Abs(after)) continue;
            double side = here < 0 ? -1 : 1, first = steps[i] - MathX.TwoPi / n, last = steps[i] + MathX.TwoPi / n, lo = first, hi = last;
            for (int k = 0; k < 60; k++)
            {
                double m1 = lo + 0.381966 * (hi - lo), m2 = lo + 0.618034 * (hi - lo);
                if (side * Out(m1) < side * Out(m2)) hi = m2; else lo = m1;
            }
            double least = 0.5 * (lo + hi), depth = side * Out(least);
            // (Through and back between two steps: both crossings, as for the circles above.)
            if (depth * smaller / 2 < -tol)
            {
                foreach (var (from, to) in new[] { (first, least), (least, last) })
                    foreach (double crossing in Geo.Roots(new[] { from, to }, Out))
                        if (!found.Any(u => Math.Abs(u - crossing) <= 1e-9)) found.Add(crossing);
            }
            else if (Math.Abs(depth) * smaller / 2 <= tol && !found.Any(u => Math.Abs(u - least) <= 1e-6)) found.Add(least);
        }
        var lines = new List<Curve3>();
        foreach (double u in found)
        {
            if (u >= MathX.TwoPi - 1e-12 && found.Any(o => o <= 1e-12)) continue;      // (the place the walk starts and ends, found twice)
            lines.Add(new Line3(p.O + p.A * Math.Cos(u) + p.B * Math.Sin(u), p.C));
        }
        return lines;
    }

    /// <summary>
    /// Whether this is a cone whose own tip lies in the other surface. Every one of its straight lines runs through
    /// the tip, so every one of them meets the other surface there, whatever else it does: one of the "two
    /// crossings" of each line is the tip itself, the curve made of them stands still at the tip for half its
    /// length, and the pieces it is cut into there do not meet their ends. The cut is then followed along the
    /// other surface's lines if it has any (which is the order in which this came out right already: the same two
    /// bodies named the other way round), and step by step if not.
    /// </summary>
    private static bool TipIn(Surface driver, Surface other, double tol)
    {
        if (driver is not ConeSurface cone || cone.DR == 0) return false;
        var tip = cone.O + cone.C * (-cone.R0 / cone.DR);
        return Math.Abs(other.Offset(tip, new Vec2d(double.NaN, double.NaN))) <= 100 * tol;
    }

    /// <summary>
    /// The curves in which a cylinder or cone meets another surface when only some of its rulings pass through that
    /// surface (a hole drilled into the side of a shaft so far off centre that it breaks out of it): for each stretch
    /// of rulings that do, one closed curve (see <see cref="Trace"/>). Also when all of them do but one only touches
    /// it, where the curves cross (a pinch, see there). Null when this does not apply or does not work out.
    /// </summary>
    /// <param name="crossings">Filled with the points where the curves cross themselves, if a list is given.</param>
    private static List<Curve3>? PartWay(Surface driver, Surface other, double tol, List<Vec3d>? crossings = null)
    {
        double[]? Roots(double u)
        {
            driver.Eval(u, 0, out var p0, out _, out var dv);
            var roots = other.LineRoots(new Line3(p0, dv));
            return roots == null ? null : roots.ToArray();
        }
        double middle = Math.PI;
        var curves = Trace.Closed(Roots, (u, v) => driver.At(u, v), MathX.TwoPi,
            p => Math.Max(Math.Abs(driver.Offset(p, new Vec2d(middle, 0))), Math.Abs(other.Offset(p, new Vec2d(double.NaN, double.NaN)))), tol, whole: true, pinches: crossings, looks: Looks(driver, other));
        return curves is { Count: > 0 } ? curves : null;
    }

    /// <summary>
    /// How many of a cylinder's or cone's rulings have to be looked at so that the other surface cannot stand
    /// between two of them unseen: 720 as a rule, more where the other surface is thinner than the rulings are
    /// apart.
    /// </summary>
    /// <remarks>
    /// 720 rulings round a shaft of 100 mm are 0.44 mm apart. A pin of 0.4 mm straight through it then has, as
    /// often as not, no ruling at all passing through it, and the shaft's side was taken not to meet the pin's:
    /// the hole was not made, and nothing said so (the body came back whole). The same for a small ball or a thin
    /// ring on a large post. So: where the other surface is round and thin, as many rulings as put two of them
    /// across its radius (up to 400,000; each costs a quadratic).
    /// </remarks>
    private static int Looks(Surface driver, Surface other)
    {
        var (thin, where) = other switch
        {
            CylinderSurface c => (Math.Min(c.A.Length, c.B.Length), c.O),
            SphereSurface s => (Math.Min(s.A.Length, Math.Min(s.B.Length, s.C.Length)), s.O),
            TorusSurface t => (Math.Abs(t.Rt) * Math.Min(t.A.Length, Math.Min(t.B.Length, t.C.Length)), t.O),
            _ => (0.0, Vec3d.Zero),
        };
        double wide = driver switch
        {
            CylinderSurface c => Math.Max(c.A.Length, c.B.Length),
            // (A cone's rulings are farthest apart at its wide end. Its radius at the height of the other surface's
            // own middle and at its own start: the larger. A long thin thing that meets the cone far from both is
            // not covered by this.)
            ConeSurface k => Math.Max(Math.Abs(k.R0), Math.Abs(k.R0 + Vec3d.Dot(where - k.O, k.C) / k.C.LengthSquared * k.DR)) * Math.Max(k.A.Length, k.B.Length),
            _ => 0,
        };
        if (!(thin > 0) || !(wide > 0)) return 720;
        double apart = MathX.TwoPi * wide / 720;
        if (thin >= apart) return 720;
        return (int)Math.Min(400000, Math.Ceiling(2 * MathX.TwoPi * wide / thin));
    }

    /// <summary>
    /// The curves in which a cylinder or cone meets another surface when every one of its rulings (the straight lines
    /// it is made of) passes through that surface exactly twice: one closed curve through the first crossings and
    /// one through the second, each running by the cylinder's own angle u. Empty when no ruling meets the surface;
    /// null when some do and some do not (the curves would then turn back on themselves, which is not handled).
    /// </summary>
    /// <remarks>
    /// Such a curve has no simple formula (it is of the fourth degree), so it is stored as a cubic spline through
    /// exact points with exact directions, with pieces added until it is within the tolerance of the true curve
    /// halfway between them.
    /// </remarks>
    private static List<Curve3>? Through(Surface driver, Surface other, double tol)
    {
        // The ruling at u: the surface is S(u, 0) + v·∂v there, so a root of the line is the v of the crossing.
        (Vec3d P, Vec3d D)? Crossing(double u, int which)
        {
            driver.Eval(u, 0, out var p0, out _, out var dv);
            var roots = other.LineRoots(new Line3(p0, dv));
            if (roots == null || roots.Count != 2) return null;
            double v = roots[which];
            driver.Eval(u, v, out var point, out var su, out var sv);
            // Along the curve the point stays on the other surface: n·(∂u + ∂v·v') = 0 gives v' and so the direction.
            var uv = other.Inverse(point, new Vec2d(double.NaN, double.NaN));
            var n = other.Normal(uv.X, uv.Y);
            double across = Vec3d.Dot(n, sv);
            if (Math.Abs(across) <= 1e-9 * sv.Length) return null;
            return (point, su - sv * (Vec3d.Dot(n, su) / across));
        }
        int hit = 0, missed = 0;
        double narrowest = double.MaxValue, widest = 0;
        for (int i = 0; i < 720; i++)
        {
            driver.Eval(MathX.TwoPi * i / 720, 0, out var p0, out _, out var dv);
            var roots = other.LineRoots(new Line3(p0, dv));
            if (roots == null) return null;
            if (roots.Count == 2) { hit++; narrowest = Math.Min(narrowest, roots[1] - roots[0]); widest = Math.Max(widest, roots[1] - roots[0]); } else missed++;
        }
        if (hit == 0)
        {
            // None of 720 meets it. That is no meeting only if the other surface cannot stand between two of them
            // (see Looks): otherwise more of them are looked at, and if one does meet it, this is not the case of
            // every ruling passing through (some do, some do not: null).
            int looks = Looks(driver, other);
            for (int i = 0; i < looks && looks > 720; i++)
            {
                driver.Eval(MathX.TwoPi * i / looks, 0, out var p0, out _, out var dv);
                var roots = other.LineRoots(new Line3(p0, dv));
                if (roots == null || roots.Count > 0) return null;
            }
            return new List<Curve3>();
        }
        if (missed > 0) return null;
        // Where the two crossings of a ruling come close together, the cylinder may only touch the surface along
        // that ruling: the curves cross there and do not run smoothly by u. That is the other method's case.
        if (narrowest < 0.05 * widest) return null;

        var curves = new List<Curve3>();
        for (int which = 0; which < 2; which++)
        {
            BSpline3? fitted = null;
            for (int n = 64; n <= 1024 && fitted == null; n *= 2)
            {
                var knots = new List<double> { 0, 0, 0, 0 }; var poles = new List<Vec3d>();
                var first = Crossing(0, which);
                if (first == null) return null;
                var (p0, d0) = first.Value;
                poles.Add(p0);
                bool ok = true;
                for (int i = 1; i <= n && ok; i++)
                {
                    double ub = i == n ? MathX.TwoPi : MathX.TwoPi * i / n, h = MathX.TwoPi / n;
                    // The last piece ends exactly where the first began.
                    var next = i == n ? first : Crossing(ub, which);
                    if (next == null) return null;
                    var (p1, d1) = next.Value;
                    poles.Add(p0 + d0 * (h / 3)); poles.Add(p1 - d1 * (h / 3)); poles.Add(p1);
                    for (int k = 0; k < (i == n ? 4 : 3); k++) knots.Add(ub);
                    p0 = p1; d0 = d1;
                }
                var spline = new BSpline3(3, knots.ToArray(), poles.ToArray());
                for (int i = 0; i < n && ok; i++)
                {
                    double um = MathX.TwoPi * (i + 0.5) / n;
                    var exact = Crossing(um, which);
                    if (exact == null) return null;
                    ok = Vec3d.Distance(spline.At(um), exact.Value.P) <= tol;
                }
                if (ok) fitted = spline;
            }
            if (fitted == null) return null;
            curves.Add(fitted);
        }
        return curves;
    }

    /// <summary>The axis of a round cylinder, cone, sphere (its polar axis) or torus; null for anything else.</summary>
    private static (Vec3d Origin, Vec3d Dir)? Axis(Surface s) => s switch
    {
        CylinderSurface c when c.TryRound(out var d, out _) => (c.O, d),
        ConeSurface k when k.TryRound(out var d) => (k.O, d),
        SphereSurface sp when sp.TryRound(out _) => (sp.O, sp.C.Normalized()),
        TorusSurface t when t.TryRound(out _) => (t.O, t.C.Normalized()),
        _ => null,
    };
}
