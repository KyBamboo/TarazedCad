using System.Diagnostics;
using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace TarazedCad.Drafting;

/// <summary>A body for hidden-line removal: its tessellation (own coordinates) and placement in the world.</summary>
public sealed class HlrBody
{
    public required ShapeMesh Mesh { get; init; }
    public Mat4d World { get; init; } = Mat4d.Identity;
    /// <summary>Caller's identifier (body key), carried into the result.</summary>
    public string Key { get; init; } = "";
}

public sealed class HlrOptions
{
    /// <summary>Keep the occluded parts of edges and silhouettes (drawn dashed).</summary>
    public bool HiddenLines { get; set; } = true;
    /// <summary>Keep edges between faces that meet tangentially (fillet boundaries).</summary>
    public bool TangentEdges { get; set; } = true;
    public bool Silhouettes { get; set; } = true;
    /// <summary>Section: world plane whose normal points at the removed side (toward the viewer). Material in front is cut away.</summary>
    public Plane3d? Section { get; set; }
    /// <summary>
    /// General section (offset, half or broken-out; overrides <see cref="Section"/>): the region it removes, the cut faces
    /// it leaves and the cut-face outline pieces it hides.
    /// </summary>
    public SectionCut? Cut { get; set; }

    /// <summary>The section in effect: <see cref="Cut"/>, else a full section through <see cref="Section"/>.</summary>
    public SectionCut? EffectiveCut => Cut ?? (Section is { } p ? new PlaneCut(p) : null);
    /// <summary>Chordal deflection of the meshes (mm); sets the depth tolerance of the visibility test.</summary>
    public double Deflection { get; set; } = 0.02;
    /// <summary>Angular step (degrees) at which circular edges are sampled for visibility.</summary>
    public double CircleStepDeg { get; set; } = 2.0;
}

public enum HlrLineKind { Edge, Tangent, Silhouette, SectionEdge }

/// <summary>One visible or hidden piece of a projected edge or silhouette, in view-plane coordinates (model mm).</summary>
public sealed class HlrCurve
{
    public required Curve2d Curve { get; init; }
    public bool Visible { get; init; }
    public HlrLineKind Kind { get; init; }
    public int Body { get; init; }
    /// <summary>Topological edge index of the body (edges), or −1.</summary>
    public int Edge { get; init; } = -1;
    /// <summary>Face index (silhouettes), or −1.</summary>
    public int Face { get; init; } = -1;
}

/// <summary>A projected topological edge (whether or not any of it is visible): what dimensions and snapping refer to.</summary>
public sealed class HlrEdgeInfo
{
    public int Body { get; init; }
    public int Edge { get; init; }
    public CurveKind Kind { get; init; }
    public Vec3d Start3 { get; init; }
    public Vec3d End3 { get; init; }
    public Vec2d Start { get; init; }
    public Vec2d End { get; init; }
    public bool Closed { get; init; }
    /// <summary>Circle edges: world centre, axis and radius; projected centre.</summary>
    public Vec3d Center3 { get; init; }
    public Vec3d Axis3 { get; init; }
    public double Radius { get; init; }
    public Vec2d Center { get; init; }
    /// <summary>A circle seen along its axis: drawn as a true circle/arc.</summary>
    public bool TrueCircle { get; init; }
    /// <summary>Angular extent of a circular edge (radians, 2π for full circles).</summary>
    public double Sweep { get; init; }
    public bool AnyVisible { get; set; }
    public bool AnyDrawn { get; set; }
    /// <summary>The 2D curve of the whole edge (exact where possible).</summary>
    public Curve2d? Curve { get; set; }
}

/// <summary>Silhouette generator of a cylinder (a straight line in the view), referenceable by face and side.</summary>
public sealed class HlrSilhouetteInfo
{
    public int Body { get; init; }
    public int Face { get; init; }
    public int Side { get; init; }
    public Vec2d Start { get; init; }
    public Vec2d End { get; init; }
}

/// <summary>A circle seen along its axis (for centre marks).</summary>
public sealed record HlrCircle(Vec2d Center, double Radius, int Body, int Edge, bool Full, bool Drawn);

/// <summary>The projected axis of a full cylinder seen from the side (for centre lines).</summary>
public sealed record HlrAxis(Vec2d Start, Vec2d End, int Body, int Face, double Radius)
{
    /// <summary>Faces of the cylinder (split cylinders have several).</summary>
    public IReadOnlyList<int> Faces { get; init; } = Array.Empty<int>();
    /// <summary>Some silhouette or edge of the cylinder is drawn in the view (else it is hidden and gets no centre line).</summary>
    public bool Drawn { get; init; }
}

/// <summary>Cut face of a body in a section view: closed loops (even-odd) in view-plane coordinates.</summary>
public sealed record HlrSection(int Body, List<List<Vec2d>> Loops)
{
    /// <summary>True when <paramref name="p"/> lies in the even-odd region of the loops.</summary>
    public bool Contains(Vec2d p)
    {
        bool inside = false;
        foreach (var l in Loops) if (Polygon2d.Contains(l, p)) inside = !inside;
        return inside;
    }

    /// <summary>Area of the even-odd region (outer loops minus holes, by nesting depth).</summary>
    public double EvenOddArea()
    {
        double total = 0;
        for (int i = 0; i < Loops.Count; i++)
        {
            var a = Math.Abs(Polygon2d.SignedArea(Loops[i]));
            int depth = 0;
            // A point just inside the loop near its first edge (a vertex may lie on a neighbouring loop of an offset section).
            var l0 = Loops[i][0]; var l1 = Loops[i][1 % Loops[i].Count];
            var edge = l1 - l0; double el = Math.Max(edge.Length, 1e-300);
            var probe = (l0 + l1) * 0.5 + edge.Perp() / el * (Math.Sign(Polygon2d.SignedArea(Loops[i])) * Math.Max(1e-9, el * 1e-4));
            for (int j = 0; j < Loops.Count; j++)
                if (j != i && Math.Abs(Polygon2d.SignedArea(Loops[j])) > a && Polygon2d.Contains(Loops[j], probe)) depth++;
            total += depth % 2 == 0 ? a : -a;
        }
        return total;
    }
}

public sealed class HlrResult
{
    public ViewFrame Frame { get; init; }
    public List<HlrCurve> Curves { get; } = new();
    public List<HlrEdgeInfo> Edges { get; } = new();
    public List<HlrSilhouetteInfo> Silhouettes { get; } = new();
    public List<HlrCircle> Circles { get; } = new();
    public List<HlrAxis> Axes { get; } = new();
    public List<HlrSection> Sections { get; } = new();
    /// <summary>Broken-out sections: thin break lines (view-plane polylines) where the boundary passes over removed material.</summary>
    public List<List<Vec2d>> BreakLines { get; } = new();
    /// <summary>Extent of all drawn geometry (view-plane mm).</summary>
    public Box2d Bounds { get; set; } = Box2d.Empty;
    public double Milliseconds { get; set; }
    public int TriangleCount { get; set; }

    public HlrEdgeInfo? FindEdge(int body, int edge) => Edges.FirstOrDefault(e => e.Body == body && e.Edge == edge);
}

/// <summary>
/// Kernel-independent hidden-line removal on tessellations. Candidate curves are the bodies' topological edges (circles
/// re-sampled exactly from their centre/axis/radius), contour generators of curved faces (where the vertex normals turn
/// away from the viewer; cylinder and sphere contours are snapped onto the exact surface) and, in section views, the cut
/// outlines. Each straight piece of a candidate is clipped against every front-facing triangle (back faces of closed
/// solids never occlude first) through a uniform grid, giving exact occluded intervals; the curve is split where its
/// visibility changes. Circles come out as exact arcs (seen along the axis) or elliptical arcs, lines as lines. Hidden
/// pieces lying on visible lines, and duplicates, are removed (a visible line has precedence over a hidden one).
/// </summary>
public static class HiddenLines
{
    // An occluding triangle already projected to the view plane (A, B, C counter-clockwise), with its depth written as
    // a plane over view-plane x, y. Slope = |∇z|: how fast depth changes per mm sideways, used to widen tolerances.
    private struct Tri
    {
        public Vec2d A, B, C;
        public double Pa, Pb, Pc; // depth plane z = Pa x + Pb y + Pc
        public double ZMax, Slope;
        public double MinX, MinY, MaxX, MaxY;
    }

