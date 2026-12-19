using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace TarazedCad.Kernel.Mesh;

public sealed partial class MeshKernel
{
    // ------------------------------------------------------------------ sweep

    /// <summary>
    /// Sweeps a planar profile along a path. The path is turned into a polyline (chord tolerance); at each of its
    /// points ("stations") a copy of the profile is placed, scaled and twisted in proportion to arc length, and
    /// consecutive copies are joined by <see cref="StationBuilder"/>.
    /// </summary>
    /// <remarks>
    /// Perpendicular orientation carries the profile along with a rotation-minimising frame, i.e. it follows the path
    /// without spinning about it; otherwise the profile keeps its orientation and is only translated. With
    /// perpendicular orientation each interior section lies in the plane bisecting the two neighbouring segments; in
    /// both modes it is stretched by 1 / cos(half the turn angle) across the bend (a mitre joint), so the walls keep
    /// their width through the corner.
    /// </remarks>
    public Shape Sweep(PlanarProfile profile, Path3d path, SweepOptions options)
    {
        CheckFinite(options.TwistAngle, options.EndScale);
        if (!(options.EndScale > 1e-6)) throw new KernelException("Sweep end scale must be positive.");
        var pts = path.Polyline(ChordTolerance);
        if (pts.Count < 2) throw new KernelException("Sweep path is empty.");
        bool closed = pts.Count > 3 && pts[0].ApproxEquals(pts[^1], 1e-6);
        if (closed) pts.RemoveAt(pts.Count - 1);
        // Refine the path when the profile twists along it (about 2 degrees per station).
        if (Math.Abs(options.TwistAngle) > 1e-12)
        {
            int needSegs = (int)Math.Ceiling(Math.Abs(options.TwistAngle) / 0.035);
            int segCount0 = closed ? pts.Count : pts.Count - 1;
            double len = 0;
            for (int i = 0; i < segCount0; i++) len += Vec3d.Distance(pts[i], pts[(i + 1) % pts.Count]);
            var refined = new List<Vec3d>();
            for (int i = 0; i < segCount0; i++)
            {
                var a = pts[i]; var bpt = pts[(i + 1) % pts.Count];
                int k = Math.Max(1, (int)Math.Ceiling(needSegs * Vec3d.Distance(a, bpt) / Math.Max(len, 1e-12)));
                for (int j = 0; j < k; j++) refined.Add(Vec3d.Lerp(a, bpt, (double)j / k));
            }
            if (!closed) refined.Add(pts[^1]);
            pts = refined;
        }
        int n = pts.Count;
        int spans = closed ? n : n - 1;
        // Cumulative arc length per station (mm): drives the scale and twist interpolation.
        var cum = new double[n + 1];
        for (int i = 0; i < spans; i++) cum[i + 1] = cum[i] + Vec3d.Distance(pts[i], pts[(i + 1) % n]);
        double total = cum[spans];
        if (total < 1e-9) throw new KernelException("Sweep path has zero length.");
        var dirs = new Vec3d[spans];
        for (int i = 0; i < spans; i++) dirs[i] = (pts[(i + 1) % n] - pts[i]).Normalized();
        var tan = new Vec3d[n];
        for (int i = 0; i < n; i++)
        {
            if (closed) tan[i] = (dirs[(i - 1 + spans) % spans] + dirs[i % spans]).Normalized();
            else if (i == 0) tan[i] = dirs[0];
            else if (i == n - 1) tan[i] = dirs[spans - 1];
            else tan[i] = (dirs[i - 1] + dirs[i]).Normalized();
            if (tan[i].IsZero()) tan[i] = dirs[Math.Min(i, spans - 1)];
        }
        // Start frame (T0, r0, s0): tangent, the profile's X axis made perpendicular to it, and their cross product.
        var frame = profile.Plane;
        var T0 = tan[0];
        var r0 = frame.XDir - T0 * Vec3d.Dot(frame.XDir, T0);
        r0 = r0.LengthSquared < 1e-12 ? T0.AnyPerpendicular() : r0.Normalized();
        var s0 = Vec3d.Cross(T0, r0);
        // Rotation-minimising reference vectors (double reflection).
        // Wang, Jüttler, Zheng and Liu (2008): reflect the reference vector and tangent in the plane
        // perpendicular to the segment (normal v1), then reflect again so the reflected tangent lands on the next
        // station's tangent (v2). Two reflections make a rotation, and this one adds no twist about the path.
        var rr = new Vec3d[n];
        rr[0] = r0;
        for (int i = 0; i + 1 < n; i++)
        {
            var v1 = pts[i + 1] - pts[i]; double c1 = v1.LengthSquared;
            if (c1 < 1e-24) { rr[i + 1] = rr[i]; continue; }
            var rL = rr[i] - v1 * (2.0 / c1 * Vec3d.Dot(v1, rr[i]));
            var tL = tan[i] - v1 * (2.0 / c1 * Vec3d.Dot(v1, tan[i]));
            var v2 = tan[i + 1] - tL; double c2 = v2.LengthSquared;
            rr[i + 1] = c2 < 1e-24 ? rL : rL - v2 * (2.0 / c2 * Vec3d.Dot(v2, rL));
        }
        bool perpendicular = options.Orientation == SweepOrientation.Perpendicular;
        var regions = PolygonizeProfile(profile);
        double extent = ExtentOf(regions.SelectMany(r => r.Loops)) + total;
        var b = new MeshBuilder(WeldTol(new Box3d(Vec3d.Zero, new Vec3d(extent, extent, extent))));
        var p0 = pts[0];
        bool straight = n == 2 && !closed && Math.Abs(options.TwistAngle) < 1e-12 && Math.Abs(options.EndScale - 1) < 1e-12;
        // Per-station mitre info.
        // M = unit direction of the bend in the section plane (dn − dp is perpendicular to the averaged tangent);
        // F = 1 / cos(half turn) = stretch along M. Turns over 160° are refused (the stretch would blow up).
        var mitre = new (Vec3d M, double F)[n];
        for (int i = 0; i < n; i++)
        {
            bool interior = closed || (i > 0 && i < n - 1);
            if (!interior) { mitre[i] = (Vec3d.Zero, 1); continue; }
            var dp = dirs[(i - 1 + spans) % spans]; var dn = dirs[i % spans];
            double cosPhi = Math.Clamp(Vec3d.Dot(dp, dn), -1, 1);
            var m = (dn - dp);
            if (m.LengthSquared < 1e-14) { mitre[i] = (Vec3d.Zero, 1); continue; }
            double half = Math.Acos(cosPhi) * 0.5;
            if (half > MathX.Rad(80)) throw new KernelException("Sweep path turns too sharply for a constant-width sweep.");
            mitre[i] = (m.Normalized(), 1.0 / Math.Cos(half));
        }
        // Face groups: a new group starts at sharp path corners.
        var group = new int[spans];
        int g = 0;
        for (int sp = 0; sp < spans; sp++)
        {
            if (sp > 0 && Vec3d.Dot(dirs[sp - 1], dirs[sp]) < Math.Cos(MathX.Rad(20))) g++;
            group[sp] = g;
        }
        foreach (var (loops, _) in regions)
        {
            var rs = new RingStack { Closed = closed, SpanGroup = group };
            rs.Rings = new Vec3d[n][][];
            var rel = loops.Select(l => l.Pts.Select(p => frame.PointAt(p) - p0).ToArray()).ToArray();
            for (int i = 0; i < n; i++)
            {
                double sfrac = cum[i] / total;
                double scale = MathX.Lerp(1.0, options.EndScale, sfrac);
                double twist = options.TwistAngle * sfrac;
                var Ti = tan[i]; var ri = rr[i]; var si = Vec3d.Cross(Ti, ri);
                var mi = mitre[i];
                // Profile point relative to the path start: scale, carry from the start frame into this station's
                // frame (perpendicular only), twist about the tangent, mitre-stretch, then place at the station.
                rs.Rings[i] = rel.Select(ring => ring.Select(v =>
                {
                    var w = v * scale;
                    if (perpendicular)
                    {
                        double a = Vec3d.Dot(w, T0), bb = Vec3d.Dot(w, r0), c = Vec3d.Dot(w, s0);
                        w = Ti * a + ri * bb + si * c;
                    }
                    if (Math.Abs(twist) > 1e-12) w = Vec3d.RotateAround(w, Ti, twist);
                    if (mi.F != 1) w += mi.M * ((mi.F - 1) * Vec3d.Dot(w, mi.M));
                    return pts[i] + w;
                }).ToArray()).ToArray();
            }
            rs.EdgeSeg = loops.Select(l => l.EdgeSeg.ToArray()).ToArray();
            if (!closed)
            {
                rs.Cap0 = loops.Select(l => l.Pts.ToArray()).ToArray();
                rs.Cap1 = rs.Cap0;
            }
            var lc = loops;
            // Only a plain straight sweep (two stations, no twist or scale) has analytic side faces: profile lines
            // become planes (outward normal = the segment direction turned clockwise in the profile plane, outward
            // for a counter-clockwise outer loop) and arcs/circles become cylinders along the sweep direction.
            rs.FaceFor = (li, seg, gr, sp) =>
            {
                if (!straight) return FaceInfo.Other();
                switch (lc[li].Segs[seg])
                {
                    case LineSeg2d ls:
                        {
                            var d = (ls.B - ls.A).Normalized();
                            return FaceInfo.Plane(frame.PointAt(ls.A), frame.VectorAt(new Vec2d(d.Y, -d.X)));
                        }
                    case ArcSeg2d a: return FaceInfo.Cylinder(frame.PointAt(a.Center), T0, a.Radius);
                    case CircleSeg2d c: return FaceInfo.Cylinder(frame.PointAt(c.Center), T0, c.Radius);
                    default: return FaceInfo.Other();
                }
            };
            StationBuilder.Add(b, rs);
        }
        return b.Build(this);
    }

