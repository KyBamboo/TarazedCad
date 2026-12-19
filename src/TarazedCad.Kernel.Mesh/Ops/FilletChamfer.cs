using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace TarazedCad.Kernel.Mesh;

/// <summary>
/// Fillets and chamfers on any edge between two faces: straight, circular, spline and polyline edges, and chains of
/// edges that continue each other tangentially (selected together they are rounded as one path).
/// </summary>
/// <remarks>
/// The rounding is built as a tool solid swept along the edge and subtracted from (convex edges) or united with
/// (concave edges) the body. At every vertex of the edge the tool's cross-section lies in the plane normal to the edge
/// and is built from the two faces' normals there (analytic normals for planes, cylinders, cones, spheres and tori):
/// the rolling ball touches both faces' tangent lines in that plane. That is exact when each face is straight in the
/// cross-section plane: two planes, and a plane meeting an extruded wall or a cylinder or cone around the edge's axis
/// (rounding the top or bottom of an extrusion, holes, bosses, pockets). Between two faces curved across the edge
/// (sphere, torus, two cylinders meeting at an angle) the result is an approximation within about r² / (2R).
/// Where separate paths meet at a corner, each tool runs a little past the corner, so corners are the intersection of
/// the roundings rather than a spherical blend.
/// </remarks>
public sealed partial class MeshKernel
{
    /// <summary>Rounds edges with a constant radius.</summary>
    public Shape Fillet(Shape shape, IReadOnlyList<int> edges, double radius)
    {
        if (!(radius > 0) || double.IsInfinity(radius)) throw new KernelException("Fillet radius must be a positive number.");
        return Bevel(shape, edges, radius, radius, true);
    }

    /// <summary>
    /// Chamfers edges. <paramref name="distance"/> is measured along the lower-numbered face of the (first) edge,
    /// <paramref name="distance2"/> (default: the same) along the other one.
    /// </summary>
    public Shape Chamfer(Shape shape, IReadOnlyList<int> edges, double distance, double? distance2 = null)
    {
        double d2 = distance2 ?? distance;
        if (!(distance > 0) || !(d2 > 0) || double.IsInfinity(distance) || double.IsInfinity(d2)) throw new KernelException("Chamfer distances must be positive numbers.");
        return Bevel(shape, edges, distance, d2, false);
    }

    /// <summary>Paths turning by more than this at a vertex are split there (a corner, not a tangent continuation).</summary>
    private static readonly double BevelCornerAngle = MathX.Rad(20);

    /// <summary>One selected edge, oriented with face A on its left (seen from outside), with per-segment face data.</summary>
    private sealed class BevelPiece
    {
        public int Edge;
        public int StartVertex, EndVertex;   // mesh vertex ids of the ends (equal for a closed edge)
        public List<Vec3d> P = new();        // a closed edge repeats its first vertex at the end
        public List<int> FL = new(), FR = new();       // per segment: face on the left / right
        public List<Vec3d> NL = new(), NR = new();     // per segment: outward facet normal on the left / right
        public bool Closed;
        public int FirstFaceA; // topology FaceA of the edge (lower face id): the chamfer's first distance goes there

        public BevelPiece Reversed()
        {
            var r = new BevelPiece { Edge = Edge, StartVertex = EndVertex, EndVertex = StartVertex, Closed = Closed, FirstFaceA = FirstFaceA };
            for (int i = P.Count - 1; i >= 0; i--) r.P.Add(P[i]);
            for (int i = FL.Count - 1; i >= 0; i--) { r.FL.Add(FR[i]); r.FR.Add(FL[i]); r.NL.Add(NR[i]); r.NR.Add(NL[i]); }
            return r;
        }
    }

    /// <summary>A path to round: one or more pieces joined tangentially, possibly closed.</summary>
    private sealed class BevelPath
    {
        public List<int> Edges = new();
        public List<Vec3d> P = new();                  // vertices (a closed path does not repeat the first one)
        public List<int> FL = new(), FR = new();       // per segment i (P[i] -> P[i+1], wrapping when closed)
        public List<Vec3d> NL = new(), NR = new();
        public bool Closed;
        public bool D1OnLeft = true;
        // per vertex, filled by VertexNormals
        public Vec3d[] NA = Array.Empty<Vec3d>(), NB = Array.Empty<Vec3d>();
        public HashSet<int>[] FacesL = Array.Empty<HashSet<int>>(), FacesR = Array.Empty<HashSet<int>>();
        public int Segments => Closed ? P.Count : P.Count - 1;
        public string Label => Edges.Count == 1 ? $"edge {Edges[0]}" : $"edges {string.Join(", ", Edges.OrderBy(e => e))}";
    }