    // A world-space polyline to be tested for visibility. Positions along it are given as u = segment index + fraction
    // (0 .. Points.Count − 1); all the hidden/visible intervals below use that parameter.
    private sealed class Candidate
    {
        public List<Vec3d> Points = new();
        public HlrLineKind Kind;
        public int Body, Edge = -1, Face = -1;
        // Exact circle parametrisation (angles per point) when known.
        public bool IsCircle;
        public Vec3d C, U, V, N; public double R;
        public double[]? Angles;
        public bool AlwaysVisible;
        public bool Closed;
    }

    /// <summary>
    /// Projects the bodies into <paramref name="frame"/> and returns the visible and hidden line work.
    /// </summary>
    public static HlrResult Compute(IReadOnlyList<HlrBody> bodies, ViewFrame frame, HlrOptions? options = null)
    {
        var sw = Stopwatch.StartNew();
        options ??= new HlrOptions();
        var result = new HlrResult { Frame = frame };
        var toward = frame.Toward;

        // ---- world meshes (clipped for sections) ----
        var full = new List<ShapeMesh>(bodies.Count);
        var kept = new List<ShapeMesh>(bodies.Count);
        var caps = new List<ShapeMesh?>(bodies.Count);
        var world = Box3d.Empty;
        foreach (var b in bodies)
        {
            var m = b.World.IsIdentity ? b.Mesh : b.Mesh.Transformed(b.World);
            full.Add(m);
            world.Add(m.Bounds());
        }
        // D = model size (bounding-box diagonal, mm). Most tolerances below are fractions of it so the algorithm
        // behaves the same for a 5 mm part and a 5 m assembly.
        double D = world.IsEmpty ? 1 : Math.Max(world.Diagonal, 1e-6);
        var cut = options.EffectiveCut;
        for (int bi = 0; bi < full.Count; bi++)
        {
            var m = full[bi];
            if (cut != null)
            {
                ShapeMesh? cap = null;
                var loops2 = new List<List<Vec2d>>();
                foreach (var face in cut.Faces(m))
                {
                    var c = MeshSection.Cap(face.Loops, face.Plane);
                    if (!c.IsEmpty) { if (cap == null) cap = c; else cap.Append(c); }
                    loops2.AddRange(face.Loops.Select(l => l.Select(frame.Project).ToList()));
                }
                caps.Add(cap);
                kept.Add(cut.Clip(m));
                if (loops2.Count > 0) result.Sections.Add(new HlrSection(bi, loops2));
            }
            else { caps.Add(null); kept.Add(m); }
        }
        if (cut != null) result.BreakLines.AddRange(cut.BreakLines(full, frame));

        // ---- occluders: front-facing triangles ----
        var tris = new List<Tri>();
        void AddOccluders(ShapeMesh m)
        {
            var pos = m.Positions; var idx = m.Indices;
            for (int t = 0; t + 2 < idx.Count; t += 3)
            {
                var a = pos[idx[t]]; var b = pos[idx[t + 1]]; var c = pos[idx[t + 2]];
                var n = Vec3d.Cross(b - a, c - a);
                if (Vec3d.Dot(n, toward) <= 0) continue;
                var a2 = frame.Project(a); var b2 = frame.Project(b); var c2 = frame.Project(c);
                // det = twice the projected area; triangles seen edge-on (area ~0) cannot hide anything.
                double det = Vec2d.Cross(b2 - a2, c2 - a2);
                if (det < 1e-14 * D * D) continue;
                // Fit z = Pa·x + Pb·y + Pc through the three projected corners (Cramer's rule on the edge vectors).
                double za = frame.Depth(a), zb = frame.Depth(b), zc = frame.Depth(c);
                double pa = ((zb - za) * (c2.Y - a2.Y) - (zc - za) * (b2.Y - a2.Y)) / det;
                double pb = ((zc - za) * (b2.X - a2.X) - (zb - za) * (c2.X - a2.X)) / det;
                tris.Add(new Tri
                {
                    A = a2, B = b2, C = c2, Pa = pa, Pb = pb, Pc = za - pa * a2.X - pb * a2.Y,
                    ZMax = Math.Max(za, Math.Max(zb, zc)), Slope = Math.Sqrt(pa * pa + pb * pb),
                    MinX = Math.Min(a2.X, Math.Min(b2.X, c2.X)), MaxX = Math.Max(a2.X, Math.Max(b2.X, c2.X)),
                    MinY = Math.Min(a2.Y, Math.Min(b2.Y, c2.Y)), MaxY = Math.Max(a2.Y, Math.Max(b2.Y, c2.Y)),
                });
            }
        }
        // Section caps occlude too: they close the cut solids so what lies behind a cut face stays hidden.
        foreach (var m in kept) AddOccluders(m);
        foreach (var c in caps) if (c != null) AddOccluders(c);
        result.TriangleCount = tris.Count;

        // ---- candidates ----
        var cands = new List<Candidate>();
        for (int bi = 0; bi < full.Count; bi++)
            CollectEdges(bi, full[bi], frame, options, cut, D, cands, result);
        if (options.Silhouettes)
            for (int bi = 0; bi < kept.Count; bi++)
                CollectSilhouettes(bi, kept[bi], frame, D, cands, result);
        foreach (var sec in result.Sections)
            foreach (var loop in sec.Loops)
            {
                // Section outlines lie on the cut faces, in front of everything that is left. Pieces the cut hides
                // (offset jogs inside material, the split of a half section, broken-out boundaries) are left out.
                bool InMaterial(Vec2d q) => result.Sections.Any(x => x.Contains(q));
                var hide = new bool[loop.Count];
                bool any = false;
                if (cut != null)
                    for (int i = 0; i < loop.Count; i++) { hide[i] = cut.HidesOutline(loop[i], loop[(i + 1) % loop.Count], frame, InMaterial, Math.Max(1e-7 * D, 1e-9)); any |= hide[i]; }
                if (!any)
                {
                    cands.Add(new Candidate { Kind = HlrLineKind.SectionEdge, Body = sec.Body, AlwaysVisible = true, Closed = true, Points = loop.Select(p => frame.Unproject(p, 0)).ToList() });
                    continue;
                }
                // Open runs between hidden pieces, starting after one so a run never wraps the loop's first vertex.
                int first = Array.IndexOf(hide, true);
                var run = new List<Vec2d>();
                for (int k = 1; k <= loop.Count; k++)
                {
                    int i = (first + k) % loop.Count;
                    if (hide[i]) { if (run.Count >= 2) cands.Add(Open(run)); run = new List<Vec2d>(); continue; }
                    if (run.Count == 0) run.Add(loop[i]);
                    run.Add(loop[(i + 1) % loop.Count]);
                }
                if (run.Count >= 2) cands.Add(Open(run));
                Candidate Open(List<Vec2d> pts) => new() { Kind = HlrLineKind.SectionEdge, Body = sec.Body, AlwaysVisible = true, Points = pts.Select(p => frame.Unproject(p, 0)).ToList() };
            }
        CollectAxes(full, kept, frame, D, cut != null, result);

        // ---- grid over the occluders ----
        var box = Box2d.Empty;
        foreach (var t in tris) { box.Add(new Vec2d(t.MinX, t.MinY)); box.Add(new Vec2d(t.MaxX, t.MaxY)); }
        var grid = new TriGrid(tris, box);
        // Depth tolerance: a faceted surface can sit up to the chordal deflection away from the exact edges lying on
        // it, so an occluder must be more than that (with 20 % margin) in front before it hides anything; otherwise
        // edges would be hidden by their own faces. Triangles are also shrunk inward by a hair (shrink) so an edge
        // running exactly along a triangle's border is not counted as covered by it.
        double epsAbs = Math.Max(2e-6 * D, 1.2 * options.Deflection);
        double shrink = 1e-9 * D;

        // ---- visibility and output pieces ----
        var visiblePieces = new List<HlrCurve>();
        var hiddenPieces = new List<HlrCurve>();
        var stamp = new int[tris.Count];
        int stampId = 0;
        foreach (var cand in cands)
        {
            int n = cand.Points.Count;
            if (n < 2) continue;
            var occluded = new List<(double A, double B)>();
            if (!cand.AlwaysVisible && tris.Count > 0)
            {
                for (int i = 0; i + 1 < n; i++)
                {
                    var p0 = cand.Points[i]; var p1 = cand.Points[i + 1];
                    var q0 = frame.Project(p0); var q1 = frame.Project(p1);
                    double z0 = frame.Depth(p0), z1 = frame.Depth(p1);
                    double len2 = Vec2d.Distance(q0, q1);
                    // Sub-segments no longer than a grid cell keep the triangle queries local.
                    int sub = Math.Max(1, (int)Math.Ceiling(len2 / (grid.Cell * 2)));
                    for (int k = 0; k < sub; k++)
                    {
                        double s0 = k / (double)sub, s1 = (k + 1) / (double)sub;
                        var a2 = Vec2d.Lerp(q0, q1, s0); var b2 = Vec2d.Lerp(q0, q1, s1);
                        double za = MathX.Lerp(z0, z1, s0), zb = MathX.Lerp(z0, z1, s1);
                        // A triangle spanning several grid cells is reported once per cell; stamping it with the
                        // current query number ("mailboxing") skips the repeats without clearing an array each time.
                        stampId++;
                        if (stampId == int.MaxValue) { Array.Clear(stamp); stampId = 1; }
                        double zmin = Math.Min(za, zb);
                        grid.Query(Math.Min(a2.X, b2.X), Math.Min(a2.Y, b2.Y), Math.Max(a2.X, b2.X), Math.Max(a2.Y, b2.Y), ti =>
                        {
                            if (stamp[ti] == stampId) return;
                            stamp[ti] = stampId;
                            ref readonly var t = ref grid.Tris[ti];
                            // Quick reject: the whole triangle is behind the sub-segment. On steep triangles a tiny
                            // sideways error is a large depth error, so the tolerance grows with the slope.
                            if (t.ZMax <= zmin + epsAbs) return;
                            // Map the hidden fraction of the sub-segment back to the candidate's u parameter.
                            if (Occlude(in t, a2, b2, za, zb, epsAbs * (1 + t.Slope), shrink, out var o0, out var o1))
                                occluded.Add((i + s0 + o0 * (s1 - s0), i + s0 + o1 * (s1 - s0)));
                        });
                    }
                }
            }
            var hidden = Merge(occluded, 1e-7);
            // Occluded pieces from neighbouring triangles meet with hairline gaps (the inward shrink): join them first.
            hidden = MergeGaps(hidden, cand, frame, Math.Max(1e-6 * D, 8 * shrink));
            // Visibility flips shorter than the depth tolerance can resolve are noise: a hidden edge leaving a visible
            // vertex starts with a stub whose depth is within tolerance of the occluder, and pinholes along shared
            // triangle edges give specks. Absorb both.
            double stub = Math.Max(5 * epsAbs, 1e-4 * D);
            hidden = hidden.Where(h => Length2d(cand, h.A, h.B, frame) >= stub * 0.5 || (h.A <= 1e-9 && h.B >= n - 1 - 1e-9)).ToList();
            var visible = Complement(hidden, 0, n - 1);
            if (hidden.Count > 0)
            {
                var absorbed = visible.Where(v => Length2d(cand, v.A, v.B, frame) < stub).ToList();
                if (absorbed.Count > 0)
                {
                    hidden = Merge(hidden.Concat(absorbed).ToList(), 1e-7);
                    visible = Complement(hidden, 0, n - 1);
                }
            }
            // Drop slivers: pieces shorter than a few microns relative to the model.
            double minLen = 1e-5 * D;
            foreach (var (a, b) in visible) Emit(cand, a, b, true, frame, minLen, visiblePieces);
            if (options.HiddenLines) foreach (var (a, b) in hidden) Emit(cand, a, b, false, frame, minLen, hiddenPieces);
        }

        // ---- precedence: visible over hidden, no duplicates ----
        double tol = Math.Max(1e-5 * D, 0.5 * options.Deflection);
        var cover = new Coverage(box.IsEmpty ? new Box2d(new Vec2d(-1, -1), new Vec2d(1, 1)) : box, D, tol);
        // Where two pieces coincide the first one added wins, so add in order of importance (section outline, real
        // edge, silhouette, tangent edge) and longest first. Hidden pieces are then tested against everything visible.
        int Rank(HlrCurve c) => c.Kind switch { HlrLineKind.SectionEdge => 0, HlrLineKind.Edge => 1, HlrLineKind.Silhouette => 2, _ => 3 };
        foreach (var c in visiblePieces.OrderBy(Rank).ThenByDescending(c => CurveUtil.Length(c.Curve)))
            foreach (var piece in cover.AddUncovered(c, tol))
                result.Curves.Add(piece);
        var hiddenCover = new Coverage(cover);
        foreach (var c in hiddenPieces.OrderBy(Rank).ThenByDescending(c => CurveUtil.Length(c.Curve)))
            foreach (var piece in hiddenCover.AddUncovered(c, tol))
                result.Curves.Add(piece);

        // ---- bookkeeping for references ----
        foreach (var c in result.Curves)
        {
            if (c.Edge < 0) continue;
            var info = result.FindEdge(c.Body, c.Edge);
            if (info == null) continue;
            info.AnyDrawn = true;
            if (c.Visible) info.AnyVisible = true;
        }
        for (int i = 0; i < result.Axes.Count; i++)
        {
            var ax = result.Axes[i];
            var faces = ax.Faces.ToHashSet();
            // Seen from the side a cylinder shows as its silhouettes (its circular edges are edge-on lines that also lie
            // on other outlines): it gets a centre line when a silhouette is drawn.
            bool drawn = result.Curves.Any(c => c.Body == ax.Body && c.Kind == HlrLineKind.Silhouette && c.Face >= 0 && faces.Contains(c.Face));
            result.Axes[i] = ax with { Drawn = drawn };
        }
        foreach (var e in result.Edges.Where(e => e.TrueCircle && (e.Closed || e.Sweep >= Math.PI - 1e-6)))
            result.Circles.Add(new HlrCircle(e.Center, e.Radius, e.Body, e.Edge, e.Closed, e.AnyDrawn));
        var bounds = Box2d.Empty;
        foreach (var c in result.Curves) bounds.Add(c.Curve.Bounds());
        foreach (var s in result.Sections) foreach (var l in s.Loops) foreach (var p in l) bounds.Add(p);
        result.Bounds = bounds;
        result.Milliseconds = sw.Elapsed.TotalMilliseconds;
        return result;
    }