    // ------------------------------------------------------------------ loft

    /// <summary>
    /// Skins a solid through two or more planar sections. Each section is polygonised, all rings of one loop are given
    /// the same point count and aligned start points, and intermediate rings are interpolated (straight between
    /// sections when ruled or with only two sections, otherwise a Catmull–Rom curve through the sections).
    /// </summary>
    public Shape Loft(IReadOnlyList<PlanarProfile> sections, LoftOptions options)
    {
        if (sections.Count < 2) throw new KernelException("Loft needs at least two sections.");
        if (options.Closed && sections.Count < 3) throw new KernelException("A closed loft needs at least three sections.");
        var matched = LoftSections.Match(sections);
        int ns = matched.Count;
        var frames = matched.Select(m => m.Plane).ToArray();
        // Every region is lofted as its own lump; inside a region the outer loop and each hole form a chain of rings.
        var lumps = new List<RingStack>();
        var box = Box3d.Empty;
        for (int r = 0; r < matched[0].Regions.Count; r++)
        {
            int nLoops = 1 + matched[0].Regions[r].Holes.Count;
            var chains = new List<Vec3d[]>[nLoops];
            var outerNormal = new Vec3d[ns];
            var segs = new int[nLoops][];
            for (int l = 0; l < nLoops; l++)
            {
                var pts = new List<Vec3d>[ns];
                List<int> seg0 = new();
                for (int i = 0; i < ns; i++)
                {
                    var reg = matched[i].Regions[r];
                    var loop = l == 0 ? reg.Outer : reg.Holes[l - 1];
                    var lp = LoopPoly.Polygonize(loop, ChordTolerance);
                    if (lp.Count < 3) throw new KernelException($"Loft section {i + 1} is degenerate.");
                    pts[i] = lp.Pts.Select(p => frames[i].PointAt(p)).ToList();
                    if (i == 0) seg0 = lp.EdgeSeg.ToList();
                }
                // Orientation: each outer ring agrees with the previous section's, each hole runs against its own outer.
                for (int i = 0; i < ns; i++)
                {
                    bool reverse = l == 0 ? i > 0 && Vec3d.Dot(Newell(pts[i]), outerNormal[i - 1]) < 0
                                          : Vec3d.Dot(Newell(pts[i]), outerNormal[i]) > 0;
                    if (reverse)
                    {
                        pts[i].Reverse();
                        if (i == 0) seg0 = ReverseEdgeSegs(seg0);
                    }
                    if (l == 0) outerNormal[i] = Newell(pts[i]);
                }
                var stations = Stations(pts, ref seg0, options);
                chains[l] = stations;
                segs[l] = seg0.ToArray();
            }
            int stCount = chains[0].Count;
            var rs = new RingStack { Closed = options.Closed };
            int nSpans = options.Closed ? stCount : stCount - 1;
            bool smooth = !options.Ruled && ns >= 3;
            rs.SpanGroup = Enumerable.Range(0, nSpans).Select(sp => smooth ? 0 : sp).ToArray();
            rs.Rings = Enumerable.Range(0, stCount).Select(k => chains.Select(c => c[k]).ToArray()).ToArray();
            rs.EdgeSeg = segs;
            if (!options.Closed)
            {
                rs.Cap0 = CapLoops(rs.Rings[0], frames[0]);
                rs.Cap1 = CapLoops(rs.Rings[^1], frames[ns - 1]);
            }
            rs.FaceFor = (l, sgi, gr, sp) => FaceInfo.Other();
            foreach (var st in rs.Rings) foreach (var ring in st) foreach (var p in ring) box.Add(p);
            lumps.Add(rs);
        }
        double extent = box.IsEmpty ? 1 : box.Diagonal;
        var b = new MeshBuilder(WeldTol(new Box3d(Vec3d.Zero, new Vec3d(extent, extent, extent))));
        foreach (var rs in lumps) StationBuilder.Add(b, rs);
        return b.Build(this);
    }

