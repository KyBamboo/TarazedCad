using TarazedCad.Geometry;
using TarazedCad.Imaging;
using TarazedCad.Kernel;
using TarazedCad.Mathematics;
using TarazedCad.Step.Geometry;
using TarazedCad.Step.Parsing;

namespace TarazedCad.Step.Reading;

/// <summary>
/// Converts one STEP solid/shell model into a <see cref="ShapeMesh"/>. Edges are sampled once and shared by the
/// faces that use them; each face is triangulated in the parameter space of its surface.
/// </summary>
internal sealed class SolidTessellator
{
    private readonly StepFile _f;
    private readonly GeometryBuilder _g;
    private readonly StyleMap _styles;
    private readonly WarningSink _warn;
    private readonly CancellationToken _ct;

    public SolidTessellator(StepFile f, GeometryBuilder g, StyleMap styles, WarningSink warn, CancellationToken ct)
    {
        _f = f; _g = g; _styles = styles; _warn = warn; _ct = ct;
    }

    /// <summary>
    /// A boundary loop mapped into the surface's (u, v) parameter plane. P keeps the exact 3D point of each boundary
    /// sample (null for points added in parameter space). Ku / Kv count how many whole periods u / v drift over one
    /// trip round the loop: a loop that circles a cylinder's axis ends 2π away from where it started.
    /// </summary>
    private sealed class Ring
    {
        public List<Vec2d> UV = new();
        public List<Vec3d?> P = new();
        public int Ku, Kv;
        public bool Outer;
        public double Area() => Polygon2d.SignedArea(UV);
        public void Reverse() { UV.Reverse(); P.Reverse(); }
    }

    // ------------------------------------------------------------------ topology extraction

    /// <summary>The solid and surface-model entities this reader tessellates (AP203 / AP214 / AP242 B-reps).</summary>
    public static bool IsSolidEntity(StepEntity e) =>
        e.IsAny("MANIFOLD_SOLID_BREP", "BREP_WITH_VOIDS", "FACETED_BREP", "FACETED_BREP_WITH_VOIDS", "SHELL_BASED_SURFACE_MODEL");

    /// <summary>
    /// Whether a solid has nothing that could be a face: every face of it lies on a surface that goes on without
    /// end (a plane, a cylinder, a cone) and has for its bounds only edges of no length, each running from a corner
    /// to that same corner along a straight line. (A whole ball or ring is another thing: its face needs no edge
    /// at all, and a file that gives it none is a proper solid this reader cannot draw.)
    /// </summary>
    internal bool Bare(StepEntity solid)
    {
        int faces = 0;
        foreach (var (shell, _) in GetShells(_f, solid))
        {
            if (!shell.IsAny("CLOSED_SHELL", "OPEN_SHELL")) return false;
            foreach (var fv in shell.Arg(1).AsList())
            {
                var face = _f.Get(fv);
                if (face == null || face.IsComplex || !face.IsAny("ADVANCED_FACE", "FACE_SURFACE")) return false;
                var surface = _f.Get(face.Arg(2));
                if (surface == null || !surface.IsAny("PLANE", "CYLINDRICAL_SURFACE", "CONICAL_SURFACE")) return false;
                foreach (var bv in face.Arg(1).AsList())
                {
                    var bound = _f.Get(bv);
                    var loop = bound == null ? null : _f.Get(bound.Arg(1));
                    if (loop == null || !loop.Is("EDGE_LOOP")) return false;
                    foreach (var ov in loop.Arg(1).AsList())
                    {
                        var edge = _f.Get(ov);
                        for (int guard = 0; edge != null && edge.Is("ORIENTED_EDGE") && guard < 6; guard++) edge = _f.Get(edge.Arg(3));
                        if (edge == null || !edge.Is("EDGE_CURVE") || edge.Arg(1).RefId != edge.Arg(2).RefId) return false;
                        var curve = _g.GetCurve(edge.Arg(3));
                        while (curve is ReversedCurve back) curve = back.Base;
                        if (curve is not LineCurve) return false;
                    }
                }
                faces++;
            }
        }
        return faces > 0;
    }

    /// <summary>
    /// Shells of a solid with their orientation: MANIFOLD_SOLID_BREP(name, outer), BREP_WITH_VOIDS(name, outer, voids),
    /// FACETED_BREP(_WITH_VOIDS) and SHELL_BASED_SURFACE_MODEL(name, shells). ORIENTED_CLOSED_SHELL /
    /// ORIENTED_OPEN_SHELL (name, *, shell, orientation) wrappers are unwrapped, each .F. flipping the orientation.
    /// </summary>
    internal static List<(StepEntity Shell, bool Flip)> GetShells(StepFile _f, StepEntity solid)
    {
        var res = new List<(StepEntity, bool)>();
        void AddShell(StepValue v)
        {
            var e = _f.Get(v); bool flip = false;
            for (int guard = 0; e != null && guard < 4 && e.IsAny("ORIENTED_CLOSED_SHELL", "ORIENTED_OPEN_SHELL"); guard++)
            {
                if (!e.Arg(3).AsBool(true)) flip = !flip;
                e = _f.Get(e.Arg(2));
            }
            if (e != null) res.Add((e, flip));
        }
        if (solid.IsComplex)
        {
            var m = solid.PartArgs("MANIFOLD_SOLID_BREP") ?? solid.PartArgs("FACETED_BREP");
            if (m is { Length: > 0 }) AddShell(m[0]);
            var v = solid.PartArgs("BREP_WITH_VOIDS") ?? solid.PartArgs("FACETED_BREP_WITH_VOIDS");
            if (v is { Length: > 0 }) foreach (var x in v[0].AsList()) AddShell(x);
            return res;
        }
        switch (solid.Type)
        {
            case "SHELL_BASED_SURFACE_MODEL":
                foreach (var x in solid.Arg(1).AsList()) AddShell(x);
                break;
            case "BREP_WITH_VOIDS":
            case "FACETED_BREP_WITH_VOIDS":
                AddShell(solid.Arg(1));
                foreach (var x in solid.Arg(2).AsList()) AddShell(x);
                break;
            default:
                AddShell(solid.Arg(1));
                break;
        }
        return res;
    }

