using TarazedCad.Geometry;
using TarazedCad.Mathematics;
using TarazedCad.Step.Reading;

namespace TarazedCad.Kernel.Brep;

/// <summary>
/// Turns a shape into the triangle mesh the viewport, the picking code and the mesh exporters use.
/// </summary>
/// <remarks>
/// Every edge is sampled once, and both faces beside it use those same points, so the mesh has no gaps along edges.
/// Each face is then triangulated in its flat (u, v) plane: the boundary loops become polygons (through the coedges'
/// pcurves), the polygons are triangulated, and on curved surfaces grid points are added inside so the facets follow
/// the curvature. The triangulation steps are the ones the STEP reader uses (ear clipping, Delaunay flips, point
/// insertion).
/// </remarks>
internal static class Tessellator
{
    /// <summary>The sample parameters and points of an edge (shared by the faces on both sides).</summary>
    private sealed record EdgeSamples(double[] T, Vec3d[] P);

    /// <param name="toDraw">
    /// Whether the mesh is the one to be shown (BrepKernel.Tessellate), and not one the kernel makes to judge a
    /// body of its own by. (v155.) Two things are done for a mesh to be shown that were not done before: an
    /// inside point is kept where the triangulation has it (see FaceMesh, Put), and chords of two edges of one
    /// outline are halved until they do not cross (the last pass before the faces). Both close meshes that
    /// did not close, over bodies with nothing wrong with them. But the kernel also reads "its mesh does not
    /// close" as a sign of a body it should not hand out (a round that stops, BrepKernel.RoundABoss; a sweep,
    /// PathSweeps; and see BrepKernel.MeshToJudge), and a mesh that closes more often would let through what
    /// that sign has kept back: a lug on a cone rounded by 2, which nothing holds. So those go on getting the
    /// mesh as it always was.
    /// </param>
    public static ShapeMesh Run(BrepShape shape, TessellationOptions opt, bool toDraw = false)
    {
        double defl = opt.LinearDeflection, ang = Math.Max(opt.AngularDeflection, 0.01);
        if (opt.Relative) defl *= Math.Max(Bounds.Of(shape).Diagonal, 1e-9);
        defl = Math.Max(defl, 1e-7);
        var mesh = new ShapeMesh();
        var edges = shape.Edges();
        var samples = new Dictionary<Edge, EdgeSamples>(ReferenceEqualityComparer.Instance);
        foreach (var e in edges)
        {
            if (e.IsDegenerate) continue;
            var ts = e.Curve!.Sample(e.T0, e.T1, defl, ang);
            // A closed edge needs at least three pieces to enclose anything.
            if (ReferenceEquals(e.V0, e.V1) && ts.Count < 4) ts = new List<double> { e.T0, e.T0 + (e.T1 - e.T0) / 3, e.T0 + (e.T1 - e.T0) * 2 / 3, e.T1 };
            var pts = ts.Select(e.Curve.At).ToArray();
            // The ends are the vertices themselves, so edges meeting at a vertex share that point exactly.
            pts[0] = e.V0.P; pts[^1] = e.V1.P;
            samples[e] = new EdgeSamples(ts.ToArray(), pts);
        }
        // Where an edge's row of points lies on the map of one of its faces: worked out once for the row as it is
        // and kept until the edge is given more points. (Every pass below and the face's own triangles ask for
        // these places, and on a free-form face each is a search on the surface: read from a parts library, a
        // lead screw's thread had each of its 11,000 boundary points looked up over thirty times.)
        var traces = new Dictionary<Coedge, (EdgeSamples Of, Vec2d[] Uv)>(ReferenceEqualityComparer.Instance);
        Vec2d[] Trace(Coedge c)
        {
            var es = samples[c.Edge];
            if (traces.TryGetValue(c, out var have) && ReferenceEquals(have.Of, es)) return have.Uv;
            var uv = new Vec2d[es.T.Length];
            for (int j = 0; j < uv.Length; j++) uv[j] = c.Pcurve.At(es.T[j]);
            traces[c] = (es, uv);
            return uv;
        }
        // A corner of a face that lies part way along another edge of the same face is a point of that edge. (A
        // hole with teeth whose tips reach the round outline: the outline is one whole circle, with no corners of
        // its own where the tips touch it. Drawn with chords that know nothing of the tips, the circle passes
        // inside them, the two outlines cross a hundred times, and no triangles fit between them. With the tips
        // among its points the outline and the hole meet at those points and nowhere else.)
        {
            double near = 1e-7 * Math.Max(1, Bounds.Of(shape).Diagonal);
            foreach (var face in shape.Faces)
            {
                if (face.Loops.Count < 2) continue;
                var corners = new HashSet<Vertex>(ReferenceEqualityComparer.Instance);
                foreach (var l in face.Loops)
                    foreach (var c in l.Coedges) { corners.Add(c.Edge.V0); corners.Add(c.Edge.V1); }
                foreach (var l in face.Loops)
                    foreach (var c in l.Coedges)
                    {
                        var e = c.Edge;
                        if (e.IsDegenerate) continue;
                        var had = samples[e];
                        var box = Box3d.Empty;
                        foreach (var q in had.P) box.Add(q);
                        // (A curved edge bulges beyond the box of its points by no more than it is drawn true to.)
                        double reach = near + 2 * defl;
                        List<(double T, Vec3d P)>? more = null;
                        foreach (var v in corners)
                        {
                            if (ReferenceEquals(v, e.V0) || ReferenceEquals(v, e.V1)) continue;
                            var p = v.P;
                            if (p.X < box.Min.X - reach || p.X > box.Max.X + reach || p.Y < box.Min.Y - reach || p.Y > box.Max.Y + reach || p.Z < box.Min.Z - reach || p.Z > box.Max.Z + reach) continue;
                            // From the nearest of the edge's points so far. (And only if the corner is anywhere
                            // near the edge as drawn: the curve is within the deflection of its chords.)
                            int nearest = 0;
                            double off = double.MaxValue;
                            for (int i = 0; i < had.P.Length; i++)
                            {
                                if (Vec3d.DistanceSquared(had.P[i], p) < Vec3d.DistanceSquared(had.P[nearest], p)) nearest = i;
                                if (i + 1 == had.P.Length) break;
                                Vec3d along = had.P[i + 1] - had.P[i];
                                double l2 = along.LengthSquared, at = l2 > 0 ? Math.Clamp(Vec3d.Dot(p - had.P[i], along) / l2, 0, 1) : 0;
                                off = Math.Min(off, Vec3d.Distance(p, had.P[i] + along * at));
                            }
                            if (off > reach) continue;
                            double t = e.Curve!.ParamOf(p, had.T[nearest]);
                            if (!(t > e.T0 + 1e-9 * (e.T1 - e.T0)) || !(t < e.T1 - 1e-9 * (e.T1 - e.T0))) continue;
                            if (Vec3d.Distance(e.Curve.At(t), p) > near) continue;
                            // (The corner's own point, so that both outlines have the very same one.)
                            (more ??= new List<(double, Vec3d)>()).Add((t, p));
                        }
                        if (more == null) continue;
                        var all = had.T.Select((t, i) => (T: t, P: had.P[i])).ToList();
                        foreach (var m in more)
                            if (!all.Any(x => Math.Abs(x.T - m.T) <= 1e-12 * Math.Max(1, Math.Abs(m.T)))) all.Add(m);
                        all.Sort((x, y) => x.T.CompareTo(y.T));
                        samples[e] = new EdgeSamples(all.Select(x => x.T).ToArray(), all.Select(x => x.P).ToArray());
                    }
            }
        }

        // Two edges between the same two corners are never both drawn as the straight line from the one corner to
        // the other. (Where a round all but comes to a point two of its edges may run side by side for a few
        // thousandths of a millimetre, a hundred-millionth apart, each as straight as makes no difference. Drawn
        // as one line the sliver of face between them has nothing left, and that line has four triangles on it
        // where a closed mesh has two.) All but one of such edges get a point half way along.
        var chords = new Dictionary<(Vertex, Vertex), Edge>();
        foreach (var e in edges)
        {
            if (e.IsDegenerate || ReferenceEquals(e.V0, e.V1) || samples[e].T.Length != 2) continue;
            // (Whichever way round the other edge has the two corners.)
            var key = chords.ContainsKey((e.V1, e.V0)) ? (e.V1, e.V0) : (e.V0, e.V1);
            if (!chords.TryGetValue(key, out var first)) { chords[key] = e; continue; }
            // (A straight edge is its chord: of a straight one and a curved one it is the curved one that bends.)
            var bent = e.Curve is Line3 && first.Curve is not Line3 ? first : e;
            if (ReferenceEquals(bent, first)) chords[key] = e;
            double mid = 0.5 * (bent.T0 + bent.T1);
            samples[bent] = new EdgeSamples(new[] { bent.T0, mid, bent.T1 }, new[] { bent.V0.P, bent.Curve!.At(mid), bent.V1.P });
        }

        // An edge is drawn finely enough for the faces on it, too. (The side line of a ruled face between two
        // outlines turned against each other is straight, and two points draw it; yet the face turns about that
        // line from one end of it to the other, by more than a right angle where the outlines differ much. The
        // triangle on such a side has the side's two ends for corners and a point of the face near its middle,
        // and faces the way the face does there, which is not the way the face looks at either end: shaded, a
        // dark streak down the side.) Wherever a face turns by more than about thirty degrees between two points
        // of one of its edges, the edge gets a point between them, in its own row, so that the face on its other
        // side is drawn with the same points; and so on until no face turns that much.
        {
            double turned = Math.Cos(Math.Max(2 * ang, 0.5));
            HashSet<Edge>? again = null;
            for (int pass = 0; pass < 6; pass++)
            {
                var divided = new HashSet<Edge>(ReferenceEqualityComparer.Instance);
                foreach (var face in shape.Faces)
                {
                    if (face.Surface is PlaneSurface) continue;
                    foreach (var l in face.Loops)
                        foreach (var c in l.Coedges)
                        {
                            if (c.Edge.IsDegenerate || (again != null && !again.Contains(c.Edge))) continue;
                            var had = samples[c.Edge];
                            if (had.T.Length > 512) continue;
                            var trace = Trace(c);
                            Vec3d FacingAt(Vec2d uv) => face.Surface.Normal(uv.X, uv.Y);
                            Vec3d Facing(double t) => FacingAt(c.Pcurve.At(t));
                            List<double>? ts = null; List<Vec3d>? ps = null;
                            var before = FacingAt(trace[0]);
                            for (int i = 0; i + 1 < had.T.Length; i++)
                            {
                                var after = FacingAt(trace[i + 1]);
                                // (A pole or a tip has no direction of its own to turn from.)
                                // (Nor is a piece shorter than the mesh is true to the body worth two: a face may turn
                                // right round at a single point of its edge, which no number of points gets past.)
                                if (before.LengthSquared > 0.5 && after.LengthSquared > 0.5 && Vec3d.Dot(before, after) < turned && Vec3d.Distance(had.P[i], had.P[i + 1]) > defl)
                                {
                                    // (And only where the face turns, some of the way by the middle. Across the tip
                                    // of a cone that carries on into its mirror image the face does not turn, it
                                    // jumps: half way along it faces exactly as it does at one end. Points put in
                                    // there would only crowd up to the tip along a line through it, where the
                                    // cone's triangles have no width.)
                                    double mid = 0.5 * (had.T[i] + had.T[i + 1]);
                                    var between = Facing(mid);
                                    if (between.LengthSquared > 0.5 && Vec3d.Dot(before, between) < 1 - 1e-9 && Vec3d.Dot(between, after) < 1 - 1e-9)
                                    {
                                        if (ts == null) { ts = had.T.Take(i + 1).ToList(); ps = had.P.Take(i + 1).ToList(); }
                                        ts.Add(mid); ps!.Add(c.Edge.Curve!.At(mid));
                                    }
                                }
                                if (ts != null) { ts.Add(had.T[i + 1]); ps!.Add(had.P[i + 1]); }
                                before = after;
                            }
                            if (ts == null) continue;
                            samples[c.Edge] = new EdgeSamples(ts.ToArray(), ps!.ToArray());
                            divided.Add(c.Edge);
                        }
                }
                if (divided.Count == 0) break;
                again = divided;
            }
        }

        // Two edges that leave a corner of a face side by side are drawn finely enough there not to cross. (The end
        // of a round against a wall: the round's end curve leaves the corner along the very edge it touches, and
        // the two part company only as fast as a circle leaves its tangent. Drawn with one long chord for the edge
        // and short ones for the curve, the chords cross where the curves never do, and the face between them has
        // an outline no triangles fit.) Wherever a chord of the one crosses a chord of the other near their
        // corner, the longer of the two is halved, in the edge's own row of points, so that the face on its other
        // side is drawn with the same points; and so on until none cross.
        // (A corner is looked at again, in a later pass, only if one of its two edges has been given a point since:
        // with the same two rows of points the answer is the same.)
        var lookedAt = new Dictionary<Coedge, (EdgeSamples Arriving, EdgeSamples Leaving)>(ReferenceEqualityComparer.Instance);
        bool Looked(Coedge arriving, Coedge leaving)
        {
            EdgeSamples one = samples[arriving.Edge], other = samples[leaving.Edge];
            if (lookedAt.TryGetValue(arriving, out var then) && ReferenceEquals(then.Arriving, one) && ReferenceEquals(then.Leaving, other)) return true;
            lookedAt[arriving] = (one, other);
            return false;
        }
        for (int pass = 0; pass < 12; pass++)
        {
            bool halved = false;
            foreach (var face in shape.Faces)
                foreach (var l in face.Loops)
                {
                    int n = l.Coedges.Count;
                    for (int i = 0; n >= 2 && i < n; i++)
                    {
                        Coedge arriving = l.Coedges[i], leaving = l.Coedges[(i + 1) % n];
                        if (arriving.Edge.IsDegenerate || leaving.Edge.IsDegenerate || ReferenceEquals(arriving.Edge, leaving.Edge)) continue;
                        if (Looked(arriving, leaving)) continue;
                        // A coedge's chords in the order the loop runs: each with where its first point sits in the edge's own row.
                        List<(Vec2d A, Vec2d B, int At)> Chords(Coedge c, bool last)
                        {
                            var es = samples[c.Edge];
                            var trace = Trace(c);
                            int m = es.T.Length - 1;
                            var list = new List<(Vec2d, Vec2d, int)>();
                            for (int j = 0; j < Math.Min(m, 48); j++)
                            {
                                // (The last few dozen of the edge that arrives at the corner, the first of the one that
                                // leaves: one long chord of the one may reach past many short ones of the other.)
                                int step = last ? m - 1 - j : j;
                                int from = c.Forward ? step : m - step, to = c.Forward ? step + 1 : m - step - 1;
                                list.Add((trace[from], trace[to], Math.Min(from, to)));
                            }
                            return list;
                        }
                        var before = Chords(arriving, true); var after = Chords(leaving, false);
                        (Edge E, int At)? longer = null;
                        for (int x = 0; x < before.Count && longer == null; x++)
                            for (int y = 0; y < after.Count && longer == null; y++)
                            {
                                // (The two chords that meet at the corner itself cannot cross.)
                                if (x == 0 && y == 0) continue;
                                Vec2d d = before[x].B - before[x].A, e = after[y].B - after[y].A;
                                double det = Vec2d.Cross(d, e);
                                if (Math.Abs(det) <= 1e-14 * d.Length * e.Length) continue;
                                double sAt = Vec2d.Cross(after[y].A - before[x].A, e) / det, tAt = Vec2d.Cross(after[y].A - before[x].A, d) / det;
                                if (!(sAt > 1e-9 && sAt < 1 - 1e-9 && tAt > 1e-9 && tAt < 1 - 1e-9)) continue;
                                var one = samples[arriving.Edge]; var other = samples[leaving.Edge];
                                longer = Vec3d.Distance(one.P[before[x].At], one.P[before[x].At + 1]) >= Vec3d.Distance(other.P[after[y].At], other.P[after[y].At + 1])
                                    ? (arriving.Edge, before[x].At) : (leaving.Edge, after[y].At);
                            }
                        if (longer is not { } cut) continue;
                        var had = samples[cut.E];
                        double mid = 0.5 * (had.T[cut.At] + had.T[cut.At + 1]);
                        var ts = had.T.ToList(); var ps = had.P.ToList();
                        ts.Insert(cut.At + 1, mid); ps.Insert(cut.At + 1, cut.E.Curve!.At(mid));
                        samples[cut.E] = new EdgeSamples(ts.ToArray(), ps.ToArray());
                        halved = true;
                    }
                }
            if (!halved) break;
        }

        // Where that does not end it, the two edges touch at the corner and stay within a hair of each other for a
        // long way: the two outlines in which two bars cut off on one plane end, a ring's and a cylinder's, part
        // by less than a chord is off its curve all the way from one end to the other. Halving can go on for ever
        // there. Chords do not cross, however coarse, where the two edges are drawn with points that lie opposite
        // each other: so each is given the point opposite every point of the other's chord that crosses one of
        // its own.
        lookedAt.Clear();
        for (int pass = 0; pass < 16; pass++)
        {
            bool added = false;
            foreach (var face in shape.Faces)
                foreach (var l in face.Loops)
                {
                    int n = l.Coedges.Count;
                    for (int i = 0; n >= 2 && i < n; i++)
                    {
                        Coedge arriving = l.Coedges[i], leaving = l.Coedges[(i + 1) % n];
                        if (arriving.Edge.IsDegenerate || leaving.Edge.IsDegenerate || ReferenceEquals(arriving.Edge, leaving.Edge)) continue;
                        if (Looked(arriving, leaving)) continue;
                        // Each coedge's chords in (u, v), with where each starts in the edge's own row of points.
                        List<(Vec2d A, Vec2d B, int At)> Chords(Coedge c)
                        {
                            var at = Trace(c);
                            var list = new List<(Vec2d, Vec2d, int)>(at.Length);
                            for (int j = 0; j + 1 < at.Length; j++) list.Add((at[j], at[j + 1], j));
                            return list;
                        }
                        var before = Chords(arriving); var after = Chords(leaving);
                        // The points of each edge that the other is to have a point opposite.
                        var forLeaving = new HashSet<int>(); var forArriving = new HashSet<int>();
                        foreach (var x in before)
                            foreach (var y in after)
                            {
                                if (Math.Min(x.A.X, x.B.X) > Math.Max(y.A.X, y.B.X) || Math.Max(x.A.X, x.B.X) < Math.Min(y.A.X, y.B.X)
                                    || Math.Min(x.A.Y, x.B.Y) > Math.Max(y.A.Y, y.B.Y) || Math.Max(x.A.Y, x.B.Y) < Math.Min(y.A.Y, y.B.Y)) continue;
                                Vec2d d = x.B - x.A, e = y.B - y.A;
                                double det = Vec2d.Cross(d, e);
                                if (Math.Abs(det) <= 1e-14 * d.Length * e.Length) continue;
                                double sAt = Vec2d.Cross(y.A - x.A, e) / det, tAt = Vec2d.Cross(y.A - x.A, d) / det;
                                if (!(sAt > 1e-9 && sAt < 1 - 1e-9 && tAt > 1e-9 && tAt < 1 - 1e-9)) continue;
                                forLeaving.Add(x.At); forLeaving.Add(x.At + 1); forArriving.Add(y.At); forArriving.Add(y.At + 1);
                            }
                        // (The points are taken before either edge is given more: the numbers are of the rows as they were.)
                        var pointsOf = new Dictionary<Edge, Vec3d[]>(ReferenceEqualityComparer.Instance) { [arriving.Edge] = samples[arriving.Edge].P, [leaving.Edge] = samples[leaving.Edge].P };
                        foreach (var (from, to, which) in new[] { (arriving.Edge, leaving.Edge, forLeaving), (leaving.Edge, arriving.Edge, forArriving) })
                        {
                            if (which.Count == 0) continue;
                            var had = samples[to];
                            var ts = had.T.ToList();
                            var places = had.P.ToList();
                            // (Not a point the edge has already, or all but: points a hair apart are one point to
                            // whatever is made of the mesh, and a triangle between them has no inside.)
                            double apart = Math.Max(1e-5, 0.01 * defl);
                            foreach (var p in which.Select(at => pointsOf[from][at]))
                            {
                                double found = to.Curve!.ParamOf(p, 0.5 * (to.T0 + to.T1));
                                double t = Math.Clamp(found, Math.Min(to.T0, to.T1), Math.Max(to.T0, to.T1));
                                var place = to.Curve.At(t);
                                // (A curve that comes round to where it began, the whole section of a bar by a
                                // plane, can be nearest the point at a parameter outside the edge's stretch of it:
                                // the same place a turn on, and what is then taken is the end of the edge. Where
                                // the answer fell outside the stretch, it is looked for again between the edge's
                                // own two points on either side of its point nearest to this one.)
                                if (found != t)
                                {
                                    int near = 0;
                                    for (int j = 1; j < had.P.Length; j++) if (Vec3d.Distance(had.P[j], p) < Vec3d.Distance(had.P[near], p)) near = j;
                                    double within = Foot(to.Curve, p, had.T[Math.Max(near - 1, 0)], had.T[Math.Min(near + 1, had.T.Length - 1)]);
                                    if (Vec3d.Distance(to.Curve.At(within), p) < Vec3d.Distance(place, p)) { t = within; place = to.Curve.At(t); }
                                }
                                if (places.Any(have => Vec3d.Distance(have, place) <= apart)) continue;
                                ts.Add(t); places.Add(place);
                                added = true;
                            }
                            if (ts.Count == had.T.Length) continue;
                            if (had.T[0] <= had.T[^1]) ts.Sort(); else ts.Sort((p, q) => q.CompareTo(p));
                            var ps = ts.Select(to.Curve!.At).ToArray();
                            ps[0] = to.V0.P; ps[^1] = to.V1.P;
                            samples[to] = new EdgeSamples(ts.ToArray(), ps);
                        }
                    }
                }
            if (!added) break;
        }

        // And for as far from the corner as the two edges stay within a hair of each other, they are drawn with the
        // very same points. (Opposite each other, their points there are less apart than points are told apart at
        // all: the strip of the face between them is no wider than that, the triangles it would be cut into have no
        // inside, and what is made of the mesh takes each pair for one point or for two as rounding falls. The
        // faces on the far sides of the two edges then do not meet along it.) From the corner outwards, a point of
        // either edge within that hair of the other edge's next point takes that point's place; one with the other
        // edge passing within the hair of it, but no point of it there, gives the other edge a point in its own
        // place; and at the first that is further off, it ends.
        {
            // (A hundred-thousandth of a millimetre, whatever the mesh's own fineness: nearer than that the points
            // of a mesh are one point to whatever reads it. Wider, a strip is a strip, with triangles of its own.)
            const double weld = 1e-5;
            foreach (var face in shape.Faces)
                foreach (var l in face.Loops)
                {
                    int n = l.Coedges.Count;
                    for (int i = 0; n >= 2 && i < n; i++)
                    {
                        Coedge arriving = l.Coedges[i], leaving = l.Coedges[(i + 1) % n];
                        if (arriving.Edge.IsDegenerate || leaving.Edge.IsDegenerate || ReferenceEquals(arriving.Edge, leaving.Edge)) continue;
                        // Each edge's row of points from the corner outwards (the arriving edge ends at the corner,
                        // the leaving one begins there).
                        static List<(double T, Vec3d P)> Outwards(EdgeSamples es, bool fromLast)
                        {
                            var list = new List<(double, Vec3d)>();
                            for (int j = 0; j < es.T.Length; j++) { int k = fromLast ? es.T.Length - 1 - j : j; list.Add((es.T[k], es.P[k])); }
                            return list;
                        }
                        bool lastA = arriving.Forward, lastB = !leaving.Forward;
                        var rowA = Outwards(samples[arriving.Edge], lastA); var rowB = Outwards(samples[leaving.Edge], lastB);
                        var corner = rowA[0].P;
                        if (Vec3d.Distance(corner, rowB[0].P) > weld) continue;
                        int ia = 1, ib = 1; bool changed = false;
                        while (ia < rowA.Count - 1 && ib < rowB.Count - 1)
                        {
                            Vec3d pa = rowA[ia].P, pb = rowB[ib].P;
                            if (Vec3d.Distance(pa, pb) <= weld)
                            {
                                if (pa != pb) { rowB[ib] = (rowB[ib].T, pa); changed = true; }
                                ia++; ib++;
                                continue;
                            }
                            // The one of the two nearer the corner has no point of the other's opposite it yet.
                            bool first = Vec3d.Distance(pa, corner) <= Vec3d.Distance(pb, corner);
                            var (own, other, edge) = first ? (rowA, rowB, leaving.Edge) : (rowB, rowA, arriving.Edge);
                            int io = first ? ia : ib, it = first ? ib : ia;
                            var p = own[io].P;
                            double lo = other[it - 1].T, hi = other[it].T;
                            double t = Foot(edge.Curve!, p, lo, hi), room = 1e-9 * Math.Abs(hi - lo);
                            if (!(t > Math.Min(lo, hi) + room && t < Math.Max(lo, hi) - room) || Vec3d.Distance(edge.Curve!.At(t), p) > weld) break;
                            other.Insert(it, (t, p));
                            changed = true;
                            ia++; ib++;
                        }
                        if (!changed) continue;
                        foreach (var (edge, row, fromLast) in new[] { (arriving.Edge, rowA, lastA), (leaving.Edge, rowB, lastB) })
                        {
                            if (fromLast) row.Reverse();
                            samples[edge] = new EdgeSamples(row.Select(x => x.T).ToArray(), row.Select(x => x.P).ToArray());
                        }
                    }
                }
        }

        // Nor do a hole's chords cross the outline's, or another hole's. (A hole that comes within a hair of the
        // outline without touching it: the tips of a toothed hole a ten-thousandth of a millimetre inside a circle.
        // The circle's chords cut inside the circle by a hundred times that, and so across the tips.) Wherever a
        // chord of one loop crosses a chord of another, the one that stands for a curve is halved (the longer, if
        // both do), in the edge's own row of points; and so on until none cross. Two straight edges that cross
        // are the face's own fault and are left.
        foreach (var face in shape.Faces)
        {
            if (face.Loops.Count < 2) continue;
            for (int pass = 0; pass < 12; pass++)
            {
                // Each loop's chords in (u, v), with the box of the loop.
                var loops = new List<(List<(Vec2d A, Vec2d B, Edge E, int At)> Chords, Vec2d Min, Vec2d Max)>();
                foreach (var l in face.Loops)
                {
                    var list = new List<(Vec2d, Vec2d, Edge, int)>();
                    Vec2d lo = new(double.MaxValue, double.MaxValue), hi = new(double.MinValue, double.MinValue);
                    foreach (var c in l.Coedges)
                    {
                        if (c.Edge.IsDegenerate) continue;
                        var at = Trace(c);
                        for (int j = 0; j + 1 < at.Length; j++) list.Add((at[j], at[j + 1], c.Edge, j));
                        foreach (var q in at) { lo = new Vec2d(Math.Min(lo.X, q.X), Math.Min(lo.Y, q.Y)); hi = new Vec2d(Math.Max(hi.X, q.X), Math.Max(hi.Y, q.Y)); }
                    }
                    loops.Add((list, lo, hi));
                }
                var halve = new HashSet<(Edge E, int At)>();
                for (int a = 0; a < loops.Count; a++)
                    for (int b = a + 1; b < loops.Count; b++)
                    {
                        var (ca, minA, maxA) = loops[a]; var (cb, minB, maxB) = loops[b];
                        if (minA.X > maxB.X || minB.X > maxA.X || minA.Y > maxB.Y || minB.Y > maxA.Y) continue;
                        foreach (var x in ca)
                        {
                            // (Only chords that reach into the other loop's box at all.)
                            if (Math.Min(x.A.X, x.B.X) > maxB.X || Math.Max(x.A.X, x.B.X) < minB.X || Math.Min(x.A.Y, x.B.Y) > maxB.Y || Math.Max(x.A.Y, x.B.Y) < minB.Y) continue;
                            foreach (var y in cb)
                            {
                                if (Math.Min(x.A.X, x.B.X) > Math.Max(y.A.X, y.B.X) || Math.Max(x.A.X, x.B.X) < Math.Min(y.A.X, y.B.X)
                                    || Math.Min(x.A.Y, x.B.Y) > Math.Max(y.A.Y, y.B.Y) || Math.Max(x.A.Y, x.B.Y) < Math.Min(y.A.Y, y.B.Y)) continue;
                                Vec2d d = x.B - x.A, e = y.B - y.A;
                                double det = Vec2d.Cross(d, e);
                                if (Math.Abs(det) <= 1e-14 * d.Length * e.Length) continue;
                                double sAt = Vec2d.Cross(y.A - x.A, e) / det, tAt = Vec2d.Cross(y.A - x.A, d) / det;
                                if (!(sAt > 1e-9 && sAt < 1 - 1e-9 && tAt > 1e-9 && tAt < 1 - 1e-9)) continue;
                                bool curvedX = x.E.Curve is not Line3, curvedY = y.E.Curve is not Line3;
                                if (!curvedX && !curvedY) continue;
                                var px = samples[x.E].P; var py = samples[y.E].P;
                                bool first = curvedX && (!curvedY || Vec3d.Distance(px[x.At], px[x.At + 1]) >= Vec3d.Distance(py[y.At], py[y.At + 1]));
                                halve.Add(first ? (x.E, x.At) : (y.E, y.At));
                            }
                        }
                    }
                if (halve.Count == 0) break;
                foreach (var group in halve.GroupBy(h => h.E, ReferenceEqualityComparer.Instance))
                {
                    var edge = (Edge)group.Key!;
                    var had = samples[edge];
                    var ts = had.T.ToList(); var ps = had.P.ToList();
                    // (From the far end, so that the places still to come keep their numbers.)
                    foreach (int at in group.Select(h => h.At).Distinct().OrderByDescending(i => i))
                    {
                        double mid = 0.5 * (had.T[at] + had.T[at + 1]);
                        ts.Insert(at + 1, mid); ps.Insert(at + 1, edge.Curve!.At(mid));
                    }
                    samples[edge] = new EdgeSamples(ts.ToArray(), ps.ToArray());
                }
            }
        }

        // Nor do the chords of two sides of one loop cross that are not the same edge. (v155. Round the foot of a
        // block that stands 0.6 mm in from the curved rim of the face it stands on, by 0.3: the line the corner's
        // round leaves on that face is a quarter circle that comes within 0.0011 mm of the rim and does not touch
        // it. What is left of the face between them is a neck a thousandth of a millimetre wide, both of whose
        // sides belong to the face's one outline; drawn with chords that are each further off their curve than
        // that, the two sides cross twice, and the mesh could not be closed over a body with nothing wrong with
        // it.) Wherever a chord of one edge crosses a chord of another edge of the same loop, the one that stands
        // for a curve is halved (the longer, if both do), in the edge's own row of points; and so on until none
        // cross. Chords are gone through in the order they begin in u, so that only those whose spans in u
        // overlap are compared.
        foreach (var face in toDraw ? shape.Faces : Enumerable.Empty<Face>())
        {
            for (int pass = 0; pass < 12; pass++)
            {
                var sides = new List<(Vec2d A, Vec2d B, Edge E, int At, int Loop)>();
                for (int li = 0; li < face.Loops.Count; li++)
                    foreach (var c in face.Loops[li].Coedges)
                    {
                        if (c.Edge.IsDegenerate) continue;
                        var at = Trace(c);
                        for (int j = 0; j + 1 < at.Length; j++) sides.Add((at[j], at[j + 1], c.Edge, j, li));
                    }
                sides.Sort((x, y) => Math.Min(x.A.X, x.B.X).CompareTo(Math.Min(y.A.X, y.B.X)));
                var halve = new HashSet<(Edge E, int At)>();
                for (int i = 0; i < sides.Count; i++)
                {
                    var x = sides[i];
                    double right = Math.Max(x.A.X, x.B.X), low = Math.Min(x.A.Y, x.B.Y), high = Math.Max(x.A.Y, x.B.Y);
                    Vec2d d = x.B - x.A;
                    for (int j = i + 1; j < sides.Count && Math.Min(sides[j].A.X, sides[j].B.X) <= right; j++)
                    {
                        var y = sides[j];
                        if (y.Loop != x.Loop || ReferenceEquals(y.E, x.E)) continue;
                        // (Not two edges that meet at a corner: those are seen to above, where they leave the
                        // corner side by side.)
                        if (ReferenceEquals(x.E.V0, y.E.V0) || ReferenceEquals(x.E.V0, y.E.V1) || ReferenceEquals(x.E.V1, y.E.V0) || ReferenceEquals(x.E.V1, y.E.V1)) continue;
                        if (Math.Min(y.A.Y, y.B.Y) > high || Math.Max(y.A.Y, y.B.Y) < low) continue;
                        Vec2d e = y.B - y.A;
                        double det = Vec2d.Cross(d, e);
                        if (Math.Abs(det) <= 1e-14 * d.Length * e.Length) continue;
                        double sAt = Vec2d.Cross(y.A - x.A, e) / det, tAt = Vec2d.Cross(y.A - x.A, d) / det;
                        if (!(sAt > 1e-9 && sAt < 1 - 1e-9 && tAt > 1e-9 && tAt < 1 - 1e-9)) continue;
                        bool curvedX = x.E.Curve is not Line3, curvedY = y.E.Curve is not Line3;
                        if (!curvedX && !curvedY) continue;
                        var px = samples[x.E].P; var py = samples[y.E].P;
                        bool first = curvedX && (!curvedY || Vec3d.Distance(px[x.At], px[x.At + 1]) >= Vec3d.Distance(py[y.At], py[y.At + 1]));
                        // (No chord is made shorter than a fiftieth of what the mesh may be off: two sides that
                        // still cross then are sides that cross, the face's own fault, and are left.)
                        if ((first ? Vec3d.Distance(px[x.At], px[x.At + 1]) : Vec3d.Distance(py[y.At], py[y.At + 1])) < 0.02 * defl) continue;
                        halve.Add(first ? (x.E, x.At) : (y.E, y.At));
                    }
                }
                if (halve.Count == 0) break;
                foreach (var group in halve.GroupBy(h => h.E, ReferenceEqualityComparer.Instance))
                {
                    var edge = (Edge)group.Key!;
                    var had = samples[edge];
                    var ts = had.T.ToList(); var ps = had.P.ToList();
                    // (From the far end, so that the places still to come keep their numbers.)
                    foreach (int at in group.Select(h => h.At).Distinct().OrderByDescending(i => i))
                    {
                        double mid = 0.5 * (had.T[at] + had.T[at + 1]);
                        ts.Insert(at + 1, mid); ps.Insert(at + 1, edge.Curve!.At(mid));
                    }
                    samples[edge] = new EdgeSamples(ts.ToArray(), ps.ToArray());
                }
            }
        }

        var usedBy = new Dictionary<Edge, List<int>>(ReferenceEqualityComparer.Instance);
        int fi = 0;
        foreach (var face in shape.Faces)
        {
            var mf = new MeshFace();
            face.Surface.Describe(mf, face.Sense);
            mesh.Faces.Add(mf);
            foreach (var l in face.Loops)
                foreach (var c in l.Coedges)
                    (usedBy.TryGetValue(c.Edge, out var u) ? u : usedBy[c.Edge] = new List<int>()).Add(fi);
            FaceMesh(face, fi, samples, Trace, defl, ang, mesh, toDraw);
            fi++;
        }

        Undouble(mesh);

        foreach (var e in edges)
        {
            var faces = usedBy[e];
            if (e.IsDegenerate)
            {
                // A pole or tip: listed so the numbering matches, with nothing to draw (flagged like a seam).
                mesh.Edges.Add(new MeshEdge { FaceA = faces[0], IsSeam = true, Origin = e.V0.P });
                continue;
            }
            var me = new MeshEdge { Points = samples[e].P.ToList() };
            e.Curve!.Describe(me);
            me.FaceA = faces[0]; me.FaceB = faces.Count > 1 ? faces[1] : -1;
            // A seam is an edge whose two uses are in the same face (where a closed surface was cut open).
            me.IsSeam = faces.Count > 1 && faces[0] == faces[1];
            mesh.Edges.Add(me);
        }
        return mesh;
    }