    private Shape Bevel(Shape shape, IReadOnlyList<int> edges, double d1, double d2, bool fillet)
    {
        var s = S(shape);
        if (edges.Count == 0) return s;
        var topo = s.Topology;
        foreach (var ei in edges)
            if (ei < 0 || ei >= topo.Edges.Count) throw new KernelException($"Edge index {ei} is out of range (0..{topo.Edges.Count - 1}).");
        var halfEdges = new Dictionary<long, int>(s.T.Length, LongComparer.Instance);
        for (int t = 0; t < s.TriangleCount; t++)
            for (int k = 0; k < 3; k++)
                halfEdges[HalfEdgeKey(s.T[3 * t + k], s.T[3 * t + (k + 1) % 3])] = t;

        // Selected edges → oriented pieces → tangent-continuous paths → split at sharp corners (over 20°) → redundant
        // straight-run vertices removed.
        var pieces = edges.Distinct().Select(ei => MakePiece(s, topo.Edges[ei], ei, halfEdges)).ToList();
        var paths = JoinPieces(s, pieces).SelectMany(SplitAtCorners).Select(SimplifyPath).ToList();
        foreach (var p in paths) VertexNormals(s, p);
        string what = fillet ? "Fillet" : "Chamfer";

        // Build every tool from the input shape first (edge indices refer to it), then apply them in turn.
        var tools = new List<(MeshSolid Tool, bool Convex, string Label)>();
        foreach (var path in paths)
        {
            var (tool, convex) = BevelTool(s, path, fillet, d1, d2);
            tools.Add((tool, convex, path.Label));
        }
        Shape current = s;
        foreach (var (tool, convex, label) in tools)
        {
            try
            {
                current = Boolean(convex ? BooleanOp.Subtract : BooleanOp.Union, current, new[] { (Shape)tool });
            }
            catch (KernelException ex)
            {
                throw new KernelException($"{what} of {label} failed: {ex.Message}", ex);
            }
        }
        return current;
    }

    private static long HalfEdgeKey(int u, int v) => ((long)u << 32) | (uint)v;

    /// <summary>
    /// Reads one feature edge. For each segment vk → vk+1 the triangle owning that
    /// half-edge has the edge on its boundary counter-clockwise, so it is the face on the
    /// left (seen from outside); the triangle owning the reverse half-edge is on the right.
    /// </summary>
    private static BevelPiece MakePiece(MeshSolid s, FeatureEdge fe, int index, Dictionary<long, int> halfEdges)
    {
        var e = fe.Edge;
        if (e.FaceA < 0 || e.FaceB < 0) throw new KernelException($"Edge {index} is not between two faces.");
        var vs = fe.Vertices;
        if (vs.Length < 2) throw new KernelException($"Edge {index} has no length.");
        bool closed = vs.Length > 3 && vs[0] == vs[^1];
        var piece = new BevelPiece { Edge = index, StartVertex = vs[0], EndVertex = vs[^1], Closed = closed, FirstFaceA = e.FaceA };
        foreach (var v in vs) piece.P.Add(s.P[v]);
        for (int k = 0; k + 1 < vs.Length; k++)
        {
            if (!halfEdges.TryGetValue(HalfEdgeKey(vs[k], vs[k + 1]), out var tl) || !halfEdges.TryGetValue(HalfEdgeKey(vs[k + 1], vs[k]), out var tr))
                throw new KernelException($"Edge {index} is not between two faces.");
            piece.FL.Add(s.TF[tl]); piece.FR.Add(s.TF[tr]);
            piece.NL.Add(s.TriCross(tl).Normalized()); piece.NR.Add(s.TriCross(tr).Normalized());
        }
        return piece;
    }

