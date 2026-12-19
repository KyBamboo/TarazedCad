using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace TarazedCad.Drafting;

/// <summary>A cut face of a section: closed loops (world coordinates, even-odd) lying on <see cref="Plane"/>.</summary>
public sealed record SectionFace(Plane3d Plane, List<List<Vec3d>> Loops);

/// <summary>
/// The region of space a section removes (the material between the viewer and the cutting surface) and how meshes and
/// edges are cut by it. <see cref="PlaneCut"/> is a full section; <see cref="SteppedCut"/> an offset or half section
/// (a cutting surface made of parallel planes joined by jogs along the line of sight, "uncut" steps leaving the
/// exterior); <see cref="BrokenOutCut"/> removes material inside a closed boundary down to a depth.
/// </summary>
public abstract class SectionCut
{
    /// <summary>True where material is cut away.</summary>
    public abstract bool Removes(Vec3d p);

    /// <summary>
    /// Adds the parameters t ∈ (0, 1) where segment a→b may cross between kept and removed space; between consecutive
    /// parameters the state is constant.
    /// </summary>
    public abstract void Splits(Vec3d a, Vec3d b, List<double> into);

    /// <summary>The kept part of a world mesh: triangles split where they cross, normals interpolated, face ids kept (edges dropped).</summary>
    public abstract ShapeMesh Clip(ShapeMesh m);

    /// <summary>Cut faces of a closed world mesh (the hatched areas).</summary>
    public abstract List<SectionFace> Faces(ShapeMesh m);

    /// <summary>
    /// True when a straight piece a–b (view-plane coordinates) of a cut-face outline is not drawn: where an offset section
    /// changes planes inside material, where a half section meets its unsectioned half, along a broken-out boundary
    /// (drawn as a break line instead). <paramref name="inMaterial"/> tells whether a view-plane point lies on a cut face.
    /// </summary>
    public virtual bool HidesOutline(Vec2d a, Vec2d b, ViewFrame frame, Func<Vec2d, bool> inMaterial, double tol) => false;

    /// <summary>Thin break lines (view-plane polylines): broken-out boundaries where they pass over removed material.</summary>
    public virtual List<List<Vec2d>> BreakLines(IReadOnlyList<ShapeMesh> meshes, ViewFrame frame) => new();

    /// <summary>Text identifying the cut (view caches).</summary>
    public abstract string Key { get; }

    /// <summary>Kept runs of a polyline (world points), split exactly where it crosses the cut.</summary>
    public List<List<Vec3d>> KeptRuns(IReadOnlyList<Vec3d> pts)
    {
        var runs = new List<List<Vec3d>>();
        var cur = new List<Vec3d>();
        void Flush() { if (cur.Count >= 2) runs.Add(cur); cur = new List<Vec3d>(); }
        var ts = new List<double>();
        for (int i = 1; i < pts.Count; i++)
        {
            var a = pts[i - 1]; var b = pts[i];
            // Split this segment at every possible crossing, then keep or drop each sub-piece by testing its midpoint.
            ts.Clear();
            Splits(a, b, ts);
            ts.RemoveAll(t => !(t > 1e-12 && t < 1 - 1e-12));
            ts.Sort();
            ts.Insert(0, 0); ts.Add(1);
            for (int k = 0; k + 1 < ts.Count; k++)
            {
                double t0 = ts[k], t1 = ts[k + 1];
                if (t1 - t0 < 1e-12) continue;
                var p0 = t0 == 0 ? a : Vec3d.Lerp(a, b, t0);
                var p1 = t1 == 1 ? b : Vec3d.Lerp(a, b, t1);
                if (Removes(Vec3d.Lerp(a, b, 0.5 * (t0 + t1)))) { Flush(); continue; }
                if (cur.Count == 0 || !cur[^1].ApproxEquals(p0, 1e-12)) { Flush(); cur.Add(p0); }
                cur.Add(p1);
            }
        }
        Flush();
        return runs;
    }