    // ------------------------------------------------------------------ occlusion of one segment by one triangle

    /// <summary>Parameter interval [o0, o1] ⊂ [0, 1] of segment a→b hidden by the triangle (if any).</summary>
    private static bool Occlude(in Tri t, Vec2d a, Vec2d b, double za, double zb, double eps, double shrink, out double o0, out double o1)
    {
        o0 = 0; o1 = 1;
        // First clip the 2D segment to the inside of the triangle (intersection of its three edge half-planes,
        // Cyrus-Beck style), giving the overlap [t0, t1]; then compare depths over that overlap.
        double t0 = 0, t1 = 1;
        if (!ClipEdge(t.A, t.B, a, b, shrink, ref t0, ref t1)) return false;
        if (!ClipEdge(t.B, t.C, a, b, shrink, ref t0, ref t1)) return false;
        if (!ClipEdge(t.C, t.A, a, b, shrink, ref t0, ref t1)) return false;
        if (t1 - t0 <= 1e-12) return false;
        // Depth difference (triangle minus segment) is linear in t: hidden where > eps.
        double g0 = t.Pa * a.X + t.Pb * a.Y + t.Pc - za - eps;
        double g1 = t.Pa * b.X + t.Pb * b.Y + t.Pc - zb - eps;
        double ga = g0 + (g1 - g0) * t0, gb = g0 + (g1 - g0) * t1;
        if (ga <= 0 && gb <= 0) return false;
        if (ga > 0 && gb > 0) { o0 = t0; o1 = t1; return true; }
        double tz = t0 + (t1 - t0) * (ga / (ga - gb));
        if (ga > 0) { o0 = t0; o1 = tz; } else { o0 = tz; o1 = t1; }
        return o1 - o0 > 1e-12;
    }