    /// <summary>Joins pieces meeting tangentially (direction and both faces continuous) into paths.</summary>
    private static List<BevelPath> JoinPieces(MeshSolid s, List<BevelPiece> pieces)
    {
        double cosJoin = Math.Cos(BevelCornerAngle);
        Vec3d EndNormal(BevelPiece pc, bool left, bool atEnd)
        {
            int seg = atEnd ? pc.FL.Count - 1 : 0;
            var p = atEnd ? pc.P[^1] : pc.P[0];
            return SideNormal(s, p, left ? pc.FL[seg] : pc.FR[seg], left ? pc.NL[seg] : pc.NR[seg]);
        }
        bool Smooth(BevelPiece a, BevelPiece b) // a ends where b starts
        {
            var da = (a.P[^1] - a.P[^2]).Normalized();
            var db = (b.P[1] - b.P[0]).Normalized();
            return Vec3d.Dot(da, db) > cosJoin
                   && Vec3d.Dot(EndNormal(a, true, true), EndNormal(b, true, false)) > cosJoin
                   && Vec3d.Dot(EndNormal(a, false, true), EndNormal(b, false, false)) > cosJoin;
        }
        var used = new bool[pieces.Count];
        var result = new List<BevelPath>();
        for (int i = 0; i < pieces.Count; i++)
        {
            if (used[i]) continue;
            used[i] = true;
            var chain = new LinkedList<BevelPiece>();
            chain.AddLast(pieces[i]);
            if (!pieces[i].Closed)
            {
                bool Extend(bool forward)
                {
                    var end = forward ? chain.Last!.Value : chain.First!.Value;
                    if (chain.First!.Value.StartVertex == chain.Last!.Value.EndVertex) return false; // loop complete
                    for (int j = 0; j < pieces.Count; j++)
                    {
                        if (used[j] || pieces[j].Closed) continue;
                        foreach (var cand in new[] { pieces[j], pieces[j].Reversed() })
                        {
                            if (forward ? cand.StartVertex != end.EndVertex || !Smooth(end, cand)
                                        : cand.EndVertex != end.StartVertex || !Smooth(cand, end)) continue;
                            if (forward) chain.AddLast(cand); else chain.AddFirst(cand);
                            used[j] = true;
                            return true;
                        }
                    }
                    return false;
                }
                while (Extend(true)) { }
                while (Extend(false)) { }
            }
            var ordered = chain.ToList();
            var path = new BevelPath();
            foreach (var pc in ordered)
            {
                path.Edges.Add(pc.Edge);
                for (int k = path.P.Count == 0 ? 0 : 1; k < pc.P.Count; k++) path.P.Add(pc.P[k]);
                path.FL.AddRange(pc.FL); path.FR.AddRange(pc.FR); path.NL.AddRange(pc.NL); path.NR.AddRange(pc.NR);
            }
            var head = ordered[0];
            path.D1OnLeft = head.FL[0] == head.FirstFaceA; // chamfer distance 1 on the first edge's lower-numbered face
            if (head.StartVertex == ordered[^1].EndVertex && path.P.Count > 3)
            {
                path.P.RemoveAt(path.P.Count - 1); // closing vertex
                // A loop that is not smooth where it closes is split there by SplitAtCorners.
                path.Closed = true;
            }
            result.Add(path);
        }
        return result;
    }

    /// <summary>Outward normal of one face at a point next to an edge segment: analytic when the surface type is known.</summary>
    private static Vec3d SideNormal(MeshSolid s, Vec3d p, int face, Vec3d facetNormal)
    {
        var info = s.Faces[face];
        if (info.Kind is SurfaceKind.Plane or SurfaceKind.Cylinder or SurfaceKind.Cone or SurfaceKind.Sphere or SurfaceKind.Torus)
        {
            var n = info.AnalyticNormal(p);
            if (!n.IsZero())
            {
                n = n.Normalized();
                return Vec3d.Dot(n, facetNormal) < 0 ? -n : n;
            }
        }
        return facetNormal;
    }