    /// <summary>Newell's normal of a 3D polygon: Σ pᵢ × pᵢ₊₁ = twice
    /// the area times the unit normal (right-hand rule).</summary>
    private static Vec3d Newell(IReadOnlyList<Vec3d> p)
    {
        Vec3d nrm = Vec3d.Zero;
        for (int i = 0; i < p.Count; i++) nrm += Vec3d.Cross(p[i], p[(i + 1) % p.Count]);
        return nrm;
    }

    /// <summary>Edge segment ids after reversing a ring: edge j of the reversed ring is edge n-2-j of the original.</summary>
    private static List<int> ReverseEdgeSegs(List<int> segs)
    {
        int n = segs.Count;
        return Enumerable.Range(0, n).Select(j => segs[((n - 2 - j) % n + n) % n]).ToList();
    }

    /// <summary>
    /// Resamples one chain of loft rings (one ring per section) to equal point counts, aligns their start points and
    /// interpolates the stations (Catmull-Rom through the sections unless ruled).
    /// </summary>
    private static List<Vec3d[]> Stations(List<Vec3d>[] pts, ref List<int> segs, LoftOptions options)
    {
        int ns = pts.Length;
        // Equal point counts: rings with fewer points get the midpoint of their longest edge inserted until they reach
        // the largest count N (only section 0 tracks which profile edge each point belongs to).
        int N = pts.Max(p => p.Count);
        for (int i = 0; i < ns; i++)
        {
            var list = pts[i];
            var sg = i == 0 ? segs : new List<int>(Enumerable.Repeat(0, list.Count));
            while (list.Count < N)
            {
                int best = 0; double bl = -1;
                for (int k = 0; k < list.Count; k++)
                {
                    double l = Vec3d.Distance(list[k], list[(k + 1) % list.Count]);
                    if (l > bl + 1e-12) { bl = l; best = k; }
                }
                list.Insert(best + 1, (list[best] + list[(best + 1) % list.Count]) * 0.5);
                sg.Insert(best + 1, sg[best]);
            }
        }
        // Start-point alignment: rotate each ring's start (cyclic shift) to minimise the sum of
        // squared distances to the previous ring, which avoids a twisted skin. O(N²) per section.
        for (int i = 1; i < ns; i++)
        {
            var p = pts[i - 1]; var q = pts[i];
            int bestShift = 0; double bc = double.MaxValue;
            for (int s = 0; s < N; s++)
            {
                double c = 0;
                for (int j = 0; j < N; j++) c += Vec3d.DistanceSquared(q[(j + s) % N], p[j]);
                if (c < bc - 1e-12) { bc = c; bestShift = s; }
            }
            if (bestShift != 0) pts[i] = Enumerable.Range(0, N).Select(j => q[(j + bestShift) % N]).ToList();
        }
        var stations = new List<Vec3d[]>();
        bool smooth = !options.Ruled && ns >= 3;
        int sub = smooth ? 8 : 1;
        int spanCount = options.Closed ? ns : ns - 1;
        for (int sp = 0; sp < spanCount; sp++)
        {
            for (int k = 0; k < sub; k++)
            {
                double u = (double)k / sub;
                var st = new Vec3d[N];
                for (int j = 0; j < N; j++)
                {
                    if (k == 0 || !smooth) st[j] = pts[sp][j];
                    else
                    {
                        // Control point idx of the spline for ring point j; past the first or last section a
                        // phantom point is reflected (2 P0 − P1) so the curve ends with a natural tangent.
                        Vec3d P(int idx)
                        {
                            if (options.Closed) return pts[((idx % ns) + ns) % ns][j];
                            if (idx < 0) return pts[0][j] * 2 - pts[1][j];
                            if (idx >= ns) return pts[ns - 1][j] * 2 - pts[ns - 2][j];
                            return pts[idx][j];
                        }
                        st[j] = CatmullRom(P(sp - 1), P(sp), P(sp + 1), P(sp + 2), u);
                    }
                }
                stations.Add(st);
            }
        }
        if (!options.Closed) stations.Add(pts[ns - 1].ToArray());
        return stations;
    }