    /// <summary>
    /// ADVANCED_FACE / FACE_SURFACE(name, bounds, face_geometry, same_sense), or a plain FACE(name, bounds) of a
    /// faceted B-rep, unwrapping ORIENTED_FACE(name, *, face, orientation). Edges are created on first use in
    /// <paramref name="edges"/>, so neighbouring faces share them; <paramref name="bbox"/> grows to cover the solid.
    /// </summary>
    private FaceDef? BuildFace(StepValue faceRef, bool shellFlip, Dictionary<long, EdgeInfo> edges, ref Box3d bbox)
    {
        var e = _f.Get(faceRef);
        bool flip = shellFlip;
        for (int guard = 0; e != null && e.Is("ORIENTED_FACE") && guard < 4; guard++)
        {
            if (!e.Arg(3).AsBool(true)) flip = !flip;
            e = _f.Get(e.Arg(2));
        }
        if (e == null) return null;
        var fd = new FaceDef { Id = e.Id, Flip = flip, Name = e.Name };
        StepValue[] a = e.IsComplex ? (e.PartArgs("FACE_SURFACE") ?? e.PartArgs("ADVANCED_FACE") ?? e.PartArgs("FACE") ?? Array.Empty<StepValue>()) : e.Args;
        int off = e.IsComplex ? -1 : 0; // complex parts omit the name
        StepValue Arg(int i) { i += off; return i >= 0 && i < a.Length ? a[i] : StepValue.Missing; }
        bool hasGeom = e.IsAny("ADVANCED_FACE", "FACE_SURFACE");
        if (hasGeom)
        {
            var sv = Arg(2);
            fd.Surf = _g.GetSurface(sv);
            fd.UnsupportedSurface = fd.Surf == null;
            fd.Sense = Arg(3).AsBool(true);
        }
        // A face colour may be attached to the face itself or to the ORIENTED_FACE that wraps it.
        fd.Color = _styles.Get(e.Id) ?? (e.Id != faceRef.RefId ? _styles.Get(faceRef.RefId) : null);
        foreach (var bv in Arg(1).AsList())
        {
            var be = _f.Get(bv);
            if (be == null || !be.IsAny("FACE_BOUND", "FACE_OUTER_BOUND")) continue;
            var loop = BuildLoop(be, edges, ref bbox);
            if (loop != null) fd.Loops.Add(loop);
        }
        return fd;
    }

    /// <summary>
    /// FACE_BOUND / FACE_OUTER_BOUND(name, bound, orientation) around a VERTEX_LOOP, POLY_LOOP(name, polygon) or
    /// EDGE_LOOP(name, edge_list) of ORIENTED_EDGE(name, *, *, edge_element, orientation) over EDGE_CURVE(name, start,
    /// end, edge_geometry, same_sense). An orientation of .F. reverses the loop.
    /// </summary>
    private LoopDef? BuildLoop(StepEntity bound, Dictionary<long, EdgeInfo> edges, ref Box3d bbox)
    {
        var le = _f.Get(bound.Arg(1));
        if (le == null) return null;
        bool orient = bound.Arg(2).AsBool(true);
        var loop = new LoopDef { Outer = bound.Is("FACE_OUTER_BOUND") };
        if (le.Is("VERTEX_LOOP")) { loop.VertexOnly = true; return loop; }
        if (le.Is("POLY_LOOP"))
        {
            var pts = _g.Points(le.Arg(1));
            if (!orient) Array.Reverse(pts);
            foreach (var p in pts) bbox.Add(p);
            loop.Poly = pts;
            return loop;
        }
        if (!le.Is("EDGE_LOOP")) return null;
        var list = new List<(EdgeInfo, bool)>();
        foreach (var ov in le.Arg(1).AsList())
        {
            var oe = _f.Get(ov);
            bool fwd = true;
            for (int guard = 0; oe != null && oe.Is("ORIENTED_EDGE") && guard < 6; guard++)
            {
                if (!oe.Arg(4).AsBool(true)) fwd = !fwd;
                oe = _f.Get(oe.Arg(3));
            }
            if (oe == null || !oe.Is("EDGE_CURVE")) continue;
            if (!edges.TryGetValue(oe.Id, out var ei))
            {
                ei = new EdgeInfo { Id = oe.Id, Entity = new StepEntityRef(oe) };
                if (!_g.TryPoint(oe.Arg(1), out ei.A) || !_g.TryPoint(oe.Arg(2), out ei.B)) { _warn.Add("Edge with missing vertex skipped"); continue; }
                bbox.Add(ei.A); bbox.Add(ei.B);
                edges[oe.Id] = ei;
                var gc = _f.Get(oe.Arg(3));
                if (gc != null && gc.Is("SEAM_CURVE")) ei.SeamGeometry = true;
                if (gc != null && _g.GetCurve(gc.Id) is Curve3 c0)
                {
                    // A circle or ellipse can reach beyond its vertices (a
                    // full circle has only one): grow the box by its radius.
                    var prim = c0 is ReversedCurve rc ? rc.Base : c0;
                    if (prim is CircleCurve cc) { bbox.Add(cc.F.O + new Vec3d(cc.R, cc.R, cc.R)); bbox.Add(cc.F.O - new Vec3d(cc.R, cc.R, cc.R)); }
                    else if (prim is EllipseCurve ec) { double m = Math.Max(ec.A, ec.B); bbox.Add(ec.F.O + new Vec3d(m, m, m)); bbox.Add(ec.F.O - new Vec3d(m, m, m)); }
                }
            }
            list.Add((ei, fwd));
        }
        // cancel immediately retraced edges (seam traversed forward and straight back)
        var stack = new List<(EdgeInfo, bool)>(list.Count);
        foreach (var it in list)
        {
            if (stack.Count > 0 && stack[^1].Item1 == it.Item1 && stack[^1].Item2 != it.Item2) stack.RemoveAt(stack.Count - 1);
            else stack.Add(it);
        }
        if (!orient)
        {
            stack.Reverse();
            for (int i = 0; i < stack.Count; i++) stack[i] = (stack[i].Item1, !stack[i].Item2);
        }
        loop.Edges = stack;
        return loop;
    }

    // ------------------------------------------------------------------ edge sampling