    /// <summary>
    /// Kept angle runs of an exact circle sampled at <paramref name="angles"/>: transitions are found on the chords and
    /// refined by bisection on the circle itself.
    /// </summary>
    public List<List<double>> KeptAngleRuns(Func<double, Vec3d> point, IReadOnlyList<double> angles)
    {
        // Fine parameter list: the samples plus the chord crossings mapped to angles.
        var th = new List<double>();
        var ts = new List<double>();
        for (int i = 0; i < angles.Count; i++)
        {
            th.Add(angles[i]);
            if (i + 1 == angles.Count) break;
            ts.Clear();
            Splits(point(angles[i]), point(angles[i + 1]), ts);
            ts.Sort();
            foreach (var t in ts) if (t > 1e-12 && t < 1 - 1e-12) th.Add(angles[i] + (angles[i + 1] - angles[i]) * t);
        }
        // Drop zero-length intervals, then classify each interval by its midpoint.
        var a = new List<double> { th[0] };
        foreach (var x in th.Skip(1)) if (Math.Abs(x - a[^1]) > 1e-13) a.Add(x);
        int n = a.Count - 1;
        var runs = new List<List<double>>();
        if (n < 1) return runs;
        var mid = new double[n]; var kept = new bool[n];
        for (int i = 0; i < n; i++) { mid[i] = 0.5 * (a[i] + a[i + 1]); kept[i] = !Removes(point(mid[i])); }
        // A transition lies between the midpoints of two neighbouring intervals of different state.
        double Transition(int i)
        {
            double lo = mid[i], hi = mid[i + 1];
            bool s = kept[i];
            // 48 halvings shrink the bracket by 2^48 (about 3e14), i.e. to round-off level for angles of a few radians.
            for (int k = 0; k < 48; k++) { double m = 0.5 * (lo + hi); if (!Removes(point(m)) == s) lo = m; else hi = m; }
            return 0.5 * (lo + hi);
        }
        for (int i = 0; i < n; i++)
        {
            if (!kept[i] || (i > 0 && kept[i - 1])) continue;
            int j = i;
            while (j + 1 < n && kept[j + 1]) j++;
            var run = new List<double> { i == 0 ? a[0] : Transition(i - 1) };
            for (int k = i + 1; k <= j; k++) run.Add(a[k]);
            run.Add(j == n - 1 ? a[n] : Transition(j));
            if (run.Count >= 2 && Math.Abs(run[^1] - run[0]) > 1e-13) runs.Add(run);
        }
        return runs;
    }

    // ------------------------------------------------------------------ shared helpers

    /// <summary>Concatenates mesh pieces that share the original's face table (face ids are not renumbered).</summary>
    protected static ShapeMesh Merge(ShapeMesh original, IEnumerable<ShapeMesh> pieces)
    {
        var r = new ShapeMesh { Faces = original.Faces };
        bool normals = true;
        var list = pieces.ToList();
        foreach (var p in list) if (p.Normals.Count != p.Positions.Count) normals = false;
        foreach (var p in list)
        {
            int b = r.Positions.Count;
            r.Positions.AddRange(p.Positions);
            if (normals) r.Normals.AddRange(p.Normals);
            foreach (var i in p.Indices) r.Indices.Add(i + b);
            for (int t = 0; t < p.TriangleCount; t++) r.TriangleFace.Add(t < p.TriangleFace.Count ? p.TriangleFace[t] : -1);
        }
        return r;
    }

    /// <summary>Even-odd loops → regions (outer boundaries with their direct holes).</summary>
    protected static List<Region2d> Regions(IReadOnlyList<List<Vec2d>> loops, double minSeg)
    {
        // Drop near-duplicate points (closer than minSeg), a repeated closing point and loops with no real area, then
        // nest the loops by containment as MeshSection.Cap does: even depth = outer boundary, odd = hole.
        var polys = new List<List<Vec2d>>();
        foreach (var l in loops)
        {
            var clean = new List<Vec2d>();
            foreach (var p in l) if (clean.Count == 0 || Vec2d.Distance(clean[^1], p) > minSeg) clean.Add(p);
            while (clean.Count > 2 && Vec2d.Distance(clean[0], clean[^1]) <= minSeg) clean.RemoveAt(clean.Count - 1);
            if (clean.Count >= 3 && Math.Abs(Polygon2d.SignedArea(clean)) > minSeg * minSeg) polys.Add(clean);
        }
        int n = polys.Count;
        var area = polys.Select(p => Math.Abs(Polygon2d.SignedArea(p))).ToArray();
        var depth = new int[n]; var parent = Enumerable.Repeat(-1, n).ToArray();
        for (int i = 0; i < n; i++)
        {
            var probe = Probe(polys[i]);
            for (int j = 0; j < n; j++)
            {
                if (i == j || area[j] <= area[i] || !Polygon2d.Contains(polys[j], probe)) continue;
                depth[i]++;
                if (parent[i] < 0 || area[j] < area[parent[i]]) parent[i] = j;
            }
        }
        static Loop2d L(List<Vec2d> p) => new(Enumerable.Range(0, p.Count).Select(k => (Curve2d)new LineSeg2d(p[k], p[(k + 1) % p.Count])).ToList());
        var regions = new List<Region2d>();
        for (int i = 0; i < n; i++)
        {
            if (depth[i] % 2 != 0) continue;
            var holes = Enumerable.Range(0, n).Where(j => parent[j] == i && depth[j] == depth[i] + 1).Select(j => L(polys[j])).ToList();
            regions.Add(new Region2d(L(polys[i]), holes).Normalized());
        }
        return regions;
    }