    /// <summary>Splits a path at vertices where it turns sharply (each part is rounded separately and runs past the corner).</summary>
    private static IEnumerable<BevelPath> SplitAtCorners(BevelPath path)
    {
        int n = path.P.Count;
        double cos = Math.Cos(BevelCornerAngle);
        var corners = new List<int>();
        for (int i = 0; i < n; i++)
        {
            if (!path.Closed && (i == 0 || i == n - 1)) continue;
            var a = path.P[(i - 1 + n) % n]; var b = path.P[i]; var c = path.P[(i + 1) % n];
            if (Vec3d.Dot((b - a).Normalized(), (c - b).Normalized()) < cos) corners.Add(i);
        }
        if (corners.Count == 0) { yield return path; yield break; }
        BevelPath Sub(int from, int segCount)
        {
            var r = new BevelPath { Edges = path.Edges, D1OnLeft = path.D1OnLeft };
            for (int k = 0; k <= segCount; k++) r.P.Add(path.P[(from + k) % n]);
            for (int k = 0; k < segCount; k++)
            {
                int sg = (from + k) % path.Segments;
                r.FL.Add(path.FL[sg]); r.FR.Add(path.FR[sg]); r.NL.Add(path.NL[sg]); r.NR.Add(path.NR[sg]);
            }
            return r;
        }
        if (path.Closed)
        {
            for (int c = 0; c < corners.Count; c++)
            {
                int from = corners[c], to = corners[(c + 1) % corners.Count];
                int count = ((to - from) % n + n) % n;
                if (count == 0) count = n;
                yield return Sub(from, count);
            }
        }
        else
        {
            int from = 0;
            foreach (var c in corners.Append(n - 1)) { yield return Sub(from, c - from); from = c; }
        }
    }

    /// <summary>
    /// Drops vertices where the path runs straight on and the faces on both sides stay the same (extra vertices that
    /// booleans insert along edges); keeps circular edges recognisable and the tool light.
    /// </summary>
    private static BevelPath SimplifyPath(BevelPath path)
    {
        int n = path.P.Count;
        if (n < 3) return path;
        var keep = new bool[n];
        for (int i = 0; i < n; i++)
        {
            if (!path.Closed && (i == 0 || i == n - 1)) { keep[i] = true; continue; }
            int sPrev = (i - 1 + path.Segments) % path.Segments, sNext = i % path.Segments;
            var a = path.P[(i - 1 + n) % n]; var b = path.P[i]; var c = path.P[(i + 1) % n];
            var d1 = b - a; var d2 = c - b;
            bool straight = Vec3d.Cross(d1, d2).Length <= 1e-9 * d1.Length * d2.Length && Vec3d.Dot(d1, d2) > 0;
            keep[i] = !(straight && path.FL[sPrev] == path.FL[sNext] && path.FR[sPrev] == path.FR[sNext]);
        }
        if (keep.All(k => k)) return path;
        var r = new BevelPath { Edges = path.Edges, D1OnLeft = path.D1OnLeft, Closed = path.Closed };
        int first = Array.IndexOf(keep, true);
        if (first < 0) return path;
        for (int k = 0; k < n; k++)
        {
            int i = path.Closed ? (first + k) % n : k;
            if (!keep[i]) continue;
            r.P.Add(path.P[i]);
            if (!path.Closed && i == n - 1) break;
            int sg = i % path.Segments;
            r.FL.Add(path.FL[sg]); r.FR.Add(path.FR[sg]); r.NL.Add(path.NL[sg]); r.NR.Add(path.NR[sg]);
        }
        if (r.P.Count < (r.Closed ? 3 : 2)) return path;
        return r;
    }

    /// <summary>Per-vertex face normals and adjacent faces of a path.</summary>
    private static void VertexNormals(MeshSolid s, BevelPath path)
    {
        int n = path.P.Count, segs = path.Segments;
        path.NA = new Vec3d[n]; path.NB = new Vec3d[n];
        path.FacesL = new HashSet<int>[n]; path.FacesR = new HashSet<int>[n];
        for (int i = 0; i < n; i++)
        {
            int prev = i > 0 ? i - 1 : path.Closed ? segs - 1 : -1;
            int next = i < segs ? i : -1;
            path.FacesL[i] = new HashSet<int>(); path.FacesR[i] = new HashSet<int>();
            Vec3d na = Vec3d.Zero, nb = Vec3d.Zero;
            foreach (var sg in new[] { prev, next })
            {
                if (sg < 0) continue;
                path.FacesL[i].Add(path.FL[sg]); path.FacesR[i].Add(path.FR[sg]);
                na += SideNormal(s, path.P[i], path.FL[sg], path.NL[sg]);
                nb += SideNormal(s, path.P[i], path.FR[sg], path.NR[sg]);
            }
            path.NA[i] = na.Normalized(); path.NB[i] = nb.Normalized();
        }
    }