    /// <summary>Restricts [t0, t1] to the part of a→b left of the (CCW) triangle edge p→q, shrunk inward by <paramref name="shrink"/>.</summary>
    private static bool ClipEdge(Vec2d p, Vec2d q, Vec2d a, Vec2d b, double shrink, ref double t0, ref double t1)
    {
        var e = q - p;
        double el = e.Length;
        if (el <= 0) return false;
        // fa, fb = signed distances of a and b to the left of edge p→q (positive inside), less the shrink margin.
        double fa = Vec2d.Cross(e, a - p) / el - shrink, fb = Vec2d.Cross(e, b - p) / el - shrink;
        if (fa < 0 && fb < 0) return false;
        if (fa >= 0 && fb >= 0) return true;
        double tc = fa / (fa - fb);
        if (fa < 0) t0 = Math.Max(t0, tc); else t1 = Math.Min(t1, tc);
        return t1 > t0;
    }

    // Union of intervals: sort by start and fuse any that overlap or are within gap (parameter units) of each other.
    private static List<(double A, double B)> Merge(List<(double A, double B)> iv, double gap)
    {
        var r = new List<(double, double)>();
        foreach (var (a, b) in iv.OrderBy(x => x.A))
        {
            if (r.Count > 0 && a <= r[^1].Item2 + gap) r[^1] = (r[^1].Item1, Math.Max(r[^1].Item2, b));
            else r.Add((a, b));
        }
        return r;
    }

    /// <summary>Merges sorted intervals whose gap is shorter than <paramref name="gap"/> in projected length.</summary>
    private static List<(double A, double B)> MergeGaps(List<(double A, double B)> iv, Candidate c, ViewFrame frame, double gap)
    {
        var r = new List<(double A, double B)>();
        foreach (var x in iv)
        {
            if (r.Count > 0 && Length2d(c, r[^1].B, x.A, frame) < gap) r[^1] = (r[^1].A, Math.Max(r[^1].B, x.B));
            else r.Add(x);
        }
        return r;
    }

    // The gaps between sorted, merged intervals within [lo, hi]: the visible parts when iv is the hidden parts.
    private static List<(double A, double B)> Complement(List<(double A, double B)> iv, double lo, double hi)
    {
        var r = new List<(double, double)>();
        double cur = lo;
        foreach (var (a, b) in iv)
        {
            if (a > cur) r.Add((cur, Math.Min(a, hi)));
            cur = Math.Max(cur, b);
        }
        if (cur < hi) r.Add((cur, hi));
        return r;
    }

    // ------------------------------------------------------------------ output pieces

    private static void Emit(Candidate c, double u0, double u1, bool visible, ViewFrame frame, double minLen, List<HlrCurve> output)
    {
        if (u1 - u0 <= 1e-9) return;
        var curve = Build(c, u0, u1, frame, minLen);
        if (curve == null) return;
        if (CurveUtil.Length(curve) < minLen) return;
        output.Add(new HlrCurve { Curve = curve, Visible = visible, Kind = c.Kind, Body = c.Body, Edge = c.Edge, Face = c.Face });
    }

    /// <summary>Projected length of the candidate between parameters u0 and u1.</summary>
    private static double Length2d(Candidate c, double u0, double u1, ViewFrame frame)
    {
        double len = 0;
        var prev = frame.Project(At(c, u0));
        for (int i = (int)Math.Floor(u0) + 1; i < u1 && i < c.Points.Count; i++) { var p = frame.Project(c.Points[i]); len += Vec2d.Distance(prev, p); prev = p; }
        return len + Vec2d.Distance(prev, frame.Project(At(c, u1)));
    }

    private static Vec3d At(Candidate c, double u)
    {
        int i = Math.Clamp((int)Math.Floor(u), 0, c.Points.Count - 2);
        return Vec3d.Lerp(c.Points[i], c.Points[i + 1], u - i);
    }

    private static double AngleAt(Candidate c, double u)
    {
        var a = c.Angles!;
        int i = Math.Clamp((int)Math.Floor(u), 0, a.Length - 2);
        return MathX.Lerp(a[i], a[i + 1], u - i);
    }

    private static Curve2d? Build(Candidate c, double u0, double u1, ViewFrame frame, double minLen)
    {
        int n = c.Points.Count;
        bool whole = u0 <= 1e-9 && u1 >= n - 1 - 1e-9;
        if (c.IsCircle)
        {
            double th0 = AngleAt(c, u0), th1 = AngleAt(c, u1);
            return CircleCurve(c, th0, th1, whole && c.Closed, frame);
        }
        var pts = new List<Vec2d> { frame.Project(At(c, u0)) };
        for (int i = (int)Math.Floor(u0) + 1; i < u1 - 1e-12 && i < n; i++) pts.Add(frame.Project(c.Points[i]));
        pts.Add(frame.Project(At(c, u1)));
        var clean = new List<Vec2d> { pts[0] };
        double tiny = minLen * 1e-3;
        foreach (var p in pts.Skip(1)) if (Vec2d.Distance(p, clean[^1]) > tiny) clean.Add(p);
        if (clean.Count < 2) return null;
        if (whole && c.Closed && clean.Count > 3 && clean[0].ApproxEquals(clean[^1], tiny * 10))
        {
            clean.RemoveAt(clean.Count - 1);
            return new PolylineSeg2d(clean, true);
        }
        if (clean.Count == 2) return new LineSeg2d(clean[0], clean[1]);
        return CurveUtil.SimplifyLine(new PolylineSeg2d(clean), Math.Max(minLen * 0.01, 1e-9));
    }