    private static Vec2d Probe(List<Vec2d> poly)
    {
        var a = poly[0]; var b = poly[1];
        var mid = (a + b) * 0.5; var d = b - a;
        double len = Math.Max(d.Length, 1e-300);
        var left = new Vec2d(-d.Y / len, d.X / len);
        var p = mid + left * (Polygon2d.SignedArea(poly) > 0 ? 1 : -1) * Math.Max(1e-9, len * 1e-4);
        return Polygon2d.Contains(poly, p) ? p : mid;
    }

    /// <summary>Regions → even-odd loops.</summary>
    protected static List<List<Vec2d>> Loops(IEnumerable<Region2d> regions)
    {
        var r = new List<List<Vec2d>>();
        foreach (var g in regions)
        {
            var o = g.Outer.ToPolygon(1e-4);
            if (o.Count >= 3) r.Add(o);
            foreach (var h in g.Holes) { var hp = h.ToPolygon(1e-4); if (hp.Count >= 3) r.Add(hp); }
        }
        return r;
    }

    protected static double Diagonal(ShapeMesh m) { var b = m.Bounds(); return b.IsEmpty ? 1 : Math.Max(b.Diagonal, 1e-6); }
}

/// <summary>Full section: everything on the normal's side of one plane is removed.</summary>
public sealed class PlaneCut : SectionCut
{
    public PlaneCut(Plane3d plane) { Plane = plane; }
    public Plane3d Plane { get; }

    public override bool Removes(Vec3d p) => Plane.SignedDistance(p) > 0;

    public override void Splits(Vec3d a, Vec3d b, List<double> into)
    {
        double da = Plane.SignedDistance(a), db = Plane.SignedDistance(b);
        if ((da > 0) != (db > 0)) into.Add(da / (da - db));
    }

    public override ShapeMesh Clip(ShapeMesh m) => MeshSection.Clip(m, Plane);

    public override List<SectionFace> Faces(ShapeMesh m)
    {
        var loops = MeshSection.Slice(m, Mat4d.Identity, Plane);
        return loops.Count == 0 ? new() : new() { new SectionFace(Plane, loops) };
    }

    public override string Key => FormattableString.Invariant($"plane:{Plane.Normal.X:R},{Plane.Normal.Y:R},{Plane.Normal.Z:R}:{Plane.D:R}");
}

/// <summary>One step of a <see cref="SteppedCut"/>: for <c>S0 ≤ s &lt; S1</c>, material with <c>h &gt; H</c> is removed (H = +∞: nothing).</summary>
public readonly record struct CutStep(double S0, double S1, double H)
{
    public bool Cuts => double.IsFinite(H);
}

/// <summary>
/// Offset and half sections. Coordinates: s = p·<see cref="Along"/> (along the cutting line) and h = p·<see cref="Normal"/>
/// (toward the removed side, i.e. the viewer). The steps partition s; each removes h &gt; H, so the cutting surface is
/// a set of parallel planes joined by jogs perpendicular to the line (seen edge-on in the section view). A step with
/// H = +∞ keeps its material: the unsectioned half of a half section.
/// </summary>
public sealed class SteppedCut : SectionCut
{
    public SteppedCut(Vec3d along, Vec3d normal, IReadOnlyList<CutStep> steps)
    {
        Along = along.Normalized(); Normal = normal.Normalized();
        Steps = steps.OrderBy(s => s.S0).ToList();
    }

    public Vec3d Along { get; }
    public Vec3d Normal { get; }
    public IReadOnlyList<CutStep> Steps { get; }

    private int StepAt(double s)
    {
        for (int i = 0; i < Steps.Count; i++) if (s < Steps[i].S1) return i;
        return Steps.Count - 1;
    }