    /// <summary>
    /// Builds the tool swept along <paramref name="path"/>. Cross-section, seen along the path: the corner region bounded
    /// by the bevel profile, plus margins outside the body (convex edge, subtracted) or inside it (concave edge, united).
    /// </summary>
    private (MeshSolid Tool, bool Convex) BevelTool(MeshSolid s, BevelPath path, bool fillet, double d1, double d2)
    {
        string what = fillet ? "Fillet radius" : "Chamfer distance";
        int n = path.P.Count;
        if (n < 2) throw new KernelException($"{path.Label} has no length.");
        double len = 0;
        for (int i = 0; i + 1 < n; i++) len += Vec3d.Distance(path.P[i], path.P[i + 1]);
        if (len < 1e-9) throw new KernelException($"{path.Label} has no length.");

        // Tangents (segment directions averaged at vertices; corner vertices of split paths use the adjoining segment).
        int segs = path.Closed ? n : n - 1;
        var dir = new Vec3d[segs];
        for (int i = 0; i < segs; i++) dir[i] = (path.P[(i + 1) % n] - path.P[i]).Normalized();
        var T = new Vec3d[n];
        for (int i = 0; i < n; i++)
        {
            if (!path.Closed && i == 0) T[i] = dir[0];
            else if (!path.Closed && i == n - 1) T[i] = dir[segs - 1];
            else T[i] = (dir[(i - 1 + segs) % segs] + dir[i % segs]).Normalized();
            if (T[i].IsZero()) T[i] = dir[Math.Min(i, segs - 1)];
        }

        double dl = path.D1OnLeft ? d1 : d2, dr = path.D1OnLeft ? d2 : d1;
        // Per vertex, in the cross-section plane (normal T): NA, NB = the two faces' outward normals projected into
        // the plane; UA = NA × T and UB = T × NB = unit directions from the edge along face A and along face B.
        // Convex edge: UB points against NA (face B falls away below face A's tangent plane). alpha = angle between UA
        // and UB. A ball of radius r touching both tangent lines touches them at t = r / tan(α/2) from the edge, with
        // its centre on the bisector at r / sin(α/2); the fillet arc between the contacts spans π − α.
        var NA = new Vec3d[n]; var NB = new Vec3d[n]; var UA = new Vec3d[n]; var UB = new Vec3d[n];
        var alpha = new double[n]; var tA = new double[n]; var tB = new double[n];
        bool? convex = null;
        for (int i = 0; i < n; i++)
        {
            var na = path.NA[i] - T[i] * Vec3d.Dot(path.NA[i], T[i]);
            var nb = path.NB[i] - T[i] * Vec3d.Dot(path.NB[i], T[i]);
            if (na.LengthSquared < 1e-12 || nb.LengthSquared < 1e-12) throw new KernelException($"{path.Label} runs along one of its faces' normals; it cannot be rounded.");
            NA[i] = na.Normalized(); NB[i] = nb.Normalized();
            UA[i] = Vec3d.Cross(NA[i], T[i]).Normalized();
            UB[i] = Vec3d.Cross(T[i], NB[i]).Normalized();
            bool cv = Vec3d.Dot(UB[i], NA[i]) < 0;
            if (convex is { } c0 && c0 != cv) throw new KernelException($"{path.Label} changes from convex to concave; round its parts separately.");
            convex = cv;
            alpha[i] = Math.Acos(Math.Clamp(Vec3d.Dot(UA[i], UB[i]), -1, 1));
            if (alpha[i] < MathX.Rad(5)) throw new KernelException($"{Cap(path.Label)} is too sharp to be rounded.");
            if (alpha[i] > MathX.Rad(175)) throw new KernelException($"{Cap(path.Label)} is (almost) tangent; there is nothing to round.");
            if (fillet) tA[i] = tB[i] = d1 / Math.Tan(alpha[i] / 2);
            else { tA[i] = dl; tB[i] = dr; }
        }
        bool isConvex = convex!.Value;

        // The bevel must fit on both faces: they have to reach at least as far as its contact lines.
        var faceVerts = new Dictionary<int, List<Vec3d>>();
        List<Vec3d> VertsOf(int f)
        {
            if (faceVerts.TryGetValue(f, out var l)) return l;
            var set = new HashSet<int>();
            for (int t = 0; t < s.TriangleCount; t++) if (s.TF[t] == f) { set.Add(s.T[3 * t]); set.Add(s.T[3 * t + 1]); set.Add(s.T[3 * t + 2]); }
            return faceVerts[f] = set.Select(v => s.P[v]).ToList();
        }
        double extTol = 1e-6 * Math.Max(1, s.Bounds.Diagonal);
        for (int i = 0; i < n; i++)
        {
            double reachA = path.FacesL[i].SelectMany(VertsOf).Select(v => Vec3d.Dot(v - path.P[i], UA[i])).DefaultIfEmpty(0).Max();
            double reachB = path.FacesR[i].SelectMany(VertsOf).Select(v => Vec3d.Dot(v - path.P[i], UB[i])).DefaultIfEmpty(0).Max();
            if (tA[i] > reachA * (1 + 1e-6) + extTol || tB[i] > reachB * (1 + 1e-6) + extTol)
                throw new KernelException($"{what} is too large for {path.Label}: it exceeds the adjacent face.");
        }

        double tmin = Math.Min(tA.Min(), tB.Min());
        // Curvature of the path: the sweep must not fold over on the inside of bends.
        // The local bend radius at each interior vertex is that of the circle through it and its two neighbours.
        var curvCenter = new Vec3d?[n]; var curvRadius = new double[n];
        double rhoMin = double.PositiveInfinity;
        for (int i = 0; i < n; i++)
        {
            curvRadius[i] = double.PositiveInfinity;
            if (!path.Closed && (i == 0 || i == n - 1)) continue;
            var pa = path.P[(i - 1 + n) % n]; var pb = path.P[i]; var pc = path.P[(i + 1) % n];
            if (Vec3d.Dot((pb - pa).Normalized(), (pc - pb).Normalized()) > 1 - 1e-12) continue;
            if (!EdgeClassifier.Circumcircle(pa, pb, pc, out var cc, out _, out var rho)) continue;
            curvCenter[i] = cc; curvRadius[i] = rho; rhoMin = Math.Min(rhoMin, rho);
        }
        // margin: how far the tool reaches beyond the faces (outside for convex, into the material for concave) so the
        // boolean has a clean overlap; ext: how far an open convex tool runs past its end points.
        double margin = Math.Min(0.25 * tmin, 0.3 * rhoMin);
        double ext = isConvex ? 0.25 * tmin : 0.0;

        // Arc subdivision: constant point count along the path.
        int arcSteps = 1;
        if (fillet)
        {
            // the same facet density as every other curved surface of the kernel (chord tolerance, at most 5 degrees)
            double step = MaxArcStep;
            // Largest angle whose chord stays within the tolerance of
            // a circle of radius r: sagitta r(1 − cos(θ/2)) = tol.
            double tolStep = 2 * Math.Acos(Math.Max(0.0, 1 - ChordTolerance / d1));
            if (tolStep > 1e-3) step = Math.Min(step, tolStep);
            arcSteps = Math.Max(2, (int)Math.Ceiling(alpha.Select(a => Math.PI - a).Max() / step));
        }

        // Cross-sections. kind: 0 = edge of the bevel profile leaving the point, 1 = any other edge.
        var rings = new List<Vec3d[]>(n);
        var centers = new Vec3d[n];
        int[]? kinds = null;
        bool reverse = false;
        for (int i = 0; i < n; i++)
        {
            var P = path.P[i];
            var TA = P + UA[i] * tA[i]; var TB = P + UB[i] * tB[i];
            var mid = new List<Vec3d>();
            if (fillet)
            {
                double half = alpha[i] / 2;
                var bis = (UA[i] + UB[i]).Normalized();
                var C = P + bis * (d1 / Math.Sin(half));
                centers[i] = C;
                var vA = TA - C; var vB = TB - C;
                double sweep = Math.PI - alpha[i];
                // Rotate vA about ±T (whichever turns it towards vB) in arcSteps equal steps (Rodrigues' rotation,
                // vA being perpendicular to the axis).
                var ax = Vec3d.Dot(Vec3d.Cross(vA, vB), T[i]) >= 0 ? T[i] : -T[i];
                for (int k = 0; k <= arcSteps; k++)
                {
                    if (k == 0) { mid.Add(TA); continue; }
                    if (k == arcSteps) { mid.Add(TB); continue; }
                    double a = sweep * k / arcSteps;
                    mid.Add(C + vA * Math.Cos(a) + Vec3d.Cross(ax, vA) * Math.Sin(a));
                }
            }
            else { mid.Add(TA); mid.Add(TB); centers[i] = P; }

            // Closing the profile into a polygon: a point P + c (NA + NB) lies c (1 + NA·NB) off both faces' tangent
            // lines, so c = margin × k1 puts the corner point exactly margin outside (convex) or inside (concave) both.
            var pts = new List<Vec3d>(); var kind = new List<int>();
            double k1 = 1.0 / (1.0 + Vec3d.Dot(NA[i], NB[i]));
            if (isConvex)
            {
                pts.Add(TA + NA[i] * margin); kind.Add(1);
                for (int k = 0; k < mid.Count; k++) { pts.Add(mid[k]); kind.Add(k + 1 < mid.Count ? 0 : 1); }
                pts.Add(TB + NB[i] * margin); kind.Add(1);
                pts.Add(P + (NA[i] + NB[i]) * (margin * k1)); kind.Add(1);
            }
            else
            {
                for (int k = 0; k < mid.Count; k++) { pts.Add(mid[k]); kind.Add(k + 1 < mid.Count ? 0 : 1); }
                pts.Add(TB - NB[i] * margin); kind.Add(1);
                pts.Add(P - (NA[i] + NB[i]) * (margin * k1)); kind.Add(1);
                pts.Add(TA - NA[i] * margin); kind.Add(1);
            }
            if (i == 0)
            {
                // Counter-clockwise about +T so that the side quads face outwards (the same order for every ring).
                Vec3d area = Vec3d.Zero;
                for (int k = 0; k < pts.Count; k++) area += Vec3d.Cross(pts[k] - P, pts[(k + 1) % pts.Count] - P);
                reverse = Vec3d.Dot(area, T[0]) < 0;
                int m0 = pts.Count;
                kinds = reverse ? Enumerable.Range(0, m0).Select(j => kind[(2 * m0 - 2 - j) % m0]).ToArray() : kind.ToArray();
            }
            if (reverse) pts.Reverse();
            // Fold check on the inside of bends.
            // A profile point reaching 95 % of the way to the bend centre would make neighbouring sections cross.
            if (curvCenter[i] is { } cc)
            {
                var toC = (cc - P) / curvRadius[i];
                foreach (var q in pts)
                    if (Vec3d.Dot(q - P, toC) >= 0.95 * curvRadius[i])
                        throw new KernelException($"{what} is too large for the curvature of {path.Label}.");
            }
            rings.Add(pts.ToArray());
        }
        int m = rings[0].Length;

        // Extend open paths a little past their ends (convex edges), so corners are cut cleanly.
        var allRings = new List<Vec3d[]>(rings);
        var ringTangents = new List<Vec3d>(T);
        if (!path.Closed && ext > 0)
        {
            allRings.Insert(0, rings[0].Select(p => p - T[0] * ext).ToArray()); ringTangents.Insert(0, T[0]);
            allRings.Add(rings[^1].Select(p => p + T[n - 1] * ext).ToArray()); ringTangents.Add(T[n - 1]);
        }

        bool straight = !path.Closed && Enumerable.Range(1, n - 1).All(i => Vec3d.Dot(dir[Math.Min(i, segs - 1)], dir[0]) > 1 - 1e-9);
        var bevelFace = BevelFaceInfo(path, fillet, d1, straight, centers, rings, kinds!, T);

        // Join consecutive rings with quads (wrapping round for a closed path): quad
        // k belongs to the bevel face when profile edge k is part of the arc/chamfer
        // line, otherwise to its own auxiliary face; open paths get planar end caps.
        var b = new MeshBuilder(WeldTol(s.Bounds));
        var ids = allRings.Select(r => r.Select(b.AddVertex).ToArray()).ToList();
        int bevelId = b.AddFace(bevelFace);
        var sideFace = new int[m];
        for (int k = 0; k < m; k++)
            sideFace[k] = kinds![k] == 0 ? bevelId : b.AddFace(straight ? FaceInfo.Plane(allRings[0][k], Vec3d.UnitZ) : FaceInfo.Other());
        int nr = ids.Count;
        int spans = path.Closed ? nr : nr - 1;
        for (int j = 0; j < spans; j++)
        {
            var r0 = ids[j]; var r1 = ids[(j + 1) % nr];
            for (int k = 0; k < m; k++)
            {
                int k2 = (k + 1) % m;
                b.AddQuad(r0[k], r0[k2], r1[k2], r1[k], sideFace[k]);
            }
        }
        if (!path.Closed)
        {
            var t0 = ringTangents[0]; var t1 = ringTangents[^1];
            int cap0 = b.AddFace(FaceInfo.Plane(allRings[0][0], -t0));
            int cap1 = b.AddFace(FaceInfo.Plane(allRings[^1][0], t1));
            if (!b.AddPlanarRegion(Frame3d.FromNormal(allRings[0][0], t0), new[] { (IReadOnlyList<int>)ids[0] }, cap0, true) ||
                !b.AddPlanarRegion(Frame3d.FromNormal(allRings[^1][0], t1), new[] { (IReadOnlyList<int>)ids[^1] }, cap1, false))
                throw new KernelException($"Could not build the rounding tool for {path.Label}.");
        }
        return (b.Build(this), isConvex);
    }