    /// <summary>Cap coordinates for all loops of a station: one consistent 2D map, outer counter-clockwise.</summary>
    private static Vec2d[][] CapLoops(Vec3d[][] loops, Frame3d frame)
    {
        var p = loops.Select(l => l.Select(frame.ToLocal).ToArray()).ToArray();
        if (Polygon2d.SignedArea(p[0]) < 0) p = p.Select(l => l.Select(q => new Vec2d(-q.X, q.Y)).ToArray()).ToArray();
        return p;
    }

    private static Vec2d[] Cap2D(Vec3d[] ring, Frame3d frame)
    {
        var p = ring.Select(frame.ToLocal).ToArray();
        if (Polygon2d.SignedArea(p) < 0) p = p.Select(q => new Vec2d(-q.X, q.Y)).ToArray();
        return p;
    }

    /// <summary>Uniform Catmull–Rom spline between p1 (u = 0) and p2 (u = 1); passes through every section.</summary>
    private static Vec3d CatmullRom(Vec3d p0, Vec3d p1, Vec3d p2, Vec3d p3, double u)
    {
        double u2 = u * u, u3 = u2 * u;
        return (p1 * 2 + (p2 - p0) * u + (p0 * 2 - p1 * 5 + p2 * 4 - p3) * u2 + (p1 * 3 - p0 - p2 * 3 + p3) * u3) * 0.5;
    }
}