    public override bool Removes(Vec3d p)
    {
        double s = Vec3d.Dot(p, Along), h = Vec3d.Dot(p, Normal);
        int i = StepAt(s);
        // On a jog plane material belongs to the step that keeps it.
        double tol = 1e-9 * Math.Max(1, Math.Abs(s));
        if (i > 0 && Math.Abs(s - Steps[i].S0) <= tol) return h > Math.Max(Steps[i].H, Steps[i - 1].H);
        if (i + 1 < Steps.Count && Math.Abs(s - Steps[i].S1) <= tol) return h > Math.Max(Steps[i].H, Steps[i + 1].H);
        return h > Steps[i].H;
    }

    // Candidate crossings: every step boundary s = S1 (a jog) and every cutting height h = H. Some lie where nothing
    // changes; that is allowed, since callers re-test each sub-piece.
    public override void Splits(Vec3d a, Vec3d b, List<double> into)
    {
        double sa = Vec3d.Dot(a, Along), sb = Vec3d.Dot(b, Along), ha = Vec3d.Dot(a, Normal), hb = Vec3d.Dot(b, Normal);
        foreach (var st in Steps)
        {
            if (double.IsFinite(st.S1) && (sa - st.S1) * (sb - st.S1) < 0) into.Add((st.S1 - sa) / (sb - sa));
            if (st.Cuts && (ha - st.H) * (hb - st.H) < 0) into.Add((st.H - ha) / (hb - ha));
        }
    }

    public override ShapeMesh Clip(ShapeMesh m)
    {
        // For each step: cut out its slab S0 ≤ s ≤ S1 (MeshSection.Clip removes the side its plane normal points to),
        // then remove h > H inside it. The slabs are concatenated again, so jog faces are open seams, not new faces.
        var pieces = new List<ShapeMesh>();
        foreach (var st in Steps)
        {
            var piece = m;
            if (double.IsFinite(st.S1)) piece = MeshSection.Clip(piece, new Plane3d(Along * st.S1, Along));
            if (double.IsFinite(st.S0)) piece = MeshSection.Clip(piece, new Plane3d(Along * st.S0, -Along));
            if (st.Cuts) piece = MeshSection.Clip(piece, new Plane3d(Normal * st.H, Normal));
            if (!piece.IsEmpty) pieces.Add(piece);
        }
        return Merge(m, pieces);
    }

    public override List<SectionFace> Faces(ShapeMesh m)
    {
        var faces = new List<SectionFace>();
        double minSeg = 1e-9 * Diagonal(m);
        foreach (var st in Steps)
        {
            if (!st.Cuts) continue;
            var plane = new Plane3d(Normal * st.H, Normal);
            var loops = MeshSection.Slice(m, Mat4d.Identity, plane);
            if (loops.Count == 0) continue;
            if (!double.IsFinite(st.S0) && !double.IsFinite(st.S1)) { faces.Add(new SectionFace(plane, loops)); continue; }
            // Plane coordinates with x = s exactly (the plane's point lies on the normal through the origin).
            var f = Frame3d.FromNormal(plane.Point, Normal, Along);
            var local = loops.Select(l => l.Select(f.ToLocal).ToList()).ToList();
            var box = Box2d.Empty; foreach (var l in local) foreach (var p in l) box.Add(p);
            double pad = 1 + 0.1 * (box.Max - box.Min).Length;
            double x0 = double.IsFinite(st.S0) ? st.S0 : box.Min.X - pad, x1 = double.IsFinite(st.S1) ? st.S1 : box.Max.X + pad;
            if (x1 <= box.Min.X || x0 >= box.Max.X) continue;
            // The full-plane cut face is trimmed to this step's band x0 ≤ s ≤ x1 by intersecting it with a padded
            // rectangle (an exact 2D boolean, so the jog edges come out straight).
            var strip = new Region2d(new Loop2d(
                new LineSeg2d(new Vec2d(x0, box.Min.Y - pad), new Vec2d(x1, box.Min.Y - pad)), new LineSeg2d(new Vec2d(x1, box.Min.Y - pad), new Vec2d(x1, box.Max.Y + pad)),
                new LineSeg2d(new Vec2d(x1, box.Max.Y + pad), new Vec2d(x0, box.Max.Y + pad)), new LineSeg2d(new Vec2d(x0, box.Max.Y + pad), new Vec2d(x0, box.Min.Y - pad))));
            var cut = ExactRegionBoolean.Intersection(Regions(local, minSeg), new[] { strip }, Math.Max(1e-9, minSeg * 10));
            var result = Loops(cut).Select(l => l.Select(q => f.PointAt(q)).ToList()).ToList();
            if (result.Count > 0) faces.Add(new SectionFace(plane, result));
        }
        return faces;
    }