    /// <summary>
    /// Samples an edge once, from vertex A to vertex B, within chord tolerance <paramref name="defl"/> and angle
    /// <paramref name="ang"/> (file units, radians). The vertices are projected onto the curve for the parameter range;
    /// same_sense .F. means the curve runs from B to A. A closed edge (A = B) covers one full period, or the whole
    /// B-spline. The end samples are snapped onto the vertices so faces sharing the edge meet exactly.
    /// </summary>
    private void SampleEdge(EdgeInfo ei, double defl, double ang, double scale)
    {
        var e = ei.Entity!.E;
        bool sameSense = e.Arg(4).AsBool(true);
        var curve = _g.GetCurve(e.Arg(3));
        double tol = 1e-7 * Math.Max(1.0, scale);
        bool closed = Vec3d.Distance(ei.A, ei.B) <= tol;
        if (curve == null)
        {
            _warn.Add("Edge curve unsupported or missing; replaced by a straight segment");
            ei.Pts = new[] { ei.A, ei.B }; ei.Kind = CurveKind.Line; ei.Origin = ei.A; ei.Dir = (ei.B - ei.A).Normalized();
            return;
        }
        var prim = curve is ReversedCurve r ? r.Base : curve;
        ei.Kind = prim.Kind;
        switch (prim)
        {
            case LineCurve lc: ei.Origin = ei.A; ei.Dir = lc.Dir; break;
            case CircleCurve cc: ei.Origin = cc.F.O; ei.Dir = cc.F.Z; ei.Radius = cc.R; break;
            case EllipseCurve ec: ei.Origin = ec.F.O; ei.Dir = ec.F.Z; ei.Radius = Math.Max(ec.A, ec.B); break;
            default: ei.Origin = ei.A; ei.Dir = (ei.B - ei.A).Normalized(); break;
        }
        double t0 = curve.Project(ei.A), t1 = curve.Project(ei.B);
        double lo = sameSense ? t0 : t1, hi = sameSense ? t1 : t0;
        double period = curve.Period;
        // Periodic curves: make the range increasing and at most one period long (an arc may cross the parameter seam).
        if (period > 0)
        {
            if (closed) hi = lo + period;
            else { while (hi <= lo + 1e-12) hi += period; while (hi - lo > period + 1e-9) hi -= period; }
        }
        else if (closed && curve is BSplineCurve bsc)
        {
            lo = bsc.T0; hi = bsc.T1;
        }
        else if (hi < lo) (lo, hi) = (hi, lo);
        List<double> ts;
        try { ts = curve.Sample(lo, hi, defl, ang); }
        catch { ts = new List<double> { lo, hi }; }
        var pts = new Vec3d[ts.Count];
        for (int i = 0; i < pts.Length; i++) pts[i] = curve.At(ts[i]);
        // orient from A to B
        if (!closed && Vec3d.Distance(pts[0], ei.A) > Vec3d.Distance(pts[^1], ei.A)) Array.Reverse(pts);
        else if (closed && !sameSense) Array.Reverse(pts); // full loop runs against the curve direction
        pts[0] = ei.A; pts[^1] = ei.B;
        if (pts.Length == 1) pts = new[] { ei.A, ei.B };
        ei.Pts = pts;
    }

    // ------------------------------------------------------------------ public entry