    /// <summary>Exact 2D image of the circle arc between angles th0 and th1: a circle/arc, an elliptical arc, or a line.</summary>
    private static Curve2d CircleCurve(Candidate c, double th0, double th1, bool full, ViewFrame frame)
    {
        var c2 = frame.Project(c.C);
        var u2 = frame.ProjectVector(c.U); var v2 = frame.ProjectVector(c.V);
        // nd = |cos| of the angle between the circle's axis and the view direction: 1 = seen face-on, 0 = edge-on.
        double nd = Math.Abs(Vec3d.Dot(c.N, frame.Toward));
        if (nd > 1 - 1e-9)
        {
            // s = −1 when the circle's (U, V) appear clockwise in the view (axis pointing away), which flips angles.
            double s = Math.Sign(Vec2d.Cross(u2, v2));
            if (full) return new CircleSeg2d(c2, c.R, u2.Angle + s * th0, s < 0);
            return new ArcSeg2d(c2, c.R, u2.Angle + s * th0, s * (th1 - th0));
        }
        if (nd < 1e-9)
        {
            // Seen edge-on: the extreme points of the arc along the projected U axis.
            var dir = u2.Length > 1e-12 ? u2.Normalized() : v2.Normalized();
            double lo = double.MaxValue, hi = double.MinValue;
            int steps = Math.Max(8, (int)Math.Ceiling(Math.Abs(th1 - th0) / MathX.Rad(1)));
            for (int i = 0; i <= steps; i++)
            {
                double th = th0 + (th1 - th0) * i / steps;
                var p = c2 + (u2 * Math.Cos(th) + v2 * Math.Sin(th)) * c.R;
                double s = Vec2d.Dot(p - c2, dir);
                lo = Math.Min(lo, s); hi = Math.Max(hi, s);
            }
            // Include the exact extremes (±R) when the arc passes through them.
            return new LineSeg2d(c2 + dir * lo, c2 + dir * hi);
        }
        {
            // U was chosen ⟂ to the view direction, so u2 is the major axis (length 1) and v2 the minor one.
            double sgn = Math.Sign(Vec2d.Cross(u2, v2));
            double ts = sgn * th0, sweep = sgn * (th1 - th0);
            return new EllipseSeg2d(c2, c.R, c.R * v2.Length, u2.Angle, ts, full ? Math.Sign(sweep) * MathX.TwoPi : sweep);
        }
    }

    // ------------------------------------------------------------------ edges

    private static void CollectEdges(int bi, ShapeMesh m, ViewFrame frame, HlrOptions options, SectionCut? cut, double D, List<Candidate> cands, HlrResult result)
    {
        var toward = frame.Toward;
        Dictionary<int, List<int>>? faceVerts = null;
        Vec3d NormalNear(int face, Vec3d p)
        {
            if (face < 0 || face >= m.Faces.Count) return Vec3d.Zero;
            var f = m.Faces[face];
            if (f.Kind == SurfaceKind.Plane && !f.Direction.IsZero()) return f.Direction.Normalized();
            if (m.Normals.Count != m.Positions.Count) return Vec3d.Zero;
            faceVerts ??= BuildFaceVerts(m);
            if (!faceVerts.TryGetValue(face, out var vs)) return Vec3d.Zero;
            int best = -1; double bd = double.MaxValue;
            foreach (var v in vs) { var d = Vec3d.DistanceSquared(m.Positions[v], p); if (d < bd) { bd = d; best = v; } }
            return best >= 0 ? m.Normals[best].Normalized() : Vec3d.Zero;
        }
        for (int ei = 0; ei < m.Edges.Count; ei++)
        {
            var e = m.Edges[ei];
            if (e.IsSeam || e.Points.Count < 2) continue;
            // Tangent (smooth) edges.
            bool tangent = false;
            if (e.FaceA >= 0 && e.FaceB >= 0 && e.FaceA != e.FaceB)
            {
                var mid = e.Midpoint();
                var na = NormalNear(e.FaceA, mid); var nb = NormalNear(e.FaceB, mid);
                // Faces meeting at less than 8° are treated as smooth, allowing for faceted vertex normals.
                if (!na.IsZero() && !nb.IsZero() && Vec3d.Dot(na, nb) > Math.Cos(MathX.Rad(8))) tangent = true;
            }
            var kind = tangent ? HlrLineKind.Tangent : HlrLineKind.Edge;
            var info = MakeInfo(bi, ei, e, frame, D, out var circle);
            if (info != null) result.Edges.Add(info);
            if (tangent && !options.TangentEdges) continue;
            // An edge seen end-on is a point.
            var b2 = Box2d.Empty; foreach (var p in e.Points) b2.Add(frame.Project(p));
            if (b2.Size.Length < 1e-9 * D) continue;

            List<Candidate> pieces = new();
            if (circle != null)
            {
                // Exact samples of the circle; clipped by the section plane on the angle range.
                var (c, u, v, nrm, r, th0, sweep, closed) = circle.Value;
                int steps = Math.Max(8, (int)Math.Ceiling(Math.Abs(sweep) / MathX.Rad(options.CircleStepDeg)));
                var angles = Enumerable.Range(0, steps + 1).Select(i => th0 + sweep * i / steps).ToArray();
                Vec3d P(double th) => c + (u * Math.Cos(th) + v * Math.Sin(th)) * r;
                if (cut != null)
                {
                    // Keep runs of angles on the kept side (crossings refined on the exact circle).
                    foreach (var run in cut.KeptAngleRuns(P, angles))
                        pieces.Add(new Candidate { Kind = kind, Body = bi, Edge = ei, IsCircle = true, C = c, U = u, V = v, N = nrm, R = r, Angles = run.ToArray(), Points = run.Select(P).ToList() });
                }
                else pieces.Add(new Candidate { Kind = kind, Body = bi, Edge = ei, IsCircle = true, C = c, U = u, V = v, N = nrm, R = r, Angles = angles, Points = angles.Select(P).ToList(), Closed = closed });
            }
            else
            {
                var pts = e.Points;
                bool closed = pts.Count > 3 && pts[0].ApproxEquals(pts[^1], 1e-9 * D);
                if (cut != null)
                {
                    foreach (var run in cut.KeptRuns(pts))
                        pieces.Add(new Candidate { Kind = kind, Body = bi, Edge = ei, Points = run });
                }
                else pieces.Add(new Candidate { Kind = kind, Body = bi, Edge = ei, Points = new List<Vec3d>(pts), Closed = closed });
            }
            cands.AddRange(pieces);
        }
    }

    private static Dictionary<int, List<int>> BuildFaceVerts(ShapeMesh m)
    {
        var d = new Dictionary<int, HashSet<int>>();
        for (int t = 0; t < m.TriangleCount; t++)
        {
            int f = t < m.TriangleFace.Count ? m.TriangleFace[t] : -1;
            if (f < 0) continue;
            if (!d.TryGetValue(f, out var s)) d[f] = s = new HashSet<int>();
            s.Add(m.Indices[3 * t]); s.Add(m.Indices[3 * t + 1]); s.Add(m.Indices[3 * t + 2]);
        }
        return d.ToDictionary(kv => kv.Key, kv => kv.Value.ToList());
    }