    public override bool HidesOutline(Vec2d a, Vec2d b, ViewFrame frame, Func<Vec2d, bool> inMaterial, double tol)
    {
        // Only meaningful when the cutting line runs across the view (jogs seen edge-on as lines s = S1).
        var along = frame.ProjectVector(Along);
        if (along.Length < 0.5) return false;
        along = along.Normalized();
        double sa = Vec2d.Dot(a, along), sb = Vec2d.Dot(b, along);
        for (int i = 0; i + 1 < Steps.Count; i++)
        {
            double j = Steps[i].S1;
            if (Math.Abs(sa - j) > tol || Math.Abs(sb - j) > tol) continue;
            // Between a cut step and an uncut one (half section): the centre line divides them.
            if (!Steps[i].Cuts || !Steps[i + 1].Cuts) return true;
            // Between two cut steps: hidden where the other side is cut material too (the plane change is not shown).
            var mid = (a + b) * 0.5;
            double probe = Math.Max(tol * 4, 1e-6);
            return inMaterial(mid + along * probe) && inMaterial(mid - along * probe);
        }
        return false;
    }

    public override string Key =>
        FormattableString.Invariant($"steps:{Along.X:R},{Along.Y:R},{Along.Z:R}:{Normal.X:R},{Normal.Y:R},{Normal.Z:R}:") +
        string.Join(";", Steps.Select(s => FormattableString.Invariant($"{s.S0:R},{s.S1:R},{s.H:R}")));
}

/// <summary>
/// Broken-out section: inside a closed boundary (view-plane polygon, seen along the view direction) the material nearer
/// the viewer than <see cref="Depth"/> is removed. The view's other geometry is untouched.
/// </summary>
public sealed class BrokenOutCut : SectionCut
{
    public BrokenOutCut(ViewFrame frame, IReadOnlyList<Vec2d> boundary, double depth)
    {
        Frame = frame; Depth = depth;
        var b = boundary.ToList();
        if (b.Count > 2 && b[0].ApproxEquals(b[^1], 1e-12)) b.RemoveAt(b.Count - 1);
        if (Polygon2d.SignedArea(b) < 0) b.Reverse();
        Boundary = b;
        foreach (var p in b) _box.Add(p);
    }

    public ViewFrame Frame { get; }
    /// <summary>Counter-clockwise boundary polygon (view-plane mm).</summary>
    public IReadOnlyList<Vec2d> Boundary { get; }
    /// <summary>View depth (p·Toward) of the cut face; nearer material inside the boundary is removed.</summary>
    public double Depth { get; }
    private Box2d _box = Box2d.Empty;

    private bool Inside(Vec2d q) => _box.Contains(q, 0) && Polygon2d.Contains(Boundary, q);

    public override bool Removes(Vec3d p) => Frame.Depth(p) > Depth && Inside(Frame.Project(p));

    public override void Splits(Vec3d a, Vec3d b, List<double> into)
    {
        // Crossings of the cut depth, then crossings of the boundary polygon's edges in the view plane (each edge
        // extruded along the view direction is a wall of the removed pocket).
        double za = Frame.Depth(a), zb = Frame.Depth(b);
        if ((za - Depth) * (zb - Depth) < 0) into.Add((Depth - za) / (zb - za));
        var p = Frame.Project(a); var q = Frame.Project(b);
        var sb = Box2d.Empty; sb.Add(p); sb.Add(q);
        if (!sb.Overlaps(_box, 1e-9)) return;
        var d = q - p;
        int n = Boundary.Count;
        for (int i = 0; i < n; i++)
        {
            var c = Boundary[i]; var e = Boundary[(i + 1) % n] - c;
            double den = Vec2d.Cross(d, e);
            if (Math.Abs(den) < 1e-300) continue;
            double t = Vec2d.Cross(c - p, e) / den, u = Vec2d.Cross(c - p, d) / den;
            if (t > 0 && t < 1 && u >= -1e-12 && u <= 1 + 1e-12) into.Add(t);
        }
    }