    /// <summary>
    /// Where two faces meet along an edge that comes to a sharp tip (the mitre of two round bars at a sharp
    /// corner: an ellipse many times longer than it is wide), each face's triangulation may cut off the same ear
    /// at the tip: the tip's point and the edge's points either side of it. The two ears are one triangle twice
    /// over, back to back, and the chord across the tip is then an edge of four triangles where an edge of a
    /// closed skin has two. Such a chord is found (used twice each way) and, in one of the two faces, the pair of
    /// triangles either side of it is given its other diagonal, if both new triangles still face the way their
    /// corners' normals do. Nothing else in the mesh is touched.
    /// </summary>
    private static void Undouble(ShapeMesh mesh)
    {
        int triangles = mesh.TriangleCount;
        if (triangles == 0) return;
        // The points by where they are: each face has its own.
        var ids = new Dictionary<(long, long, long), int>();
        var id = new int[mesh.Positions.Count];
        for (int i = 0; i < id.Length; i++)
        {
            var p = mesh.Positions[i];
            var key = ((long)Math.Round(p.X * 1e7), (long)Math.Round(p.Y * 1e7), (long)Math.Round(p.Z * 1e7));
            id[i] = ids.TryGetValue(key, out int have) ? have : ids[key] = ids.Count;
        }
        // (Keyed by the pair itself: two numbers packed into one long hash as one exclusive-or'd with the other,
        // and neighbouring points' numbers then nearly all land in the same few places of the table.)
        static (int, int) Key(int a, int b) => (a, b);
        // Such a chord joins two points of an edge, which two faces have: only lines between points that more
        // than one face has are counted (a few in a hundred of all the lines of a mesh).
        var first = new int[ids.Count]; var shared = new bool[ids.Count];
        Array.Fill(first, -1);
        for (int t = 0; t < triangles; t++)
            for (int k = 0; k < 3; k++)
            {
                int v = id[mesh.Indices[3 * t + k]], f = mesh.TriangleFace[t];
                if (first[v] < 0) first[v] = f; else if (first[v] != f) shared[v] = true;
            }
        var uses = new Dictionary<(int, int), int>();
        for (int t = 0; t < triangles; t++)
            for (int k = 0; k < 3; k++)
            {
                int a = id[mesh.Indices[3 * t + k]], b = id[mesh.Indices[3 * t + (k + 1) % 3]];
                if (a == b || !shared[a] || !shared[b]) continue;
                var key = Key(a, b);
                uses[key] = uses.GetValueOrDefault(key) + 1;
            }
        var doubled = uses.Where(kv => kv.Value == 2 && kv.Key.Item1 < kv.Key.Item2 && uses.GetValueOrDefault(Key(kv.Key.Item2, kv.Key.Item1)) == 2).Select(kv => kv.Key).ToList();
        if (doubled.Count == 0) return;
        foreach (var (a, b) in doubled)
        {
            // The triangles on it, by face: (triangle, which corner the chord leaves from, whether it runs a to b).
            var on = new List<(int T, int K, bool Forward)>();
            for (int t = 0; t < triangles; t++)
                for (int k = 0; k < 3; k++)
                {
                    int p = id[mesh.Indices[3 * t + k]], q = id[mesh.Indices[3 * t + (k + 1) % 3]];
                    if (p == a && q == b) on.Add((t, k, true)); else if (p == b && q == a) on.Add((t, k, false));
                }
            foreach (var pair in on.GroupBy(x => mesh.TriangleFace[x.T]))
            {
                var two = pair.ToList();
                if (two.Count != 2 || two[0].Forward == two[1].Forward) continue;
                var (t1, k1, _) = two[0].Forward ? two[0] : two[1];
                var (t2, k2, _) = two[0].Forward ? two[1] : two[0];
                // t1 runs a, b, c and t2 runs b, a, d: the four-sided patch a, d, b, c, to be cut from c to d instead.
                int ia = mesh.Indices[3 * t1 + k1], ib = mesh.Indices[3 * t1 + (k1 + 1) % 3], ic = mesh.Indices[3 * t1 + (k1 + 2) % 3], idd = mesh.Indices[3 * t2 + (k2 + 2) % 3];
                if (id[ic] == id[idd] || uses.ContainsKey(Key(id[ic], id[idd])) || uses.ContainsKey(Key(id[idd], id[ic]))) continue;
                bool Faces(int x, int y, int z)
                {
                    var across = Vec3d.Cross(mesh.Positions[y] - mesh.Positions[x], mesh.Positions[z] - mesh.Positions[x]);
                    if (across.Length < 1e-14) return false;
                    var n = across.Normalized();
                    foreach (int v in new[] { x, y, z })
                    {
                        var vn = mesh.Normals[v];
                        if (vn.LengthSquared >= 0.5 && Vec3d.Dot(n, vn) <= 0.5) return false;
                    }
                    return true;
                }
                if (!Faces(ia, idd, ic) || !Faces(idd, ib, ic)) continue;
                mesh.Indices[3 * t1] = ia; mesh.Indices[3 * t1 + 1] = idd; mesh.Indices[3 * t1 + 2] = ic;
                mesh.Indices[3 * t2] = idd; mesh.Indices[3 * t2 + 1] = ib; mesh.Indices[3 * t2 + 2] = ic;
                // (The books: the chord has lost one use each way, the new diagonal has one each way.)
                uses[Key(a, b)]--; uses[Key(b, a)]--;
                uses[Key(id[ic], id[idd])] = 1; uses[Key(id[idd], id[ic])] = 1;
                break;
            }
        }
    }