    /// <summary>Reference info for an edge; detects exact circles (points within tolerance of centre/axis/radius).</summary>
    private static HlrEdgeInfo? MakeInfo(int bi, int ei, MeshEdge e, ViewFrame frame, double D,
        out (Vec3d C, Vec3d U, Vec3d V, Vec3d N, double R, double Th0, double Sweep, bool Closed)? circle)
    {
        circle = null;
        var pts = e.Points;
        bool closed = pts.Count > 3 && pts[0].ApproxEquals(pts[^1], 1e-9 * Math.Max(D, 1));
        if (e.Kind == CurveKind.Circle && e.Radius > 0 && !e.Direction.IsZero())
        {
            var n = e.Direction.Normalized(); var c = e.Origin; var r = e.Radius;
            // Exact metadata must agree with the polyline (guards stale hints).
            bool ok = true;
            foreach (var p in pts)
            {
                var w = p - c; double h = Vec3d.Dot(w, n);
                var radial = (w - n * h).Length;
                if (Math.Abs(h) > 1e-3 * r + 1e-6 * D || Math.Abs(radial - r) > 2e-3 * r + 1e-6 * D) { ok = false; break; }
            }
            if (ok)
            {
                // U = axis × view direction lies in the circle's plane and perpendicular to the line of sight, so it
                // projects at full length: the major axis of the ellipse the circle appears as (see CircleCurve).
                var cr = Vec3d.Cross(n, frame.Toward);
                Vec3d u = cr.Length > 1e-9 ? cr.Normalized() : (pts[0] - c - n * Vec3d.Dot(pts[0] - c, n)).Normalized();
                if (u.IsZero()) u = n.AnyPerpendicular();
                var v = Vec3d.Cross(n, u);
                double Ang(Vec3d p) { var w = p - c; return Math.Atan2(Vec3d.Dot(w, v), Vec3d.Dot(w, u)); }
                // Sweep = sum of the signed angle steps between consecutive points (unwrapped, so it can pass ±π).
                double th0 = Ang(pts[0]), acc = 0, prev = th0;
                for (int i = 1; i < pts.Count; i++)
                {
                    double a = Ang(pts[i]);
                    double d = MathX.WrapAngleSigned(a - prev);
                    acc += d; prev = a;
                }
                double sweep = closed ? (acc >= 0 ? MathX.TwoPi : -MathX.TwoPi) : acc;
                if (Math.Abs(sweep) > 1e-9)
                {
                    circle = (c, u, v, n, r, th0, sweep, closed);
                    bool trueCircle = Math.Abs(Vec3d.Dot(n, frame.Toward)) > 1 - 1e-6;
                    return new HlrEdgeInfo
                    {
                        Body = bi, Edge = ei, Kind = CurveKind.Circle, Start3 = pts[0], End3 = pts[^1], Start = frame.Project(pts[0]), End = frame.Project(pts[^1]),
                        Closed = closed, Center3 = c, Axis3 = n, Radius = r, Center = frame.Project(c), TrueCircle = trueCircle, Sweep = Math.Abs(sweep),
                    };
                }
            }
        }
        return new HlrEdgeInfo
        {
            Body = bi, Edge = ei, Kind = e.Kind == CurveKind.Circle ? CurveKind.Polyline : e.Kind, Start3 = pts[0], End3 = pts[^1],
            Start = frame.Project(pts[0]), End = frame.Project(pts[^1]), Closed = closed,
        };
    }

    // ------------------------------------------------------------------ silhouettes

    private static void CollectSilhouettes(int bi, ShapeMesh m, ViewFrame frame, double D, List<Candidate> cands, HlrResult result)
    {
        if (m.Normals.Count != m.Positions.Count) return;
        var toward = frame.Toward;
        var pos = m.Positions; var nrm = m.Normals; var idx = m.Indices;
        // f = n·toward per vertex: positive where the surface faces the viewer. The contour (silhouette) of a curved
        // face is where f changes sign; on each triangle that straddles it, a segment joins the two zero crossings.
        var f = new double[pos.Count];
        for (int i = 0; i < pos.Count; i++) f[i] = Vec3d.Dot(nrm[i], toward);
        // Segment list per face, endpoints keyed by the mesh edge they lie on.
        var segs = new List<(int Face, long KA, long KB, Vec3d A, Vec3d B)>();
        // Undirected mesh edge as one 64-bit key: smaller vertex index in the high 32 bits, larger in the low 32.
        static long Key(int a, int b) => a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;
        for (int t = 0; t < m.TriangleCount; t++)
        {
            int face = t < m.TriangleFace.Count ? m.TriangleFace[t] : -1;
            if (face < 0 || face >= m.Faces.Count) continue;
            var mf = m.Faces[face];
            // Planes have no contour, and a cylinder seen along its axis shows only its circular edges.
            if (mf.Kind == SurfaceKind.Plane) continue;
            if (mf.Kind is SurfaceKind.Cylinder && !mf.Direction.IsZero() && Math.Abs(Vec3d.Dot(mf.Direction.Normalized(), toward)) > 1 - 1e-6) continue;
            int i0 = idx[3 * t], i1 = idx[3 * t + 1], i2 = idx[3 * t + 2];
            double f0 = f[i0], f1 = f[i1], f2 = f[i2];
            if (Math.Abs(f0) < 1e-9 && Math.Abs(f1) < 1e-9 && Math.Abs(f2) < 1e-9) continue;
            // Values within rounding noise of zero count as back-facing on every triangle, so a contour lying exactly on a
            // periodic seam (whose duplicated vertices give ±1e-16) is found once.
            const double zero = 1e-12;
            bool s0 = f0 > zero, s1 = f1 > zero, s2 = f2 > zero;
            if (s0 == s1 && s1 == s2) continue;
            var xs = new List<(long K, Vec3d P)>(2);
            void Cross(int a, int b, double fa, double fb, bool sa, bool sb)
            {
                if (sa == sb) return;
                double tt = MathX.Clamp((fa - zero) / (fa - fb), 0, 1);
                xs.Add((Key(a, b), Vec3d.Lerp(pos[a], pos[b], tt)));
            }
            Cross(i0, i1, f0, f1, s0, s1); Cross(i1, i2, f1, f2, s1, s2); Cross(i2, i0, f2, f0, s2, s0);
            if (xs.Count != 2) continue;
            var pa = Snap(mf, xs[0].P, toward); var pb = Snap(mf, xs[1].P, toward);
            if (Vec3d.Distance(pa, pb) < 1e-12 * D) continue;
            segs.Add((face, xs[0].K, xs[1].K, pa, pb));
        }
        // Chain segments that share mesh-edge keys within the same face.
        var byKey = new Dictionary<(int, long), List<int>>(FaceEdge.Instance);
        for (int i = 0; i < segs.Count; i++)
        {
            var s = segs[i];
            Add(byKey, (s.Face, s.KA), i); Add(byKey, (s.Face, s.KB), i);
        }
        var used = new bool[segs.Count];
        for (int i = 0; i < segs.Count; i++)
        {
            if (used[i]) continue;
            used[i] = true;
            var s = segs[i];
            var chain = new LinkedList<Vec3d>(); chain.AddLast(s.A); chain.AddLast(s.B);
            // Extend forward from KB and backward from KA.
            long keyEnd = s.KB, keyStart = s.KA;
            Extend(ref keyEnd, p => chain.AddLast(p));
            Extend(ref keyStart, p => chain.AddFirst(p));
            void Extend(ref long key, Action<Vec3d> add)
            {
                while (true)
                {
                    if (!byKey.TryGetValue((s.Face, key), out var list)) return;
                    int next = -1;
                    foreach (var j in list) if (!used[j]) { next = j; break; }
                    if (next < 0) return;
                    used[next] = true;
                    var q = segs[next];
                    if (q.KA == key) { add(q.B); key = q.KB; }
                    else { add(q.A); key = q.KA; }
                }
            }
            var pts = chain.ToList();
            var mf = m.Faces[s.Face];
            cands.Add(new Candidate { Kind = HlrLineKind.Silhouette, Body = bi, Face = s.Face, Points = pts });
            if (mf.Kind == SurfaceKind.Cylinder && !mf.Direction.IsZero() && pts.Count >= 2)
            {
                var axis = mf.Direction.Normalized();
                var side = Vec3d.Cross(axis, toward);
                if (side.Length > 1e-9)
                {
                    side = side.Normalized();
                    int sgn = Vec3d.Dot(pts[0] - mf.Origin, side) >= 0 ? 1 : -1;
                    var proj = pts.Select(frame.Project).ToList();
                    var dir2 = frame.ProjectVector(axis).Normalized();
                    var ordered = proj.OrderBy(p => Vec2d.Dot(p, dir2)).ToList();
                    result.Silhouettes.Add(new HlrSilhouetteInfo { Body = bi, Face = s.Face, Side = sgn, Start = ordered[0], End = ordered[^1] });
                }
            }
        }
    }