    private static string Cap(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    /// <summary>
    /// Surface metadata of the rounded face: cylinder / plane along straight edges, torus / cone around circular
    /// edges when the cross-section is the same all round, otherwise a free-form face.
    /// </summary>
    private static FaceInfo BevelFaceInfo(BevelPath path, bool fillet, double radius, bool straight, Vec3d[] centers,
                                          List<Vec3d[]> rings, int[] kinds, Vec3d[] T)
    {
        int n = path.P.Count;
        // first and last profile points of ring 0 (TA and TB in ring order)
        int firstK = Array.IndexOf(kinds, 0);
        int lastK = firstK; while (kinds[(lastK + 1) % kinds.Length] == 0) lastK = (lastK + 1) % kinds.Length;
        lastK = (lastK + 1) % kinds.Length;
        if (straight)
        {
            if (fillet) return FaceInfo.Cylinder(centers[0], T[0], radius);
            var a = rings[0][firstK]; var c = rings[0][lastK];
            var nrm = Vec3d.Cross(c - a, T[0]).Normalized();
            if (Vec3d.Dot(nrm, path.P[0] - a) > 0) nrm = -nrm; // as seen from the tool (away from the edge)
            return FaceInfo.Plane(a, nrm);
        }
        if (n < 4) return FaceInfo.Other();
        // Circular path: the fillet is a torus if every arc centre sits at the same radius and height about the
        // circle's axis; a chamfer is a cone if both contact lines do (semi-angle from their radius and height change).
        var pts = path.P.ToList();
        if (path.Closed) pts.Add(pts[0]);
        if (!EdgeClassifier.TryCircle(pts, path.Closed, out var center, out var axis, out var _)) return FaceInfo.Other();
        double tol = 1e-6 * Math.Max(1, (pts[0] - center).Length);
        (double R, double H) Polar(Vec3d p) { var d = p - center; double h = Vec3d.Dot(d, axis); return ((d - axis * h).Length, h); }
        if (fillet)
        {
            var (r0, h0) = Polar(centers[0]);
            for (int i = 1; i < n; i++) { var (ri, hi) = Polar(centers[i]); if (Math.Abs(ri - r0) > tol || Math.Abs(hi - h0) > tol) return FaceInfo.Other(); }
            return FaceInfo.Torus(center + axis * h0, axis, r0, radius);
        }
        var (rA, hA) = Polar(rings[0][firstK]); var (rB, hB) = Polar(rings[0][lastK]);
        for (int i = 1; i < n; i++)
        {
            var (ra, ha) = Polar(rings[i][firstK]); var (rb, hb) = Polar(rings[i][lastK]);
            if (Math.Abs(ra - rA) > tol || Math.Abs(ha - hA) > tol || Math.Abs(rb - rB) > tol || Math.Abs(hb - hB) > tol) return FaceInfo.Other();
        }
        if (Math.Abs(hB - hA) < tol) return FaceInfo.Other();
        return FaceInfo.Cone(center + axis * hA, axis, rA, Math.Atan((rB - rA) / (hB - hA)));
    }
}