    public override ShapeMesh Clip(ShapeMesh m)
    {
        int nv = m.Positions.Count;
        bool hasN = m.Normals.Count == nv;
        var pos = new List<Vec3d>(m.Positions);
        var nrm = hasN ? new List<Vec3d>(m.Normals) : new List<Vec3d>();
        // Plan: triangles clear of the boundary's box are kept as they are. The rest are split along each boundary
        // edge (only where that edge actually crosses them), so every resulting triangle is wholly inside or outside
        // the boundary; the inside ones are then clipped at the cut depth. q holds view-plane copies of the positions.
        var q = pos.Select(Frame.Project).ToList();
        var outside = new List<(int A, int B, int C, int F)>();
        var work = new List<(int A, int B, int C, int F)>();
        for (int t = 0; t < m.TriangleCount; t++)
        {
            int a = m.Indices[3 * t], b = m.Indices[3 * t + 1], c = m.Indices[3 * t + 2];
            int f = t < m.TriangleFace.Count ? m.TriangleFace[t] : -1;
            var tb = Box2d.Empty; tb.Add(q[a]); tb.Add(q[b]); tb.Add(q[c]);
            if (tb.Overlaps(_box, 1e-9)) work.Add((a, b, c, f)); else outside.Add((a, b, c, f));
        }
        double D = Diagonal(m);
        double eps = 1e-12 * D;
        int n = Boundary.Count;
        for (int j = 0; j < n; j++)
        {
            var p0 = Boundary[j]; var p1 = Boundary[(j + 1) % n];
            var dir = p1 - p0; double len = dir.Length;
            if (len < 1e-12) continue;
            var u = dir / len; var nn = u.Perp();
            double off = Vec2d.Dot(nn, p0);
            var cache = new Dictionary<(int, int), int>();
            int Cut(int i, int k, double fi, double fk)
            {
                var key = i < k ? (i, k) : (k, i);
                if (cache.TryGetValue(key, out var id)) return id;
                double s = fi / (fi - fk);
                id = pos.Count;
                pos.Add(Vec3d.Lerp(pos[i], pos[k], s));
                if (hasN) nrm.Add(Vec3d.Lerp(nrm[i], nrm[k], s).Normalized());
                q.Add(Vec2d.Lerp(q[i], q[k], s));
                cache[key] = id;
                return id;
            }
            var next = new List<(int A, int B, int C, int F)>(work.Count);
            foreach (var tr in work)
            {
                int[] v = { tr.A, tr.B, tr.C };
                // fv = signed distance of each corner from this boundary edge's line (view plane).
                double[] fv = { Vec2d.Dot(nn, q[v[0]]) - off, Vec2d.Dot(nn, q[v[1]]) - off, Vec2d.Dot(nn, q[v[2]]) - off };
                bool pos0 = fv.Any(x => x > eps), neg0 = fv.Any(x => x < -eps);
                if (!(pos0 && neg0)) { next.Add(tr); continue; }
                // Only where the boundary segment itself passes through the triangle.
                double lo = double.MaxValue, hi = double.MinValue;
                for (int e = 0; e < 3; e++)
                {
                    int i0 = v[e], i1 = v[(e + 1) % 3];
                    double f0 = fv[e], f1 = fv[(e + 1) % 3];
                    if (Math.Abs(f0) <= eps) { double s0 = Vec2d.Dot(q[i0] - p0, u); lo = Math.Min(lo, s0); hi = Math.Max(hi, s0); }
                    if ((f0 > eps && f1 < -eps) || (f0 < -eps && f1 > eps))
                    {
                        var x = Vec2d.Lerp(q[i0], q[i1], f0 / (f0 - f1));
                        double s = Vec2d.Dot(x - p0, u); lo = Math.Min(lo, s); hi = Math.Max(hi, s);
                    }
                }
                if (hi < -eps || lo > len + eps) { next.Add(tr); continue; }
                // Split along the line into two convex polygons, fan-triangulated.
                var plus = new List<int>(); var minus = new List<int>();
                for (int e = 0; e < 3; e++)
                {
                    int i0 = v[e], i1 = v[(e + 1) % 3];
                    double f0 = fv[e], f1 = fv[(e + 1) % 3];
                    if (f0 >= -eps) plus.Add(i0);
                    if (f0 <= eps) minus.Add(i0);
                    if ((f0 > eps && f1 < -eps) || (f0 < -eps && f1 > eps)) { int x = Cut(i0, i1, f0, f1); plus.Add(x); minus.Add(x); }
                }
                foreach (var poly in new[] { plus, minus })
                    for (int k = 1; k + 1 < poly.Count; k++) next.Add((poly[0], poly[k], poly[k + 1], tr.F));
            }
            work = next;
        }
        var inside = new List<(int A, int B, int C, int F)>();
        foreach (var tr in work)
        {
            var c = (q[tr.A] + q[tr.B] + q[tr.C]) / 3.0;
            if (Inside(c)) inside.Add(tr); else outside.Add(tr);
        }
        ShapeMesh Build(List<(int A, int B, int C, int F)> tris)
        {
            var r = new ShapeMesh { Faces = m.Faces, Positions = pos, Normals = hasN ? nrm : new List<Vec3d>() };
            foreach (var t in tris) r.AddTriangle(t.A, t.B, t.C, t.F);
            return r;
        }
        var keptOutside = Build(outside);
        var keptInside = MeshSection.Clip(Build(inside), new Plane3d(Frame.Toward * Depth, Frame.Toward));
        return Merge(m, new[] { keptOutside, keptInside });
    }