    /// <summary>
    /// How (face, mesh edge) pairs are told apart in a table: the edge's two corner numbers packed in one key are
    /// spread first (see <see cref="LongComparer"/>), with the face's number stirred in.
    /// </summary>
    private sealed class FaceEdge : IEqualityComparer<(int, long)>
    {
        public static readonly FaceEdge Instance = new();
        public bool Equals((int, long) x, (int, long) y) => x.Item1 == y.Item1 && x.Item2 == y.Item2;
        public int GetHashCode((int, long) k) => LongComparer.Instance.GetHashCode(k.Item2 ^ (k.Item1 * 0x2545F4914F6CDD1DL));
    }

    private static void Add(Dictionary<(int, long), List<int>> d, (int, long) k, int v)
    {
        if (!d.TryGetValue(k, out var l)) d[k] = l = new List<int>(2);
        l.Add(v);
    }

    /// <summary>Moves a contour point onto the exact silhouette of a cylinder or sphere.</summary>
    private static Vec3d Snap(MeshFace f, Vec3d p, Vec3d toward)
    {
        if (f.Radius <= 0) return p;
        if (f.Kind == SurfaceKind.Cylinder && !f.Direction.IsZero())
        {
            // A cylinder's silhouette lines run along the axis at ±R in the direction s = axis × view, the two places
            // where the surface normal is perpendicular to the line of sight.
            var a = f.Direction.Normalized();
            var s = Vec3d.Cross(a, toward);
            if (s.Length < 1e-9) return p;
            s = s.Normalized();
            var w = p - f.Origin;
            double h = Vec3d.Dot(w, a);
            double side = Vec3d.Dot(w, s) >= 0 ? 1 : -1;
            return f.Origin + a * h + s * (side * f.Radius);
        }
        // A sphere's silhouette is the great circle perpendicular to the view: drop the depth part and push out to R.
        if (f.Kind == SurfaceKind.Sphere)
        {
            var w = p - f.Origin;
            w -= toward * Vec3d.Dot(w, toward);
            if (w.Length < 1e-12) return p;
            return f.Origin + w.Normalized() * f.Radius;
        }
        return p;
    }

    // ------------------------------------------------------------------ centre lines

    private static void CollectAxes(List<ShapeMesh> full, List<ShapeMesh> kept, ViewFrame frame, double D, bool section, HlrResult result)
    {
        var toward = frame.Toward;
        // Group cylinder faces by axis line and radius across faces of a body (split cylinders).
        for (int bi = 0; bi < full.Count; bi++)
        {
            var m = full[bi];
            var groups = new List<(Vec3d O, Vec3d A, double R, List<int> Faces)>();
            for (int fi = 0; fi < m.Faces.Count; fi++)
            {
                var f = m.Faces[fi];
                if (f.Kind != SurfaceKind.Cylinder || f.Radius <= 0 || f.Direction.IsZero()) continue;
                var a = f.Direction.Normalized();
                if (Math.Abs(Vec3d.Dot(a, toward)) > 1e-6) continue;
                // Canonical axis point: closest to the world origin.
                var o = f.Origin - a * Vec3d.Dot(f.Origin, a);
                double tol = 1e-6 * D + 1e-4 * f.Radius;
                int gi = groups.FindIndex(g => Math.Abs(Math.Abs(Vec3d.Dot(g.A, a)) - 1) < 1e-9 && Vec3d.Distance(g.O, o) < tol && Math.Abs(g.R - f.Radius) < tol);
                if (gi < 0) groups.Add((o, a, f.Radius, new List<int> { fi }));
                else groups[gi].Faces.Add(fi);
            }
            if (groups.Count == 0) continue;
            var faceVertsFull = BuildFaceVerts(m);
            var faceVertsKept = ReferenceEquals(kept[bi], m) ? faceVertsFull : BuildFaceVerts(kept[bi]);
            foreach (var (o, a, r, faces) in groups)
            {
                // Angular coverage of the (unclipped) faces in 10° bins.
                var u = a.AnyPerpendicular(); var v = Vec3d.Cross(a, u);
                var bins = new bool[36];
                foreach (var fi in faces)
                    if (faceVertsFull.TryGetValue(fi, out var vs))
                        foreach (var vi in vs)
                        {
                            var w = m.Positions[vi] - o;
                            double ang = MathX.WrapAngle(Math.Atan2(Vec3d.Dot(w, v), Vec3d.Dot(w, u)));
                            bins[Math.Min(35, (int)(ang / MathX.Rad(10)))] = true;
                        }
                // At least 30 of 36 bins (300° or more) counts as a full hole or boss that gets a centre line; partial
                // cylinders such as fillets do not.
                if (bins.Count(b => b) < 30) continue;
                double lo = double.MaxValue, hi = double.MinValue;
                var km = kept[bi];
                foreach (var fi in faces)
                    if (faceVertsKept.TryGetValue(fi, out var vs))
                        foreach (var vi in vs)
                        {
                            double s = Vec3d.Dot(km.Positions[vi] - o, a);
                            lo = Math.Min(lo, s); hi = Math.Max(hi, s);
                        }
                if (!(hi > lo)) continue;
                result.Axes.Add(new HlrAxis(frame.Project(o + a * lo), frame.Project(o + a * hi), bi, faces[0], r) { Faces = faces.ToList() });
            }
        }
    }

    // ------------------------------------------------------------------ spatial index of triangles

    // Uniform 2D grid over the projected triangles, stored compactly: _items lists triangle indices cell by cell and
    // cell c's entries are _items[_start[c] .. _start[c + 1]). Built in two passes (count per cell, then fill), like a
    // counting sort. Cells are sized for about two triangles each, at most 512 x 512 cells.
    private sealed class TriGrid
    {
        public readonly Tri[] Tris;
        private readonly int _nx, _ny;
        private readonly double _x0, _y0;
        public readonly double Cell;
        private readonly int[] _start, _items;

        public TriGrid(List<Tri> tris, Box2d box)
        {
            Tris = tris.ToArray();
            if (box.IsEmpty) { _nx = _ny = 1; Cell = 1; _x0 = _y0 = 0; _start = new int[2]; _items = Array.Empty<int>(); return; }
            double w = Math.Max(box.Max.X - box.Min.X, 1e-9), h = Math.Max(box.Max.Y - box.Min.Y, 1e-9);
            double target = Math.Clamp(Tris.Length / 2.0, 1, 512 * 512);
            Cell = Math.Max(Math.Sqrt(w * h / target), Math.Max(w, h) / 512);
            _nx = Math.Clamp((int)Math.Ceiling(w / Cell), 1, 512); _ny = Math.Clamp((int)Math.Ceiling(h / Cell), 1, 512);
            _x0 = box.Min.X; _y0 = box.Min.Y;
            var counts = new int[_nx * _ny + 1];
            for (int pass = 0; pass < 2; pass++)
            {
                if (pass == 1)
                {
                    for (int i = 1; i < counts.Length; i++) counts[i] += counts[i - 1];
                    _start = new int[counts.Length];
                    Array.Copy(counts, _start, counts.Length);
                    _items = new int[counts[^1]];
                    // counts[c] is now the start of cell c: it serves as that cell's write cursor.
                }
                for (int t = 0; t < Tris.Length; t++)
                {
                    ref readonly var tr = ref Tris[t];
                    int cx0 = Cx(tr.MinX), cx1 = Cx(tr.MaxX), cy0 = Cy(tr.MinY), cy1 = Cy(tr.MaxY);
                    for (int cy = cy0; cy <= cy1; cy++)
                        for (int cx = cx0; cx <= cx1; cx++)
                        {
                            int c = cy * _nx + cx;
                            if (pass == 0) counts[c + 1]++;
                            else _items![counts[c]++] = t;
                        }
                }
            }
            _start ??= new int[2];
            _items ??= Array.Empty<int>();
        }

        private int Cx(double x) => Math.Clamp((int)((x - _x0) / Cell), 0, _nx - 1);
        private int Cy(double y) => Math.Clamp((int)((y - _y0) / Cell), 0, _ny - 1);