    /// <summary>The parameter of the point of a curve nearest to p, looked for between two parameters and nowhere else (a short stretch, along which the distance falls and rises once).</summary>
    private static double Foot(Curve3 curve, Vec3d p, double a, double b)
    {
        const double golden = 0.381966011250105;
        double lo = Math.Min(a, b), hi = Math.Max(a, b);
        double x1 = lo + golden * (hi - lo), x2 = hi - golden * (hi - lo);
        double f1 = (curve.At(x1) - p).LengthSquared, f2 = (curve.At(x2) - p).LengthSquared;
        for (int it = 0; it < 100 && hi - lo > 1e-14 * (1 + Math.Abs(lo) + Math.Abs(hi)); it++)
        {
            if (f1 < f2) { hi = x2; x2 = x1; f2 = f1; x1 = lo + golden * (hi - lo); f1 = (curve.At(x1) - p).LengthSquared; }
            else { lo = x1; x1 = x2; f1 = f2; x2 = hi - golden * (hi - lo); f2 = (curve.At(x2) - p).LengthSquared; }
        }
        return 0.5 * (lo + hi);
    }

    private sealed class Ring
    {
        public readonly List<Vec2d> Uv = new();
        public readonly List<Vec3d?> P = new();
        /// <summary>Which of the points are the starts of the loop's edges (the face's own corners).</summary>
        public readonly HashSet<int> Corners = new();
        /// <summary>Which of the points stand for a pole or tip (an edge that is one point in space and a whole side of the (u, v) rectangle).</summary>
        public readonly HashSet<int> Poles = new();
    }