    public override List<SectionFace> Faces(ShapeMesh m)
    {
        var plane = new Plane3d(Frame.Toward * Depth, Frame.Toward);
        var loops = MeshSection.Slice(m, Mat4d.Identity, plane);
        if (loops.Count == 0) return new();
        double minSeg = 1e-9 * Diagonal(m);
        var local = loops.Select(l => l.Select(Frame.Project).ToList()).ToList();
        var boundary = new Region2d(new Loop2d(Enumerable.Range(0, Boundary.Count).Select(i => (Curve2d)new LineSeg2d(Boundary[i], Boundary[(i + 1) % Boundary.Count])).ToList()));
        var cut = ExactRegionBoolean.Intersection(Regions(local, minSeg), new[] { boundary }, Math.Max(1e-9, minSeg * 10));
        var result = Loops(cut).Select(l => l.Select(p => Frame.Unproject(p, Depth)).ToList()).ToList();
        return result.Count == 0 ? new() : new() { new SectionFace(plane, result) };
    }

    public override bool HidesOutline(Vec2d a, Vec2d b, ViewFrame frame, Func<Vec2d, bool> inMaterial, double tol)
    {
        int n = Boundary.Count;
        for (int i = 0; i < n; i++)
        {
            var c = Boundary[i]; var e = Boundary[(i + 1) % n] - c;
            double len = e.Length;
            if (len < 1e-12) continue;
            var u = e / len;
            if (Math.Abs(Vec2d.Cross(u, a - c)) > tol || Math.Abs(Vec2d.Cross(u, b - c)) > tol) continue;
            double ta = Vec2d.Dot(a - c, u), tb = Vec2d.Dot(b - c, u);
            if (Math.Min(ta, tb) >= -tol && Math.Max(ta, tb) <= len + tol) return true;
        }
        return false;
    }