        public void Query(double minX, double minY, double maxX, double maxY, Action<int> visit)
        {
            if (Tris.Length == 0) return;
            int cx0 = Cx(minX), cx1 = Cx(maxX), cy0 = Cy(minY), cy1 = Cy(maxY);
            for (int cy = cy0; cy <= cy1; cy++)
                for (int cx = cx0; cx <= cx1; cx++)
                {
                    int c = cy * _nx + cx;
                    for (int k = _start[c]; k < _start[c + 1]; k++)
                    {
                        int t = _items[k];
                        ref readonly var tr = ref Tris[t];
                        if (tr.MaxX < minX || tr.MinX > maxX || tr.MaxY < minY || tr.MinY > maxY) continue;
                        visit(t);
                    }
                }
        }
    }

    // ------------------------------------------------------------------ coverage (precedence and de-duplication)

    /// <summary>Accepted curves as flattened segments in a grid; reports which parts of a new curve lie on them.</summary>
    private sealed class Coverage
    {
        private readonly Dictionary<long, List<(Vec2d A, Vec2d B)>> _cells = new(LongComparer.Instance);
        private readonly double _cell;
        private readonly double _tol;
        private readonly double _D;

        public Coverage(Box2d box, double D, double tol)
        {
            _D = D; _tol = tol;
            _cell = Math.Max(D / 128, tol * 8);
        }

        /// <summary>A coverage that starts with the segments of <paramref name="o"/> (hidden pieces test against visible ones).</summary>
        public Coverage(Coverage o)
        {
            _D = o._D; _tol = o._tol; _cell = o._cell;
            foreach (var (k, l) in o._cells) _cells[k] = new List<(Vec2d, Vec2d)>(l);
        }

        private long Key(int x, int y) => ((long)x << 32) ^ (uint)y;
        private (int, int) CellOf(Vec2d p) => ((int)Math.Floor(p.X / _cell), (int)Math.Floor(p.Y / _cell));

        private void AddSegment(Vec2d a, Vec2d b)
        {
            var (x0, y0) = CellOf(new Vec2d(Math.Min(a.X, b.X) - _tol, Math.Min(a.Y, b.Y) - _tol));
            var (x1, y1) = CellOf(new Vec2d(Math.Max(a.X, b.X) + _tol, Math.Max(a.Y, b.Y) + _tol));
            if ((long)(x1 - x0 + 1) * (y1 - y0 + 1) > 4096)
            {
                // Long diagonal segment: split it.
                var mid = (a + b) * 0.5;
                AddSegment(a, mid); AddSegment(mid, b);
                return;
            }
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                {
                    var k = Key(x, y);
                    if (!_cells.TryGetValue(k, out var l)) _cells[k] = l = new List<(Vec2d, Vec2d)>();
                    l.Add((a, b));
                }
        }

        private void AddCurve(Curve2d c)
        {
            var s = CurveUtil.Sample(c, _tol * 0.25);
            for (int i = 1; i < s.Count; i++) AddSegment(s[i - 1].P, s[i].P);
        }

        /// <summary>True when point <paramref name="p"/> with tangent <paramref name="dir"/> lies on an accepted segment.</summary>
        private bool Covered(Vec2d p, Vec2d dir)
        {
            var (x, y) = CellOf(p);
            if (!_cells.TryGetValue(Key(x, y), out var list)) return false;
            foreach (var (a, b) in list)
            {
                var ab = b - a; double l2 = Vec2d.Dot(ab, ab);
                double t = l2 > 0 ? MathX.Clamp(Vec2d.Dot(p - a, ab) / l2, 0, 1) : 0;
                if (Vec2d.Distance(a + ab * t, p) > _tol) continue;
                // Must also run the same way (sine of the angle under 0.08, about 4.6°), so a line merely crossing an
                // accepted one is not swallowed at the crossing point.
                if (l2 > 0 && !dir.IsZeroLength() && Math.Abs(Vec2d.Cross(ab / Math.Sqrt(l2), dir)) > 0.08) continue;
                return true;
            }
            return false;
        }

        /// <summary>Exactly covered parameter intervals of a line: accepted segments collinear with it within tolerance.</summary>
        private List<(double A, double B)> LineCover(LineSeg2d l)
        {
            var iv = new List<(double, double)>();
            var d = l.B - l.A; double len = d.Length;
            if (len <= 0) return iv;
            var u = d / len;
            var (x0, y0) = CellOf(new Vec2d(Math.Min(l.A.X, l.B.X) - _tol, Math.Min(l.A.Y, l.B.Y) - _tol));
            var (x1, y1) = CellOf(new Vec2d(Math.Max(l.A.X, l.B.X) + _tol, Math.Max(l.A.Y, l.B.Y) + _tol));
            var seen = new HashSet<(Vec2d, Vec2d)>();
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                {
                    if (!_cells.TryGetValue(Key(x, y), out var list)) continue;
                    foreach (var (a, b) in list)
                    {
                        if (!seen.Add((a, b))) continue;
                        if (Math.Abs(Vec2d.Cross(u, a - l.A)) > _tol || Math.Abs(Vec2d.Cross(u, b - l.A)) > _tol) continue;
                        double ta = Vec2d.Dot(a - l.A, u) / len, tb = Vec2d.Dot(b - l.A, u) / len;
                        if (ta > tb) (ta, tb) = (tb, ta);
                        if (tb <= 0 || ta >= 1) continue;
                        iv.Add((Math.Max(0, ta), Math.Min(1, tb)));
                    }
                }
            return Merge(iv, 1e-12);
        }

        /// <summary>Adds the uncovered parts of <paramref name="c"/> and returns them as curves.</summary>
        public List<HlrCurve> AddUncovered(HlrCurve c, double minLen)
        {
            var output = new List<HlrCurve>();
            var curve = c.Curve;
            double len = CurveUtil.Length(curve);
            if (len < minLen) return output;
            if (curve is LineSeg2d line)
            {
                foreach (var (a, b) in Complement(LineCover(line), 0, 1))
                {
                    if ((b - a) * len < minLen) continue;
                    var piece = a <= 0 && b >= 1 ? line : (LineSeg2d)CurveUtil.Sub(line, a, b);
                    AddSegment(piece.A, piece.B);
                    output.Add(new HlrCurve { Curve = piece, Visible = c.Visible, Kind = c.Kind, Body = c.Body, Edge = c.Edge, Face = c.Face });
                }
                return output;
            }
            // Curves: test sample points about every 2·tol (4 to 4000 of them) and keep the runs that are not covered.
            int n = Math.Clamp((int)Math.Ceiling(len / (_tol * 2)), 4, 4000);
            if (curve is not LineSeg2d) n = Math.Max(n, Math.Min(4000, CurveUtil.Sample(curve, _tol).Count * 2));
            var covered = new bool[n];
            for (int i = 0; i < n; i++)
            {
                double t = (i + 0.5) / n;
                covered[i] = Covered(curve.PointAt(t), curve.DerivativeAt(t).Normalized());
            }
            int k = 0;
            while (k < n)
            {
                if (covered[k]) { k++; continue; }
                int j = k;
                while (j < n && !covered[j]) j++;
                double t0 = k / (double)n, t1 = j / (double)n;
                var piece = k == 0 && j == n ? curve : CurveUtil.Sub(curve, t0, t1);
                if (CurveUtil.Length(piece) >= minLen)
                {
                    AddCurve(piece);
                    output.Add(new HlrCurve { Curve = piece, Visible = c.Visible, Kind = c.Kind, Body = c.Body, Edge = c.Edge, Face = c.Face });
                }
                k = j;
            }
            return output;
        }
    }

    private static bool IsZeroLength(this Vec2d v) => v.X == 0 && v.Y == 0;
}