    /// <param name="trace">Where a coedge's row of points lies on the face's map (see Run).</param>
    private static void FaceMesh(Face face, int faceIndex, Dictionary<Edge, EdgeSamples> samples, Func<Coedge, Vec2d[]> trace, double defl, double ang, ShapeMesh mesh, bool toDraw)
    {
        var s = face.Surface;
        bool plane = s is PlaneSurface;

        // (u, v) box of the boundary, for the grid.
        double bu0 = double.MaxValue, bu1 = double.MinValue, bv0 = double.MaxValue, bv1 = double.MinValue;
        void Grow(Vec2d p) { bu0 = Math.Min(bu0, p.X); bu1 = Math.Max(bu1, p.X); bv0 = Math.Min(bv0, p.Y); bv1 = Math.Max(bv1, p.Y); }
        foreach (var l in face.Loops)
            foreach (var c in l.Coedges)
            {
                if (c.Edge.IsDegenerate) { Grow(c.UvStart); Grow(c.UvEnd); }
                else foreach (var p in trace(c)) Grow(p);
            }
        var gridU = new List<double>(); var gridV = new List<double>();
        if (!plane) s.Grid(bu0, bu1, bv0, bv1, defl, ang, gridU, gridV);

        // The boundary polygons. A degenerate edge (pole, tip) is stepped at the grid's u lines, so the fan of
        // triangles around the point lines up with the grid; all its points are the one vertex.
        var rings = new List<Ring>();
        foreach (var l in face.Loops)
        {
            var ring = new Ring();
            foreach (var c in l.Coedges)
            {
                if (c.Edge.IsDegenerate)
                {
                    Vec2d a = c.UvStart, b = c.UvEnd;
                    var stops = new List<double> { 0 };
                    foreach (var u in gridU)
                    {
                        double f = (u - a.X) / (b.X - a.X);
                        if (f > 1e-9 && f < 1 - 1e-9) stops.Add(f);
                    }
                    stops.Sort();
                    foreach (var f in stops) { ring.Poles.Add(ring.Uv.Count); ring.Uv.Add(Vec2d.Lerp(a, b, f)); ring.P.Add(c.Edge.V0.P); }
                    continue;
                }
                var es = samples[c.Edge];
                var at = trace(c);
                int n = es.T.Length - 1;
                ring.Corners.Add(ring.Uv.Count);
                for (int i = 0; i < n; i++)
                {
                    int k = c.Forward ? i : n - i;
                    ring.Uv.Add(at[k]); ring.P.Add(es.P[k]);
                }
            }
            // Where the outline runs out along a row of points and straight back along the very same points (two
            // edges that leave a corner within a hair of each other, drawn with the same points for as far as that
            // lasts: see Run), there is no face between the way out and the way back, and the outline is taken up
            // where the two part. Left in, that stretch is cut into triangles all the same, of points that lie in a
            // row in space, and the faces beyond the two edges, which meet each other there, each meet a triangle
            // too many. (The same point there and back, and the same place on the surface: not the seam of a round
            // face, which is run both ways a whole turn apart; and not at a pole or tip, which is one point in
            // space all the way along its side of the face.)
            double hair = 4e-5;
            for (bool again = true; again && ring.Uv.Count >= 3;)
            {
                again = false;
                int count = ring.Uv.Count;
                for (int k = 0; k < count; k++)
                {
                    int prev = (k - 1 + count) % count, next = (k + 1) % count;
                    if (ring.P[prev] is not { } back || ring.P[next] is not { } on || back != on) continue;
                    if (ring.Poles.Contains(prev) || ring.Poles.Contains(k) || ring.Poles.Contains(next)) continue;
                    s.Eval(ring.Uv[prev].X, ring.Uv[prev].Y, out _, out var du, out var dv);
                    var gone = ring.Uv[next] - ring.Uv[prev];
                    if ((du * gone.X + dv * gone.Y).Length > hair) continue;
                    // The point turned at and the point come back to go; what was a corner of the face stays one.
                    var corners = new HashSet<int>(); var poles = new HashSet<int>();
                    foreach (int c in ring.Corners)
                    {
                        int at = c == k || c == next ? prev : c;
                        corners.Add(at - (k < at ? 1 : 0) - (next < at ? 1 : 0));
                    }
                    foreach (int c in ring.Poles) poles.Add(c - (k < c ? 1 : 0) - (next < c ? 1 : 0));
                    foreach (int gone2 in new[] { Math.Max(k, next), Math.Min(k, next) }) { ring.Uv.RemoveAt(gone2); ring.P.RemoveAt(gone2); }
                    ring.Corners.Clear(); ring.Poles.Clear();
                    foreach (int c in corners) ring.Corners.Add(c);
                    foreach (int c in poles) ring.Poles.Add(c);
                    again = true;
                    break;
                }
            }
            if (ring.Uv.Count >= 3) rings.Add(ring);
        }
        if (rings.Count == 0) return;
        // A point of one loop that is a corner of another (put into its edge for that: see Run) is at that corner's
        // own (u, v) too, to the last digit: the two outlines then meet there and do not cross by a rounding.
        if (rings.Count > 1)
        {
            var cornerAt = new Dictionary<Vec3d, List<(Ring R, Vec2d Uv)>>();
            for (int r = 0; r < rings.Count; r++)
                foreach (int k in rings[r].Corners)
                {
                    if (rings[r].P[k] is not { } at) continue;
                    (cornerAt.TryGetValue(at, out var list) ? list : cornerAt[at] = new List<(Ring, Vec2d)>()).Add((rings[r], rings[r].Uv[k]));
                }
            double close = 1e-6 * Math.Max(bu1 - bu0, bv1 - bv0);
            foreach (var ring in rings)
                for (int k = 0; k < ring.Uv.Count; k++)
                {
                    if (ring.Corners.Contains(k) || ring.P[k] is not { } at || !cornerAt.TryGetValue(at, out var list)) continue;
                    foreach (var (other, uv) in list)
                        if (!ReferenceEquals(other, ring) && Vec2d.Distance(uv, ring.Uv[k]) <= close) { ring.Uv[k] = uv; break; }
                }
        }

        // Scale u and v to roughly millimetres, so "well-shaped" in the plane means well-shaped in space.
        double su = 0, sv = 0;
        foreach (var r in rings)
            foreach (var p in r.Uv) { s.Eval(p.X, p.Y, out _, out var du, out var dv); su = Math.Max(su, du.Length); sv = Math.Max(sv, dv.Length); }
        if (!(su > 0)) su = 1;
        if (!(sv > 0)) sv = 1;
        // On a free-form face "well-shaped" is measured in steps of its grid rather than in millimetres: the lines
        // of the grid are as close as the face's curve that way asks for, which may be a third of a millimetre round
        // a bar and seven along it. In millimetres a point of the boundary that falls between two of the lines
        // seven apart (a point of the bar's seam, which is drawn with many) has nothing nearer than three and a
        // half, and is joined to whatever lies within that: points a sixth of the way round the bar, by
        // triangles that cut straight through it. With a step of the grid counted the same length both ways the
        // nearest points to it are those of the next line round the bar, as they should be.
        if (s is FreeSurface && (gridU.Count > 0 || gridV.Count > 0))
        {
            double stepU = (bu1 - bu0) * su / (gridU.Count + 1), stepV = (bv1 - bv0) * sv / (gridV.Count + 1);
            if (stepU > 0 && stepV > 0) { double even = Math.Sqrt(stepU * stepV); su *= even / stepU; sv *= even / stepV; }
        }

        // On a face that is straight one way (the side of a cylinder, a cone, a bar: its surface asks for lines of
        // the grid one way only) a triangle lies on the surface as long as its corners are close together across
        // the straight lines, however far apart along them: so "well-shaped" there means narrow across, and the
        // length along is counted for no more than one step across. The triangles then run from one end of the
        // face to the other between neighbouring straight lines, whatever the ends are (a circle, the oval of a
        // mitre, a hole in between). Counted in millimetres both ways, a point of a slanted end had nothing near
        // it but that end, and to keep its triangles from reaching round the bar the whole face was given rows of
        // points as close together as the points round it: a round bar 100 long with a mitre at one end was
        // twelve thousand triangles, where the same bar cut square is forty-eight.
        // (Not past what the boundary's finest detail stands: two points of it a thousandth of a millimetre apart
        // along the straight lines, where a seam has been divided twice at nearly one place, have to stay two
        // points to the triangulation, a hundred-thousandth of the face's width apart at the least. Where they
        // would not, the length is counted for as much as keeps them so, and the rows of points between that the
        // remaining length asks for go in as before.)
        bool squeezed = false;
        if (!plane && s is not FreeSurface)
        {
            var across = gridU.Where(x => x > bu0 && x < bu1).Distinct().OrderBy(x => x).ToList();
            var along = gridV.Where(x => x > bv0 && x < bv1).Distinct().OrderBy(x => x).ToList();
            bool alongV = across.Count > 0 && along.Count == 0, alongU = along.Count > 0 && across.Count == 0;
            if (alongV || alongU)
            {
                double step = alongV ? MinGap(across, bu0, bu1) * su : MinGap(along, bv0, bv1) * sv;
                double length = alongV ? (bv1 - bv0) * sv : (bu1 - bu0) * su, width = alongV ? (bu1 - bu0) * su : (bv1 - bv0) * sv;
                double finest = double.MaxValue;
                foreach (var r in rings)
                    for (int k = 0; k < r.Uv.Count; k++)
                    {
                        var d = r.Uv[(k + 1) % r.Uv.Count] - r.Uv[k];
                        double a = Math.Abs(alongV ? d.Y * sv : d.X * su), b = Math.Abs(alongV ? d.X * su : d.Y * sv);
                        if (a > b && a > 0) finest = Math.Min(finest, a);
                    }
                if (step > 0 && length > step)
                {
                    double by = Math.Max(step / length, Math.Min(1, 1e-5 * Math.Max(width, step) / finest));
                    if (by < 1) { if (alongV) sv *= by; else su *= by; squeezed = true; }
                }
            }
        }

        // Straight stretches of the boundary (the sides of the (u, v) rectangle of a cylinder or sphere) carry many
        // points in a row. Three points in a row make a corner of no area, which ear clipping cannot cut off and would
        // drop, leaving a crack in space (the same points are on a curve there). So for triangulating only, each
        // straight run is bowed outwards by a hair, as a parabola over the whole run: every corner along it then
        // turns the same way and is a proper ear. "Outwards" is to the right of the direction of travel for the outer
        // loop and for holes alike (the face is always on the left).
        double bow = 1e-6 * Math.Max((bu1 - bu0) * su, (bv1 - bv0) * sv);
        List<Vec2d> Scaled(Ring r, int id)
        {
            int n = r.Uv.Count;
            var pts = new List<Vec2d>(n);
            for (int k = 0; k < n; k++) pts.Add(new Vec2d(r.Uv[k].X * su, r.Uv[k].Y * sv));
            // A corner is a point where the boundary turns; runs lie between corners.
            bool Corner(int k)
            {
                Vec2d d1 = pts[k] - pts[(k - 1 + n) % n], d2 = pts[(k + 1) % n] - pts[k];
                double l = d1.Length * d2.Length;
                return !(l > 0) || Math.Abs(Vec2d.Cross(d1, d2)) > 1e-9 * l || Vec2d.Dot(d1, d2) < 0;
            }
            int first = -1;
            for (int k = 0; k < n && first < 0; k++) if (Corner(k)) first = k;
            if (first < 0) return pts;
            var result = new List<Vec2d>(pts);
            for (int start = first, walked = 0; walked < n;)
            {
                int len = 1;
                while (len < n && !Corner((start + len) % n)) len++;
                // Points start+1 … start+len−1 are inside the run from corner to corner.
                if (len > 1)
                {
                    Vec2d a = pts[start], b = pts[(start + len) % n];
                    var dir = (b - a).Normalized();
                    var right = new Vec2d(dir.Y, -dir.X);
                    double total = Vec2d.Distance(a, b);
                    for (int j = 1; j < len; j++)
                    {
                        int k = (start + j) % n;
                        double f = total > 0 ? Vec2d.Distance(a, pts[k]) / total : (double)j / len;
                        result[k] = pts[k] + right * (bow * 4 * f * (1 - f));
                    }
                }
                start = (start + len) % n; walked += len;
            }
            return result;
        }
        var outer = rings[0];
        var outerSc = Scaled(outer, 0);
        // Holes in the order the polygon triangulator merges them (by largest x), so vertex numbers line up.
        var holes = new List<(Ring R, List<Vec2d> Sc)>();
        for (int i = 1; i < rings.Count; i++) holes.Add((rings[i], Scaled(rings[i], i)));
        holes = holes.OrderByDescending(h => h.Sc.Max(p => p.X)).ToList();
        var uvAll = new List<Vec2d>(outer.Uv); var p3 = new List<Vec3d?>(outer.P);
        var holesSc = new List<List<Vec2d>>();
        foreach (var (hr, hsc) in holes)
        {
            // The triangulator stores holes clockwise; ours already are (a counter-clockwise one would be reversed
            // there and the numbering would no longer match, so reverse it here first).
            if (Polygon2d.SignedArea(hsc) > 0) { hsc.Reverse(); hr.Uv.Reverse(); hr.P.Reverse(); }
            uvAll.AddRange(hr.Uv); p3.AddRange(hr.P); holesSc.Add(hsc);
        }
        if (Polygon2d.SignedArea(outerSc) < 0) { outerSc.Reverse(); uvAll.Reverse(0, outer.Uv.Count); p3.Reverse(0, outer.P.Count); }
        var (tv, ti) = Polygon2d.TriangulateWithHoles(outerSc, holesSc);
        if (ti.Count == 0 || tv.Count != uvAll.Count) return;

        var cdt = new Cdt(tv, ti);
        // A point for the inside of the face goes into the triangulation, and into the mesh where the triangulation
        // has it. (v155.) The triangulation moves a point that it is given on a line between two of its points a
        // hair off that line before taking it, or onto the line at its foot: the mesh used to keep the place asked
        // for all the same. On a row of points that lie almost in a line, each a hair to one side of the line
        // through its neighbours, the hair it was moved by is as much as that; a thin triangle between three of
        // them that the triangulation has the right way up was then upside down as the mesh drew it, lying on its
        // neighbour, and the edge under it had four triangles on it instead of two: a mesh that does not close,
        // on a body with nothing wrong with it (the round of a frustum's rim by 0.3 where an oval post stands
        // through it). A point that was not moved is kept to the last digit as it was asked for.
        bool Put(Vec2d uv, double margin)
        {
            var asked = new Vec2d(uv.X * su, uv.Y * sv);
            int at = cdt.Insert(asked, margin);
            if (at < 0) return false;
            var has = cdt.Pts[at];
            // (Only in a mesh to be shown: see Run.)
            uvAll.Add(!toDraw || (has.X == asked.X && has.Y == asked.Y) ? uv : new Vec2d(has.X / su, has.Y / sv));
            return true;
        }
        cdt.LegalizeAll();
        if (!plane)
        {
            var gu = gridU.Where(x => x > bu0 && x < bu1).Distinct().OrderBy(x => x).ToList();
            var gv = gridV.Where(x => x > bv0 && x < bv1).Distinct().OrderBy(x => x).ToList();
            // Points go in only where the surface curves both ways (a sphere, a torus). A surface that is straight one
            // way (a cylinder, a cone) is already followed by the triangles between its sampled boundary curves.
            // Unless its boundary is slanted (the side of a cylinder cut at an angle): then triangles between far-apart
            // boundary points would cut through the surface, so the straight direction gets lines too, spaced like
            // the curved one, and the points between them keep every triangle short.
            // (Slanted: the face is anything but one plain rectangle in (u, v): it has a slanted or curved side, a
            // notch or a hole. Its outline then covers less than its box.)
            double covered = 0;
            for (int i = 0; i < rings[0].Uv.Count; i++) covered += Vec2d.Cross(rings[0].Uv[i], rings[0].Uv[(i + 1) % rings[0].Uv.Count]) / 2;
            bool slanted = rings.Count > 1 || Math.Abs(covered) < 0.999 * (bu1 - bu0) * (bv1 - bv0);
            // A corner part way along a straight side (a seam divided where another body touches it) counts too:
            // the triangles from it would reach across to far-apart points of the curved sides.
            if (gu.Count > 0 && gv.Count == 0) slanted |= rings[0].Uv.Any(p => p.Y > bv0 + 1e-9 * (bv1 - bv0) && p.Y < bv1 - 1e-9 * (bv1 - bv0));
            else if (gv.Count > 0 && gu.Count == 0) slanted |= rings[0].Uv.Any(p => p.X > bu0 + 1e-9 * (bu1 - bu0) && p.X < bu1 - 1e-9 * (bu1 - bu0));
            // (No lines the straight way where the length that way is counted as one step across: see "squeezed".)
            if (slanted && gu.Count > 0 && gv.Count == 0)
            {
                int rows = Math.Clamp((int)Math.Ceiling((bv1 - bv0) * sv / (MinGap(gu, bu0, bu1) * su) - 1e-9), squeezed ? 1 : 2, 256);
                for (int i = 1; i < rows; i++) gv.Add(bv0 + (bv1 - bv0) * i / rows);
            }
            else if (slanted && gv.Count > 0 && gu.Count == 0)
            {
                int columns = Math.Clamp((int)Math.Ceiling((bu1 - bu0) * su / (MinGap(gv, bv0, bv1) * sv) - 1e-9), squeezed ? 1 : 2, 256);
                for (int i = 1; i < columns; i++) gu.Add(bu0 + (bu1 - bu0) * i / columns);
            }
            while ((long)gu.Count * gv.Count > 200000) { if (gu.Count >= gv.Count) gu = gu.Where((_, i) => i % 2 == 0).ToList(); else gv = gv.Where((_, i) => i % 2 == 0).ToList(); }
            if (gu.Count > 0 && gv.Count > 0)
            {
                double margin = 0.3 * Math.Min(MinGap(gu, bu0, bu1) * su, MinGap(gv, bv0, bv1) * sv);
                // The boundary in space is the chords between its sample points, which run up to one deflection
                // inside the true curved boundary. A point closer to a chord than that could lie on its wrong side
                // and give a triangle folded over, so points stay two deflections clear of every chord.
                var chords = new List<(Vec3d A, Vec3d B)>();
                if (slanted)
                    foreach (var r in rings)
                        for (int i = 0; i < r.P.Count; i++)
                        {
                            Vec3d a = r.P[i] ?? s.At(r.Uv[i].X, r.Uv[i].Y), b = r.P[(i + 1) % r.P.Count] ?? s.At(r.Uv[(i + 1) % r.P.Count].X, r.Uv[(i + 1) % r.P.Count].Y);
                            if (Vec3d.Distance(a, b) > 1e-12) chords.Add((a, b));
                        }
                bool Clear(Vec3d q)
                {
                    foreach (var (a, b) in chords)
                    {
                        var ab = b - a;
                        double t = Math.Clamp(Vec3d.Dot(q - a, ab) / ab.LengthSquared, 0, 1);
                        if (Vec3d.Distance(q, a + ab * t) < 2 * defl) return false;
                    }
                    return true;
                }
                foreach (var u in gu)
                    foreach (var v in gv)
                    {
                        var p = new Vec2d(u, v);
                        if (!Inside(p, rings)) continue;

                        if (chords.Count > 0 && !Clear(s.At(u, v))) continue;
                        if (Put(p, margin)) p3.Add(null);
                    }
            }
            // On a face with a fitted spline for an edge (the oval a slanted plane cuts into a ring): past the last
            // grid line, in the narrow tip of such a face, triangles are left with all their corners on the boundary,
            // and their sides run from boundary point to boundary point straight across. The flat face on the other
            // side of that edge joins the same points, so there the two meshes would lie on each other, a skin of no
            // thickness. Each such side over which the surface bulges at all is divided at its middle, which lifts
            // this mesh off the other; the new point keeps twice as far from every boundary chord as the surface
            // rises over that chord, so no triangle can fold over the boundary.
            // (A fitted spline: of the third degree, or of the fifth, which is what cut curves that are followed
            // have been since they are followed more closely.)
            if (slanted && face.Loops.Any(l => l.Coedges.Any(c => c.Edge.Curve is BSpline3 { Degree: 3 or 5, Weights: null })))
            {
                int rim = rings.Sum(r => r.Uv.Count);
                var rise = new List<(Vec3d A, Vec3d B, double Rise)>();
                foreach (var r in rings)
                    for (int i = 0; i < r.P.Count; i++)
                    {
                        int j = (i + 1) % r.P.Count;
                        Vec3d a = r.P[i] ?? s.At(r.Uv[i].X, r.Uv[i].Y), b = r.P[j] ?? s.At(r.Uv[j].X, r.Uv[j].Y);
                        if (!(Vec3d.Distance(a, b) > 1e-12)) continue;
                        var between = (r.Uv[i] + r.Uv[j]) * 0.5;
                        rise.Add((a, b, Vec3d.Distance(s.At(between.X, between.Y), (a + b) * 0.5)));
                    }
                double atAll = 1e-5 * (1 + Math.Max((bu1 - bu0) * su, (bv1 - bv0) * sv));
                for (int pass = 0; pass < 4; pass++)
                {
                    var middles = new List<(Vec2d Uv, double Length)>();
                    var seen = new HashSet<(int, int)>();
                    for (int t = 0; t < cdt.Tri.Count / 3; t++)
                        for (int k = 0; k < 3; k++)
                        {
                            int x = cdt.Tri[3 * t + k], y = cdt.Tri[3 * t + (k + 1) % 3];
                            if (x >= rim || y >= rim || !seen.Add((Math.Min(x, y), Math.Max(x, y)))) continue;
                            var uv = (uvAll[x] + uvAll[y]) * 0.5;
                            if (!Inside(uv, rings)) continue;
                            Vec3d px = p3[x] ?? s.At(uvAll[x].X, uvAll[x].Y), py = p3[y] ?? s.At(uvAll[y].X, uvAll[y].Y), q = s.At(uv.X, uv.Y);
                            if (Vec3d.Distance(q, (px + py) * 0.5) <= atAll) continue;
                            bool safe = true;
                            foreach (var (a, b, up) in rise)
                            {
                                var ab = b - a;
                                double w = Math.Clamp(Vec3d.Dot(q - a, ab) / ab.LengthSquared, 0, 1);
                                if (Vec3d.Distance(q, a + ab * w) < 2 * up + atAll) { safe = false; break; }
                            }
                            if (safe) middles.Add((uv, Vec2d.Distance(new Vec2d(uvAll[x].X * su, uvAll[x].Y * sv), new Vec2d(uvAll[y].X * su, uvAll[y].Y * sv))));
                        }
                    int added = 0;
                    foreach (var (uv, length) in middles)
                        if (Put(uv, 1e-3 * length)) { p3.Add(null); added++; }
                    if (added == 0) break;
                }
            }
        }
        if (uvAll.Count != cdt.Pts.Count) return;

        // Points and outward normals of all corners.
        var planeNormal = plane ? s.Normal(0, 0) : default;
        var pos = Array.Empty<Vec3d>(); var nor = Array.Empty<Vec3d>();
        void Corners()
        {
            int had = pos.Length;
            Array.Resize(ref pos, uvAll.Count); Array.Resize(ref nor, uvAll.Count);
            for (int i = had; i < uvAll.Count; i++)
            {
                var uv = uvAll[i];
                var n = plane ? planeNormal : s.Normal(uv.X, uv.Y, 0.5 * (bv0 + bv1));
                pos[i] = p3[i] ?? s.At(uv.X, uv.Y); nor[i] = face.Sense ? n : -n;
            }
        }
        Corners();
        var tris = new List<int>(cdt.Tri);
        if (!plane)
        {
            // Triangles too large for where they are have a side divided at its middle, and the face is triangulated
            // again with the new points; and so on. Two kinds. One whose side cuts through a free-form face, further
            // from it at the side's middle than twice what the mesh is allowed to be off. (A bar swept with a twist:
            // its seam winds round it and is drawn with fifty points, while the face between has a row of points
            // every few millimetres along the bar, which is all its gentle slope that way asks for. A point of the
            // seam between two rows is then joined to the nearest points that are not on the seam, which lie as far
            // round the bar as the rows are apart, and the triangles to them cut straight through it.) And one
            // that faces away from the surface at one of its corners after the diagonals that could be turned to
            // mend it have been; not asked of a triangle thinner than the mesh is true to the body, which has no
            // direction of its own. A side on the face's outline is left alone: it is the edge's own row of points,
            // which the face on the other side shares.
            int rim = rings.Sum(r => r.Uv.Count);
            bool free = s is FreeSurface;
            for (int pass = 0; ; pass++)
            {
                Unflatten(tris, uvAll, pos, nor, face.Sense);
                if (pass == 5 || uvAll.Count > 200000) break;
                var owner = new HashSet<(int, int)>();
                for (int t = 0; t < tris.Count / 3; t++)
                    for (int k = 0; k < 3; k++) owner.Add((tris[3 * t + k], tris[3 * t + (k + 1) % 3]));
                var middles = new List<(Vec2d Uv, double Length)>();
                var seen = new HashSet<(int, int)>();
                var rises = new Dictionary<(int, int), double>();
                for (int t = 0; t < tris.Count / 3; t++)
                {
                    Vec3d pa = pos[tris[3 * t]], pb = pos[tris[3 * t + 1]], pc = pos[tris[3 * t + 2]];
                    var across = Vec3d.Cross(pb - pa, pc - pa);
                    double longest = Math.Max(Vec3d.Distance(pa, pb), Math.Max(Vec3d.Distance(pb, pc), Vec3d.Distance(pc, pa)));
                    if (!(longest > 1e-12)) continue;
                    bool away = false;
                    if (across.Length / longest >= defl)
                    {
                        var own = across.Normalized() * (face.Sense ? 1 : -1);
                        for (int k = 0; k < 3 && !away; k++)
                        {
                            var at = nor[tris[3 * t + k]];
                            away = at.LengthSquared > 0.5 && Vec3d.Dot(own, at) < 0.55;
                        }
                    }
                    // The side to divide: the one that cuts deepest through the face, or the longest of one that faces away.
                    int side = -1; double most = 0;
                    for (int k = 0; k < 3; k++)
                    {
                        int x = tris[3 * t + k], y = tris[3 * t + (k + 1) % 3];
                        if (x < rim && y < rim && !owner.Contains((y, x))) continue;
                        double length = Vec3d.Distance(pos[x], pos[y]);
                        if (!(length > 1e-12)) continue;
                        double rise = 0;
                        if (free)
                        {
                            var key = (Math.Min(x, y), Math.Max(x, y));
                            if (!rises.TryGetValue(key, out rise))
                            {
                                var between = (uvAll[x] + uvAll[y]) * 0.5;
                                rises[key] = rise = Vec3d.Distance(s.At(between.X, between.Y), (pos[x] + pos[y]) * 0.5);
                            }
                        }
                        // (Cutting through counts before length: a side that does is measured in deflections, any other by its length against the longest.)
                        double weight = rise > 2 * defl ? 1 + rise / defl : away ? length / longest : 0;
                        if (weight > most) { most = weight; side = k; }
                    }
                    if (side < 0) continue;
                    int from = tris[3 * t + side], to = tris[3 * t + (side + 1) % 3];
                    if (!seen.Add((Math.Min(from, to), Math.Max(from, to)))) continue;
                    middles.Add(((uvAll[from] + uvAll[to]) * 0.5, Vec2d.Distance(new Vec2d(uvAll[from].X * su, uvAll[from].Y * sv), new Vec2d(uvAll[to].X * su, uvAll[to].Y * sv))));
                }
                int added = 0;
                foreach (var (uv, length) in middles)
                    if (Put(uv, 1e-3 * length)) { p3.Add(null); added++; }
                if (added == 0) break;
                Corners();
                tris = new List<int>(cdt.Tri);
            }
        }

        int first = mesh.Positions.Count;
        for (int i = 0; i < pos.Length; i++) mesh.AddVertex(pos[i], nor[i]);
        for (int t = 0; t < tris.Count / 3; t++)
        {
            int a = tris[3 * t], b = tris[3 * t + 1], c = tris[3 * t + 2];
            Vec3d pa = pos[a], pb = pos[b], pc = pos[c];
            double cr = Vec3d.Cross(pb - pa, pc - pa).Length;
            double s2 = (pb - pa).LengthSquared + (pc - pb).LengthSquared + (pa - pc).LengthSquared;
            if (cr <= 1e-10 * s2) continue; // collapsed at a pole or tip
            // Triangles are counter-clockwise in (u, v), so they face along the natural normal; turn them round on a
            // face whose outside is the other side.
            if (face.Sense) mesh.AddTriangle(first + a, first + b, first + c, faceIndex);
            else mesh.AddTriangle(first + a, first + c, first + b, faceIndex);
        }
    }