    public override List<List<Vec2d>> BreakLines(IReadOnlyList<ShapeMesh> meshes, ViewFrame frame)
    {
        // Parameter intervals of each boundary edge lying over material nearer than the cut depth (what is broken away).
        int n = Boundary.Count;
        var cover = new List<(double A, double B)>[n];
        for (int i = 0; i < n; i++) cover[i] = new();
        foreach (var m in meshes)
        {
            var q = m.Positions.Select(Frame.Project).ToList();
            var z = m.Positions.Select(Frame.Depth).ToList();
            for (int t = 0; t < m.TriangleCount; t++)
            {
                int ia = m.Indices[3 * t], ib = m.Indices[3 * t + 1], ic = m.Indices[3 * t + 2];
                if (Math.Max(z[ia], Math.Max(z[ib], z[ic])) <= Depth) continue;
                var tb = Box2d.Empty; tb.Add(q[ia]); tb.Add(q[ib]); tb.Add(q[ic]);
                if (!tb.Overlaps(_box, 1e-9)) continue;
                var A = q[ia]; var B = q[ib]; var C = q[ic];
                double det = Vec2d.Cross(B - A, C - A);
                if (Math.Abs(det) < 1e-18) continue;
                for (int i = 0; i < n; i++)
                {
                    var p0 = Boundary[i]; var p1 = Boundary[(i + 1) % n];
                    var sb = Box2d.Empty; sb.Add(p0); sb.Add(p1);
                    if (!sb.Overlaps(tb, 1e-9)) continue;
                    // Clip the boundary segment to the triangle (Cyrus–Beck on its three edges).
                    double t0 = 0, t1 = 1;
                    bool ok = true;
                    var d = p1 - p0;
                    foreach (var (e0, e1) in new[] { (A, B), (B, C), (C, A) })
                    {
                        var en = (e1 - e0).Perp() * Math.Sign(det); // inward normal
                        double num = Vec2d.Dot(en, p0 - e0), den = Vec2d.Dot(en, d);
                        if (Math.Abs(den) < 1e-300) { if (num < 0) { ok = false; break; } continue; }
                        double tt = -num / den;
                        if (den > 0) t0 = Math.Max(t0, tt); else t1 = Math.Min(t1, tt);
                        if (t0 >= t1) { ok = false; break; }
                    }
                    if (!ok) continue;
                    // Depth over the triangle is linear: keep where it exceeds the cut depth.
                    double Zat(Vec2d p)
                    {
                        double l1 = Vec2d.Cross(p - A, C - A) / det, l2 = Vec2d.Cross(B - A, p - A) / det;
                        return z[ia] + (z[ib] - z[ia]) * l1 + (z[ic] - z[ia]) * l2;
                    }
                    double za = Zat(p0 + d * t0), zb = Zat(p0 + d * t1);
                    if (za <= Depth && zb <= Depth) continue;
                    if (za > Depth && zb > Depth) { cover[i].Add((t0, t1)); continue; }
                    double tc = t0 + (t1 - t0) * (Depth - za) / (zb - za);
                    if (za > Depth) cover[i].Add((t0, tc)); else cover[i].Add((tc, t1));
                }
            }
        }
        // Merge intervals and chain them around the boundary.
        // A covered interval that starts at its edge's first vertex continues the current polyline from the previous
        // edge; one that stops short of its edge's end closes it.
        var lines = new List<List<Vec2d>>();
        List<Vec2d>? cur = null;
        for (int i = 0; i < n; i++)
        {
            var merged = new List<(double A, double B)>();
            foreach (var x in cover[i].OrderBy(x => x.A))
            {
                var c = (A: Math.Max(0, x.A), B: Math.Min(1, x.B));
                if (c.B - c.A < 1e-9) continue;
                if (merged.Count > 0 && c.A <= merged[^1].B + 1e-6) merged[^1] = (merged[^1].A, Math.Max(merged[^1].B, c.B));
                else merged.Add(c);
            }
            var p0 = Boundary[i]; var p1 = Boundary[(i + 1) % n];
            foreach (var (a, b) in merged)
            {
                var pa = a <= 1e-6 ? p0 : Vec2d.Lerp(p0, p1, a); var pb = b >= 1 - 1e-6 ? p1 : Vec2d.Lerp(p0, p1, b);
                if (cur != null && a <= 1e-6) cur.Add(pb);
                else { if (cur != null) lines.Add(cur); cur = new List<Vec2d> { pa, pb }; }
                if (b < 1 - 1e-6) { lines.Add(cur); cur = null; }
            }
            if (merged.Count == 0 && cur != null) { lines.Add(cur); cur = null; }
        }
        if (cur != null) lines.Add(cur);
        // A run reaching the last vertex that continues into the first one: join them.
        if (lines.Count >= 2 && Vec2d.Distance(lines[^1][^1], lines[0][0]) < 1e-9)
        {
            var last = lines[^1]; lines.RemoveAt(lines.Count - 1);
            last.AddRange(lines[0].Skip(1)); lines[0] = last;
        }
        return lines.Where(l => l.Count >= 2).ToList();
    }

    public override string Key =>
        FormattableString.Invariant($"broken:{Frame.Toward.X:R},{Frame.Toward.Y:R},{Frame.Toward.Z:R}:{Depth:R}:") +
        string.Join(";", Boundary.Select(p => FormattableString.Invariant($"{p.X:R},{p.Y:R}")));
}

/// <summary>Several cuts applied together (broken-out sections of one view); overlapping cuts are approximate.</summary>
public sealed class CompositeCut : SectionCut
{
    public CompositeCut(IReadOnlyList<SectionCut> cuts) { Cuts = cuts; }
    public IReadOnlyList<SectionCut> Cuts { get; }

    public override bool Removes(Vec3d p) => Cuts.Any(c => c.Removes(p));
    public override void Splits(Vec3d a, Vec3d b, List<double> into) { foreach (var c in Cuts) c.Splits(a, b, into); }
    public override ShapeMesh Clip(ShapeMesh m) { var r = m; foreach (var c in Cuts) r = c.Clip(r); return r; }
    public override List<SectionFace> Faces(ShapeMesh m) => Cuts.SelectMany(c => c.Faces(m)).ToList();
    public override bool HidesOutline(Vec2d a, Vec2d b, ViewFrame frame, Func<Vec2d, bool> inMaterial, double tol) => Cuts.Any(c => c.HidesOutline(a, b, frame, inMaterial, tol));
    public override List<List<Vec2d>> BreakLines(IReadOnlyList<ShapeMesh> meshes, ViewFrame frame) => Cuts.SelectMany(c => c.BreakLines(meshes, frame)).ToList();
    public override string Key => "all(" + string.Join("|", Cuts.Select(c => c.Key)) + ")";
}