    /// <summary>
    /// Tessellates a solid; coordinates are returned in millimetres (<paramref name="unitScale"/> converts file units).
    /// Only the shells with the numbers in <paramref name="only"/> are drawn, when that is given.
    /// </summary>
    public ShapeMesh Tessellate(StepEntity solid, double unitScale, TessellationOptions opt, out bool isClosedSolid, IReadOnlyCollection<long>? only = null)
    {
        var mesh = new ShapeMesh();
        var shells = GetShells(_f, solid);
        isClosedSolid = !solid.Is("SHELL_BASED_SURFACE_MODEL");
        var edges = new Dictionary<long, EdgeInfo>();
        var faces = new List<FaceDef>();
        var bbox = Box3d.Empty;
        foreach (var (shell, flip) in shells)
        {
            if (only != null && !only.Contains(shell.Id)) continue;
            if (!shell.IsAny("CLOSED_SHELL", "OPEN_SHELL")) { _warn.Add($"Unsupported shell type {shell.Type}"); continue; }
            if (shell.Is("OPEN_SHELL")) isClosedSolid = false;
            foreach (var fv in shell.Arg(1).AsList())
            {
                var fd = BuildFace(fv, flip, edges, ref bbox);
                if (fd != null) faces.Add(fd);
            }
        }
        double diag = bbox.IsEmpty ? 1.0 : Math.Max(bbox.Diagonal, 1e-9);
        // Tolerances in file units: relative = fraction of the
        // solid's bounding-box diagonal, absolute = mm / unitScale.
        double defl = opt.Relative ? opt.LinearDeflection * diag : opt.LinearDeflection / unitScale;
        defl = Math.Max(defl, 1e-9 * diag);
        double ang = Math.Max(opt.AngularDeflection, 0.02);

        var po = new ParallelOptions { CancellationToken = _ct };
        // Edges first (each shared edge sampled once), then the faces in parallel; faces only read the sampled edges.
        Parallel.ForEach(edges.Values, po, ei => SampleEdge(ei, defl, ang, diag));

        var results = new FaceMesh?[faces.Count];
        Parallel.For(0, faces.Count, po, i =>
        {
            try { results[i] = TessellateFace(faces[i], defl, ang, diag); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { _warn.Add("Face tessellation failed: " + ex.GetType().Name); results[i] = null; }
        });

        // ---- assemble ----
        var edgeOrder = new List<EdgeInfo>();
        for (int fi = 0; fi < faces.Count; fi++)
        {
            var fd = faces[fi];
            var mf = new MeshFace { Color = fd.Color, Name = string.IsNullOrEmpty(fd.Name) ? null : fd.Name };
            var fm = results[fi];
            if (fd.Surf != null) fd.Surf.FillFace(mf);
            // The face's normal points out of the solid when same_sense and the ORIENTED_* flips agree.
            bool sense = fd.Sense ^ fd.Flip;
            if (fm != null)
            {
                if (fd.Surf == null || fd.UnsupportedSurface)
                {
                    mf.Kind = fm.P.Count > 0 ? SurfaceKind.Plane : SurfaceKind.Other;
                    if (fm.I.Count >= 3)
                    {
                        mf.Origin = fm.P[0];
                        var tn = Vec3d.Cross(fm.P[fm.I[1]] - fm.P[fm.I[0]], fm.P[fm.I[2]] - fm.P[fm.I[0]]);
                        mf.Direction = fm.N.Count > 0 ? fm.N[0] : tn.Normalized();
                    }
                }
                else if (mf.Kind == SurfaceKind.Plane && !sense) mf.Direction = -mf.Direction;
            }
            else if (fd.Surf != null && mf.Kind == SurfaceKind.Plane && !sense) mf.Direction = -mf.Direction;
            mesh.Faces.Add(mf);
            if (fm != null)
            {
                int vb = mesh.Positions.Count;
                for (int k = 0; k < fm.P.Count; k++) { mesh.Positions.Add(fm.P[k] * unitScale); mesh.Normals.Add(fm.N[k]); }
                for (int k = 0; k < fm.I.Count; k += 3) mesh.AddTriangle(vb + fm.I[k], vb + fm.I[k + 1], vb + fm.I[k + 2], fi);
            }
            // edge bookkeeping
            foreach (var lp in fd.Loops)
            {
                if (lp.Edges == null) continue;
                foreach (var (ei, _) in lp.Edges)
                {
                    if (ei.MeshIndex < 0) { ei.MeshIndex = edgeOrder.Count; edgeOrder.Add(ei); }
                    ei.Faces.Add(fi);
                }
            }
        }
        // Mesh edges in first-use order with the two faces they separate; an
        // edge used twice by one face (a seam) gets FaceB = FaceA and IsSeam.
        foreach (var ei in edgeOrder)
        {
            var me = new MeshEdge { Kind = ei.Kind, Origin = ei.Origin * unitScale, Direction = ei.Dir, Radius = ei.Radius * unitScale };
            me.Points = new List<Vec3d>(ei.Pts.Length);
            foreach (var p in ei.Pts) me.Points.Add(p * unitScale);
            if (ei.Faces.Count > 0) me.FaceA = ei.Faces[0];
            int other = ei.Faces.FirstOrDefault(x => x != me.FaceA, -1);
            if (other >= 0) me.FaceB = other;
            else if (ei.Faces.Count > 1) { me.FaceB = me.FaceA; me.IsSeam = true; }
            if (ei.SeamGeometry) { me.IsSeam = true; if (me.FaceB < 0) me.FaceB = me.FaceA; }
            mesh.Edges.Add(me);
        }
        foreach (var mf in mesh.Faces) { mf.Origin = mf.Origin * unitScale; mf.Radius *= unitScale; }

        // orientation safeguard: a closed solid must have positive volume
        if (isClosedSolid && mesh.TriangleCount > 0 && mesh.Volume() < 0)
        {
            _warn.Add("Solid had inverted face orientation; flipped");
            for (int t = 0; t < mesh.Indices.Count; t += 3) (mesh.Indices[t + 1], mesh.Indices[t + 2]) = (mesh.Indices[t + 2], mesh.Indices[t + 1]);
            for (int i = 0; i < mesh.Normals.Count; i++) mesh.Normals[i] = -mesh.Normals[i];
            foreach (var mf in mesh.Faces) if (mf.Kind == SurfaceKind.Plane) mf.Direction = -mf.Direction;
        }
        return mesh;
    }

    // ------------------------------------------------------------------ face tessellation

    /// <summary>
    /// The loop's 3D points in order: oriented edges concatenated, duplicate joints and the closing point dropped.
    /// </summary>
    private List<Vec3d> LoopPoints(LoopDef lp, double tol)
    {
        var pts = new List<Vec3d>();
        if (lp.Poly != null) { pts.AddRange(lp.Poly); return pts; }
        if (lp.Edges == null) return pts;
        foreach (var (ei, fwd) in lp.Edges)
        {
            var src = ei.Pts;
            int n = src.Length;
            for (int k = 0; k < n; k++)
            {
                var p = fwd ? src[k] : src[n - 1 - k];
                if (pts.Count > 0 && Vec3d.Distance(pts[^1], p) <= tol) continue;
                pts.Add(p);
            }
        }
        if (pts.Count > 1 && Vec3d.Distance(pts[0], pts[^1]) <= tol) pts.RemoveAt(pts.Count - 1);
        return pts;
    }

    /// <summary>
    /// Shifts a periodic parameter by whole periods to the value nearest <paramref name="prev"/> (unwrapping, so a
    /// loop's parameters run on continuously instead of jumping at the seam).
    /// </summary>
    private static double Near(double raw, double prev, double period)
    {
        if (period <= 0 || double.IsNaN(prev)) return raw;
        return raw + Math.Round((prev - raw) / period) * period;
    }

    /// <summary>
    /// Maps a loop's 3D points into parameter space with the surface's inverse, unwrapping periodic parameters so the
    /// polygon has no jumps. Points on a pole (u undefined) take the neighbouring u. The closure drift Ku / Kv is how
    /// many periods the end lies from the start; a drift that is not close to a whole number means the mapping failed.
    /// </summary>
    private Ring? MapLoop(Surface3 s, List<Vec3d> pts, bool outerFlag)
    {
        int n = pts.Count;
        if (n < 3) return null;
        var uv = new Vec2d[n];
        var sing = new bool[n];
        double pu = double.NaN, pv = double.NaN;
        double up = s.UPeriod, vp = s.VPeriod;
        for (int i = 0; i < n; i++)
        {
            var raw = s.Inverse(pts[i], pu, pv);
            double u = raw.X, v = raw.Y;
            if (double.IsNaN(u)) { sing[i] = true; u = double.IsNaN(pu) ? 0 : pu; }
            else u = Near(u, pu, up);
            v = Near(v, pv, vp);
            uv[i] = new Vec2d(u, v); pu = u; pv = v;
        }
        int firstReal = Array.FindIndex(sing, b => !b);
        if (firstReal < 0) return null;
        for (int i = 0; i < firstReal; i++) uv[i] = new Vec2d(uv[firstReal].X, uv[i].Y);
        // closure drift
        int ku = 0, kv = 0;
        {
            var raw = s.Inverse(pts[0], pu, pv);
            if (!double.IsNaN(raw.X) && !sing[0])
            {
                double u0c = Near(raw.X, pu, up), v0c = Near(raw.Y, pv, vp);
                if (up > 0) { double d = (u0c - uv[0].X) / up; ku = (int)Math.Round(d); if (Math.Abs(d - ku) > 0.2) return null; }
                if (vp > 0) { double d = (v0c - uv[0].Y) / vp; kv = (int)Math.Round(d); if (Math.Abs(d - kv) > 0.2) return null; }
            }
        }
        var ring = new Ring { Ku = ku, Kv = kv, Outer = outerFlag };
        for (int i = 0; i < n; i++)
        {
            if (!sing[i]) { ring.UV.Add(uv[i]); ring.P.Add(pts[i]); continue; }
            // A pole is one point in space but a whole side of the (u, v) rectangle. Where the boundary comes in at
            // one u and leaves at another (the tip of a wedge cut from a sphere or cone), the polygon needs both
            // corners of that side; with only one, the sliver between the pole and the first row of points is lost.
            int a = i, b = i;
            do a = (a + n - 1) % n; while (sing[a]);
            do b = (b + 1) % n; while (sing[b]);
            // A neighbour found by going round past the start of the loop is one closure drift away.
            double ua = uv[a].X - (a > i ? ku * up : 0), ub = uv[b].X + (b < i ? ku * up : 0);
            ring.UV.Add(new Vec2d(ua, uv[i].Y)); ring.P.Add(pts[i]);
            if (Math.Abs(ub - ua) > 1e-9) { ring.UV.Add(new Vec2d(ub, uv[i].Y)); ring.P.Add(pts[i]); }
        }
        return ring;
    }

    /// <summary>Even-odd ray-crossing test over all rings at once: inside the outer ring and in no hole.</summary>
    private static bool PointInRings(Vec2d p, List<Ring> rings)
    {
        bool inside = false;
        foreach (var r in rings)
        {
            var poly = r.UV;
            for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
            {
                var a = poly[i]; var b = poly[j];
                if ((a.Y > p.Y) != (b.Y > p.Y) && p.X < (b.X - a.X) * (p.Y - a.Y) / (b.Y - a.Y) + a.X) inside = !inside;
            }
        }
        return inside;
    }

    /// <summary>
    /// Triangulates one face in its surface's parameter space: boundary loops to (u, v) rings, the rings made into one
    /// outer polygon plus holes (handling loops that wrap round a periodic surface), ear-clipping triangulation,
    /// Delaunay edge flips, interior grid points on curved surfaces, then evaluation of points and normals. Faceted
    /// faces (no surface) are triangulated in their own plane.
    /// </summary>
    private FaceMesh? TessellateFace(FaceDef f, double defl, double ang, double diag)
    {
        double tol = 1e-9 * diag;
        var loopPts = new List<(List<Vec3d> Pts, bool Outer)>();
        bool anyVertexOnly = false;
        foreach (var lp in f.Loops)
        {
            if (lp.VertexOnly) { anyVertexOnly = true; continue; }
            var pts = LoopPoints(lp, tol);
            if (pts.Count >= 3) loopPts.Add((pts, lp.Outer));
        }
        Surface3? surf = f.Surf;
        bool sense = f.Sense ^ f.Flip;
        if (surf == null)
        {
            if (loopPts.Count == 0) { _warn.Add("Face without boundary skipped"); return null; }
            // planar polygon (faceted B-rep) or unsupported surface treated as flat
            var outer = loopPts.OrderByDescending(l => Math.Abs(NewellArea(l.Pts))).First().Pts;
            var nrm = Newell(outer);
            if (nrm.Length < 1e-12) { _warn.Add("Degenerate polygon face skipped"); return null; }
            surf = new PlaneSurface(Frame.FromZX(outer[0], nrm, outer[1] - outer[0]));
            if (f.UnsupportedSurface)
            {
                double dev = 0; foreach (var (pts, _) in loopPts) foreach (var p in pts) dev = Math.Max(dev, Math.Abs(Vec3d.Dot(p - outer[0], surf is PlaneSurface ps ? ps.F.Z : Vec3d.UnitZ)));
                if (dev > 1e-4 * diag) { _warn.Add("Face on unsupported surface type skipped"); return null; }
                _warn.Add("Face on unsupported surface type approximated as planar");
            }
            sense = f.Flip ? false : true;
        }

        // ---- loops to UV rings ----
        var rings = new List<Ring>();
        foreach (var (pts, outerFlag) in loopPts)
        {
            var r = MapLoop(surf, pts, outerFlag);
            if (r == null) { _warn.Add("Boundary loop could not be mapped to the surface; ignored"); continue; }
            rings.Add(r);
        }

        var gridU = new List<double>(); var gridV = new List<double>();
        List<Ring>? finalRings = null;
        var drift = rings.Where(r => r.Ku != 0 || r.Kv != 0).ToList();
        var plain = rings.Where(r => r.Ku == 0 && r.Kv == 0).ToList();
        double up = surf.UPeriod, vp = surf.VPeriod;

        void ComputeGrid(double u0, double u1, double v0, double v1)
        {
            gridU.Clear(); gridV.Clear();
            surf.GridLines(u0, u1, v0, v1, defl, ang, gridU, gridV);
        }

        // How the rings bound the face:
        //  - no usable loop (or only degenerate ones): the whole closed surface (sphere, torus, revolved curve);
        //  - no drifting ring: the largest ring is the outer boundary, the others are holes;
        //  - one ring circling the axis once (u drift of +-1): a cap that ends in a pole or apex (MakeCap);
        //  - two rings circling in opposite directions: a band round the axis, e.g. a full cylinder face (MakeStrip).
        if (rings.Count == 0 || (anyVertexOnly && rings.Count == 0) || (rings.Count > 0 && drift.Count == 0 && plain.All(r => Math.Abs(r.Area()) < 1e-14)))
        {
            finalRings = FullDomainRings(surf, defl, ang);
            if (finalRings == null) { _warn.Add("Face without usable boundary skipped"); return null; }
        }
        else if (drift.Count == 0)
        {
            var outer = plain.OrderByDescending(r => Math.Abs(r.Area())).First();
            var holes = plain.Where(r => r != outer).ToList();
            finalRings = new List<Ring> { outer };
            foreach (var h in ShiftHoles(outer, holes, up, vp)) finalRings.Add(h);
        }
        else if (drift.Count == 1 && drift[0].Ku != 0 && drift[0].Kv == 0 && Math.Abs(drift[0].Ku) == 1 && up > 0)
        {
            var cap = MakeCap(surf, drift[0], f.Sense, defl, ang);
            if (cap == null)
            {
                finalRings = FullDomainRings(surf, defl, ang);
                if (finalRings == null) { _warn.Add("Cap face without singular point skipped"); return null; }
            }
            else
            {
                finalRings = new List<Ring> { cap };
                foreach (var h in ShiftHoles(cap, plain, up, vp)) finalRings.Add(h);
            }
        }
        else if (drift.Count == 2 && drift[0].Kv == 0 && drift[1].Kv == 0 && drift[0].Ku * drift[1].Ku < 0 && up > 0)
        {
            var strip = MakeStrip(surf, drift[0], drift[1], defl, ang);
            finalRings = new List<Ring> { strip };
            foreach (var h in ShiftHoles(strip, plain, up, vp)) finalRings.Add(h);
        }
        else
        {
            finalRings = FullDomainRings(surf, defl, ang);
            if (finalRings == null) { _warn.Add("Face boundary topology unsupported; skipped"); return null; }
        }

        // orient: outer CCW, holes CW
        for (int i = 0; i < finalRings.Count; i++)
        {
            double a = finalRings[i].Area();
            if (i == 0 ? a < 0 : a > 0) finalRings[i].Reverse();
        }
        finalRings = finalRings.Where((r, i) => i == 0 || r.UV.Count >= 3).ToList();

        // ---- bounding box, metric ----
        // su / sv: approximate 3D length per unit of u / v at the face centre.
        // Scaling (u, v) by them makes the parameter-space triangles roughly the
        // shape of the 3D ones (on a cylinder, u in radians is scaled by the radius).
        double bu0 = double.MaxValue, bu1 = double.MinValue, bv0 = double.MaxValue, bv1 = double.MinValue;
        foreach (var uvp in finalRings[0].UV) { bu0 = Math.Min(bu0, uvp.X); bu1 = Math.Max(bu1, uvp.X); bv0 = Math.Min(bv0, uvp.Y); bv1 = Math.Max(bv1, uvp.Y); }
        double uc = 0.5 * (bu0 + bu1), vc = 0.5 * (bv0 + bv1);
        double hu = Math.Max((bu1 - bu0) * 0.01, 1e-7), hv = Math.Max((bv1 - bv0) * 0.01, 1e-7);
        double su = Vec3d.Distance(surf.At(uc + hu, vc), surf.At(uc - hu, vc)) / (2 * hu);
        double sv = Vec3d.Distance(surf.At(uc, vc + hv), surf.At(uc, vc - hv)) / (2 * hv);
        if (!(su > 1e-12) || double.IsNaN(su)) su = 1; if (!(sv > 1e-12) || double.IsNaN(sv)) sv = 1;

        // drop (near) coincident consecutive boundary samples; they only produce zero-length edges
        {
            double tolD = 2e-6 * Math.Max((bu1 - bu0) * su, (bv1 - bv0) * sv);
            foreach (var r in finalRings)
            {
                var nu = new List<Vec2d>(r.UV.Count); var np = new List<Vec3d?>(r.UV.Count);
                for (int i = 0; i < r.UV.Count; i++)
                {
                    if (nu.Count > 0)
                    {
                        double dx = (r.UV[i].X - nu[^1].X) * su, dy = (r.UV[i].Y - nu[^1].Y) * sv;
                        if (dx * dx + dy * dy < tolD * tolD) continue;
                    }
                    nu.Add(r.UV[i]); np.Add(r.P[i]);
                }
                while (nu.Count > 1)
                {
                    double dx = (nu[0].X - nu[^1].X) * su, dy = (nu[0].Y - nu[^1].Y) * sv;
                    if (dx * dx + dy * dy < tolD * tolD) { nu.RemoveAt(nu.Count - 1); np.RemoveAt(np.Count - 1); } else break;
                }
                r.UV = nu; r.P = np;
            }
            finalRings = finalRings.Where((r, i) => i == 0 || r.UV.Count >= 3).ToList();
            if (finalRings[0].UV.Count < 3) { _warn.Add("Degenerate face boundary skipped"); return null; }
        }

        // ---- boundary triangulation ----
        // Deterministic sub-micron jitter of the triangulation coordinates removes exact collinearity along
        // iso-lines (rows of boundary samples), which would otherwise starve the ear clipper.
        var outerR = finalRings[0];
        double jit = 1e-7 * Math.Max((bu1 - bu0) * su, (bv1 - bv0) * sv);
        List<Vec2d> Scaled(Ring r, int ringId)
        {
            var l = new List<Vec2d>(r.UV.Count);
            for (int k = 0; k < r.UV.Count; k++)
            {
                uint h1 = (uint)(k + 1 + ringId * 7919) * 2654435761u, h2 = (uint)(k + 7 + ringId * 104729) * 2246822519u;
                double jx = (((h1 >> 12) & 0xFFFF) / 65535.0 - 0.5) * jit, jy = (((h2 >> 12) & 0xFFFF) / 65535.0 - 0.5) * jit;
                l.Add(new Vec2d(r.UV[k].X * su + jx, r.UV[k].Y * sv + jy));
            }
            return l;
        }
        var outerSc = Scaled(outerR, 0);
        var holeList = new List<(Ring R, List<Vec2d> Sc)>();
        for (int i = 1; i < finalRings.Count; i++) holeList.Add((finalRings[i], Scaled(finalRings[i], i)));
        // same ordering (stable, by max X) that the polygon triangulator applies to the holes
        holeList = holeList.OrderByDescending(h => h.Sc.Max(p => p.X)).ToList();
        var verts = new List<Vec2d>(outerSc); var uvAll = new List<Vec2d>(outerR.UV); var p3 = new List<Vec3d?>(outerR.P);
        var holesSc = new List<List<Vec2d>>();
        foreach (var (hr, hsc) in holeList) { verts.AddRange(hsc); uvAll.AddRange(hr.UV); p3.AddRange(hr.P); holesSc.Add(hsc); }
        var (tv, ti) = Polygon2d.TriangulateWithHoles(outerSc, holesSc);
        if (ti.Count == 0) { _warn.Add("Face triangulation produced no triangles"); return null; }
        // A polygon with n vertices in all and h holes triangulates
        // into n - 2 + 2h triangles; fewer means part was lost.
        int expectTris = verts.Count - 2 + 2 * holesSc.Count;
        if (ti.Count / 3 < expectTris) _warn.Add("Face boundary triangulation incomplete (self-touching or degenerate boundary)");
        int nBoundary = verts.Count;
        if (tv.Count != nBoundary) { _warn.Add("Face triangulation vertex mismatch"); return null; }

        // ---- refinement: delaunay + interior points ----
        // Delaunay flips improve the ear-clipped triangles (no long slivers). Curved surfaces then get the grid points
        // that lie inside the face (thinned to at most 200 000), none closer than 0.3 grid spacings to the boundary.
        var cdt = new Cdt(tv, ti);
        cdt.LegalizeAll();
        bool wantInterior = !surf.IsPlane;
        if (wantInterior)
        {
            ComputeGrid(bu0, bu1, bv0, bv1);
            var gu = gridU.Where(x => x > bu0 && x < bu1).Distinct().OrderBy(x => x).ToList();
            var gv = gridV.Where(x => x > bv0 && x < bv1).Distinct().OrderBy(x => x).ToList();
            while ((long)gu.Count * gv.Count > 200000) { if (gu.Count >= gv.Count) gu = gu.Where((_, i) => i % 2 == 0).ToList(); else gv = gv.Where((_, i) => i % 2 == 0).ToList(); }
            if (gu.Count > 0 && gv.Count > 0)
            {
                double mu = MinGap(gu, bu0, bu1) * su, mv = MinGap(gv, bv0, bv1) * sv;
                double margin = 0.3 * Math.Min(mu, mv);
                foreach (var u in gu)
                    foreach (var v in gv)
                    {
                        var pu = new Vec2d(u, v);
                        if (!PointInRings(pu, finalRings)) continue;
                        int idx = cdt.Insert(new Vec2d(u * su, v * sv), margin);
                        if (idx >= 0) { uvAll.Add(pu); p3.Add(null); }
                    }
            }
        }
        if (uvAll.Count != cdt.Pts.Count) { _warn.Add("Face triangulation bookkeeping error"); return null; }

        // ---- evaluate ----
        var fm = new FaceMesh();
        int nv = uvAll.Count;
        fm.P.Capacity = nv; fm.N.Capacity = nv;
        var planeN = surf.IsPlane ? surf.NormalAt(0, 0) : default;
        bool zeroNormals = false;
        for (int i = 0; i < nv; i++)
        {
            var uvp = uvAll[i];
            fm.P.Add(p3[i] ?? surf.At(uvp.X, uvp.Y));
            var n = surf.IsPlane ? planeN : surf.NormalAt(uvp.X, uvp.Y);
            if (n.LengthSquared < 0.25) zeroNormals = true;
            fm.N.Add(sense ? n : -n);
        }
        double minArea2 = 0;
        for (int t = 0; t < cdt.TriangleCount; t++)
        {
            int a = cdt.Tri[3 * t], b = cdt.Tri[3 * t + 1], c = cdt.Tri[3 * t + 2];
            var pa = fm.P[a]; var pb = fm.P[b]; var pc = fm.P[c];
            var cr = Vec3d.Cross(pb - pa, pc - pa).Length;
            double s2 = (pb - pa).LengthSquared + (pc - pb).LengthSquared + (pa - pc).LengthSquared;
            if (cr <= 1e-10 * s2 + minArea2) continue; // collapsed (pole) triangle
            // The parameter-space triangles are counter-clockwise, so
            // their 3D normal follows ∂u × ∂v; reverse a reversed face.
            if (sense) { fm.I.Add(a); fm.I.Add(b); fm.I.Add(c); }
            else { fm.I.Add(a); fm.I.Add(c); fm.I.Add(b); }
        }
        if (zeroNormals) FixZeroNormals(fm);
        return fm;
    }

    /// <summary>
    /// Smallest spacing between consecutive grid lines (and the range ends), but at least half the average spacing.
    /// </summary>
    private static double MinGap(List<double> g, double lo, double hi)
    {
        double m = hi - lo;
        double prev = lo;
        foreach (var x in g) { m = Math.Min(m, x - prev); prev = x; }
        m = Math.Min(m, hi - prev);
        return Math.Max(m, (hi - lo) / (g.Count + 1) * 0.5);
    }

    /// <summary>
    /// Replaces degenerate normals (at poles) by the area-weighted average of the adjacent triangles' normals.
    /// </summary>
    private static void FixZeroNormals(FaceMesh fm)
    {
        var acc = new Vec3d[fm.P.Count];
        for (int k = 0; k < fm.I.Count; k += 3)
        {
            var n = Vec3d.Cross(fm.P[fm.I[k + 1]] - fm.P[fm.I[k]], fm.P[fm.I[k + 2]] - fm.P[fm.I[k]]);
            acc[fm.I[k]] += n; acc[fm.I[k + 1]] += n; acc[fm.I[k + 2]] += n;
        }
        for (int i = 0; i < fm.N.Count; i++)
            if (fm.N[i].LengthSquared < 0.25) fm.N[i] = acc[i].Normalized();
    }

    /// <summary>
    /// Polygon normal by Newell's method (robust for slightly non-planar or nearly collinear polygons).
    /// </summary>
    private static Vec3d Newell(List<Vec3d> p)
    {
        double x = 0, y = 0, z = 0;
        for (int i = 0, j = p.Count - 1; i < p.Count; j = i++)
        {
            var a = p[j]; var b = p[i];
            x += (a.Y - b.Y) * (a.Z + b.Z);
            y += (a.Z - b.Z) * (a.X + b.X);
            z += (a.X - b.X) * (a.Y + b.Y);
        }
        return new Vec3d(x, y, z).Normalized();
    }

    /// <summary>Area of a 3D polygon: half the length of Newell's (unnormalised) normal vector.</summary>
    private static double NewellArea(List<Vec3d> p)
    {
        double x = 0, y = 0, z = 0;
        for (int i = 0, j = p.Count - 1; i < p.Count; j = i++)
        {
            var a = p[j]; var b = p[i];
            x += (a.Y - b.Y) * (a.Z + b.Z);
            y += (a.Z - b.Z) * (a.X + b.X);
            z += (a.X - b.X) * (a.Y + b.Y);
        }
        return 0.5 * Math.Sqrt(x * x + y * y + z * z);
    }

    // ------------------------------------------------------------------ polygon construction on periodic surfaces

    /// <summary>
    /// Moves each hole by whole periods (up to 2 either way in u and v) until it lies inside the outer ring; unwrapping
    /// can leave a hole a period away from the outer boundary.
    /// </summary>
    private IEnumerable<Ring> ShiftHoles(Ring outer, List<Ring> holes, double up, double vp)
    {
        foreach (var h in holes)
        {
            if (h.UV.Count < 3) continue;
            var probe = h.UV[0];
            double bestDu = 0, bestDv = 0; bool found = false;
            int ru = up > 0 ? 2 : 0, rv = vp > 0 ? 2 : 0;
            var single = new List<Ring> { outer };
            for (int i = -ru; i <= ru && !found; i++)
                for (int j = -rv; j <= rv && !found; j++)
                {
                    var q = new Vec2d(probe.X + i * up, probe.Y + j * vp);
                    if (PointInRings(q, single)) { bestDu = i * up; bestDv = j * vp; found = true; }
                }
            if (!found) { bestDu = 0; bestDv = 0; }
            var r = new Ring { Outer = false };
            for (int k = 0; k < h.UV.Count; k++) { r.UV.Add(new Vec2d(h.UV[k].X + bestDu, h.UV[k].Y + bestDv)); r.P.Add(h.P[k]); }
            yield return r;
        }
    }

    private static int ConnectorCount(double length, double step) => step > 0 ? Math.Clamp((int)Math.Ceiling(length / step - 1e-9), 1, 2000) : 1;

    /// <summary>Single loop that circles the axis once and bounds a cap that ends in a singular point (pole/apex).</summary>
    private Ring? MakeCap(Surface3 s, Ring loop, bool faceSense, double defl, double ang)
    {
        double up = s.UPeriod;
        int ku = loop.Ku;
        // The side of the loop the pole lies on follows from the loop's direction round the axis and the face's sense.
        double dirV = (ku > 0 ? 1 : -1) * (faceSense ? 1 : -1);
        double vMean = loop.UV.Average(p => p.Y);
        double? pole = null;
        foreach (var sv in s.SingularVs)
        {
            if ((sv - vMean) * dirV <= 1e-9) continue;
            if (pole == null || Math.Abs(sv - vMean) < Math.Abs(pole.Value - vMean)) pole = sv;
        }
        if (pole == null) return null;
        var ring = new Ring { Ku = 0, Kv = 0 };
        for (int i = 0; i < loop.UV.Count; i++) { ring.UV.Add(loop.UV[i]); ring.P.Add(loop.P[i]); }
        var p0 = loop.UV[0];
        double uS = p0.X, uE = p0.X + ku * up, v0 = p0.Y, vP = pole.Value;
        // helper step sizes
        var us = new List<double>(); var vs = new List<double>();
        s.GridLines(Math.Min(uS, uE), Math.Max(uS, uE), Math.Min(v0, vP), Math.Max(v0, vP), defl, ang, us, vs);
        int nv = vs.Count + 1;
        int nu = Math.Max(1, us.Count + 1);
        if (s.Kind is SurfaceKind.Cone) { nv = 1; }
        // Close the polygon in parameter space: from the loop's end along v to the pole
        // line, along it back to the start's u, and back to the start. The triangles on
        // the pole line collapse to a point and are dropped when evaluated.
        ring.UV.Add(new Vec2d(uE, v0)); ring.P.Add(loop.P[0]);
        for (int i = 1; i < nv; i++) { ring.UV.Add(new Vec2d(uE, v0 + (vP - v0) * i / nv)); ring.P.Add(null); }
        for (int i = 0; i <= nu; i++) { ring.UV.Add(new Vec2d(uE + (uS - uE) * i / nu, vP)); ring.P.Add(null); }
        for (int i = nv - 1; i >= 1; i--) { ring.UV.Add(new Vec2d(uS, v0 + (vP - v0) * i / nv)); ring.P.Add(null); }
        return ring;
    }

    /// <summary>Two loops circling the axis in opposite directions (no seam edge): joins them into one closed polygon.</summary>
    private Ring MakeStrip(Surface3 s, Ring a, Ring b, double defl, double ang)
    {
        if (a.Ku < 0) (a, b) = (b, a);
        double up = s.UPeriod;
        var ring = new Ring();
        var a0 = a.UV[0];
        double uAe = a0.X + up;          // end of loop a (start shifted by one period)
        // shift b by whole periods so that its start meets uAe
        double shift = Math.Round((uAe - b.UV[0].X) / up) * up;
        var b0 = new Vec2d(b.UV[0].X + shift, b.UV[0].Y);
        var us = new List<double>(); var vs = new List<double>();
        s.GridLines(a0.X, uAe, Math.Min(a0.Y, b0.Y), Math.Max(a0.Y, b0.Y), defl, ang, us, vs);
        int n = s.Kind is SurfaceKind.Cylinder or SurfaceKind.Cone ? 1 : Math.Max(1, vs.Count + 1);
        for (int i = 0; i < a.UV.Count; i++) { ring.UV.Add(a.UV[i]); ring.P.Add(a.P[i]); }
        ring.UV.Add(new Vec2d(uAe, a0.Y)); ring.P.Add(a.P[0]);
        for (int i = 1; i < n; i++) { double t = (double)i / n; ring.UV.Add(new Vec2d(uAe + (b0.X - uAe) * t, a0.Y + (b0.Y - a0.Y) * t)); ring.P.Add(null); }
        for (int i = 0; i < b.UV.Count; i++) { ring.UV.Add(new Vec2d(b.UV[i].X + shift, b.UV[i].Y)); ring.P.Add(b.P[i]); }
        // b ends one period before its start (drift -1); add its start shifted back
        double uBe = b0.X - up;
        ring.UV.Add(new Vec2d(uBe, b0.Y)); ring.P.Add(b.P[0]);
        for (int i = n - 1; i >= 1; i--) { double t = (double)i / n; ring.UV.Add(new Vec2d(a0.X + (uBe - a0.X) * t, a0.Y + (b0.Y - a0.Y) * t)); ring.P.Add(null); }
        return ring;
    }

    /// <summary>
    /// The whole parameter rectangle of a closed surface as one ring, with its grid lines as boundary samples.
    /// </summary>
    private List<Ring>? FullDomainRings(Surface3 s, double defl, double ang)
    {
        var dom = s.FullDomain;
        if (dom == null) return null;
        var (u0, u1, v0, v1) = dom.Value;
        var us = new List<double>(); var vs = new List<double>();
        s.GridLines(u0, u1, v0, v1, defl, ang, us, vs);
        us.Sort(); vs.Sort();
        if (us.Count == 0) { int n = Math.Max(4, (int)Math.Ceiling((u1 - u0) / Math.Max(0.1, CircleCurve.AngularStep(1, defl, ang)))); for (int i = 1; i < n; i++) us.Add(u0 + (u1 - u0) * i / n); }
        if (vs.Count == 0) { int n = Math.Max(2, (int)Math.Ceiling((v1 - v0) / Math.Max(0.1, ang))); for (int i = 1; i < n; i++) vs.Add(v0 + (v1 - v0) * i / n); }
        var r = new Ring();
        r.UV.Add(new Vec2d(u0, v0)); r.P.Add(null);
        foreach (var u in us) { r.UV.Add(new Vec2d(u, v0)); r.P.Add(null); }
        r.UV.Add(new Vec2d(u1, v0)); r.P.Add(null);
        foreach (var v in vs) { r.UV.Add(new Vec2d(u1, v)); r.P.Add(null); }
        r.UV.Add(new Vec2d(u1, v1)); r.P.Add(null);
        for (int i = us.Count - 1; i >= 0; i--) { r.UV.Add(new Vec2d(us[i], v1)); r.P.Add(null); }
        r.UV.Add(new Vec2d(u0, v1)); r.P.Add(null);
        for (int i = vs.Count - 1; i >= 0; i--) { r.UV.Add(new Vec2d(u0, vs[i])); r.P.Add(null); }
        return new List<Ring> { r };
    }
}