    /// <summary>
    /// Triangles that are well shaped in the (u, v) plane can be flat in space: near a cone's tip or a sphere's pole,
    /// three corners that lie on one ruling or meridian. Such a triangle has no area to speak of and would leave the
    /// mesh with edges that do not match up. Each is removed by swapping the long edge it shares with its neighbour
    /// for the other diagonal of the two triangles' quadrilateral, when that gives two better triangles.
    /// </summary>
    private static void Unflatten(List<int> tris, List<Vec2d> uv, Vec3d[] pos, Vec3d[] nor, bool sense)
    {
        // How well a triangle faces the way the surface does at its corners: 1 is perfect, 0 edge-on. Triangles with
        // two corners at the same point (collapsed at a pole) are left alone; they are dropped later.
        double Quality(int a, int b, int c)
        {
            if (Vec3d.Distance(pos[a], pos[b]) < 1e-12 || Vec3d.Distance(pos[b], pos[c]) < 1e-12 || Vec3d.Distance(pos[a], pos[c]) < 1e-12) return 1;
            var n = Vec3d.Cross(pos[b] - pos[a], pos[c] - pos[a]);
            double len = n.Length, s2 = (pos[b] - pos[a]).LengthSquared + (pos[c] - pos[b]).LengthSquared + (pos[a] - pos[c]).LengthSquared;
            if (len <= 1e-10 * s2) return 0;
            var want = nor[a] + nor[b] + nor[c];
            if (want.LengthSquared < 1e-12) return 1;
            return Vec3d.Dot(n / len, want.Normalized()) * (sense ? 1 : -1);
        }
        double Turn(int a, int b, int c) => Vec2d.Cross(uv[b] - uv[a], uv[c] - uv[a]);

        for (int pass = 0; pass < 64; pass++)
        {
            // Which triangle has each directed edge.
            var owner = new Dictionary<(int, int), int>();
            for (int t = 0; t < tris.Count / 3; t++)
                for (int k = 0; k < 3; k++) owner[(tris[3 * t + k], tris[3 * t + (k + 1) % 3])] = t;
            bool changed = false;
            var touched = new HashSet<int>();
            for (int t = 0; t < tris.Count / 3; t++)
            {
                if (touched.Contains(t)) continue;
                double q = Quality(tris[3 * t], tris[3 * t + 1], tris[3 * t + 2]);
                if (q >= 0.5) continue;
                // The longest side in space, as a → b with c opposite.
                int best = 0; double longest = -1;
                for (int k = 0; k < 3; k++)
                {
                    double l = Vec3d.Distance(pos[tris[3 * t + k]], pos[tris[3 * t + (k + 1) % 3]]);
                    if (l > longest) { longest = l; best = k; }
                }
                int a = tris[3 * t + best], b = tris[3 * t + (best + 1) % 3], c = tris[3 * t + (best + 2) % 3];
                if (!owner.TryGetValue((b, a), out int other) || touched.Contains(other)) continue;
                int d = -1;
                for (int k = 0; k < 3; k++) { int v = tris[3 * other + k]; if (v != a && v != b) d = v; }
                if (d < 0) continue;
                // The other diagonal c–d has to lie inside the quadrilateral a, d, b, c in the (u, v) plane.
                if (!(Turn(a, d, c) > 0) || !(Turn(d, b, c) > 0)) continue;
                double before = Math.Min(q, Quality(tris[3 * other], tris[3 * other + 1], tris[3 * other + 2]));
                double after = Math.Min(Quality(a, d, c), Quality(d, b, c));
                if (!(after > before + 1e-9)) continue;
                tris[3 * t] = a; tris[3 * t + 1] = d; tris[3 * t + 2] = c;
                tris[3 * other] = d; tris[3 * other + 1] = b; tris[3 * other + 2] = c;
                touched.Add(t); touched.Add(other);
                changed = true;
            }
            if (!changed) break;
        }
    }

    /// <summary>Smallest spacing between consecutive grid lines (and the range ends), at least half the average.</summary>
    private static double MinGap(List<double> g, double lo, double hi)
    {
        double min = double.MaxValue, prev = lo;
        foreach (var x in g) { min = Math.Min(min, x - prev); prev = x; }
        min = Math.Min(min, hi - prev);
        return Math.Max(min, 0.5 * (hi - lo) / (g.Count + 1));
    }

    /// <summary>Even-odd test of a (u, v) point against the boundary polygons.</summary>
    private static bool Inside(Vec2d p, List<Ring> rings)
    {
        bool inside = false;
        foreach (var r in rings)
        {
            var uv = r.Uv;
            for (int i = 0, j = uv.Count - 1; i < uv.Count; j = i++)
                if (uv[i].Y > p.Y != uv[j].Y > p.Y && p.X < (uv[j].X - uv[i].X) * (p.Y - uv[i].Y) / (uv[j].Y - uv[i].Y) + uv[i].X) inside = !inside;
        }
        return inside;
    }
}
