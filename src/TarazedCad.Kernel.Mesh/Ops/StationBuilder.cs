using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace TarazedCad.Kernel.Mesh;

/// <summary>Polygonised planar loop that remembers which source curve segment each polygon edge came from.</summary>
internal sealed class LoopPoly
{
    public List<Vec2d> Pts = new();
    /// <summary>EdgeSeg[i] = index of the source segment of edge Pts[i] -> Pts[(i+1)%n].</summary>
    public List<int> EdgeSeg = new();
    public List<Curve2d> Segs = new();
    public int Count => Pts.Count;

    public static LoopPoly Polygonize(Loop2d loop, double tol)
    {
        var lp = new LoopPoly();
        lp.Segs.AddRange(loop.Segments);
        for (int s = 0; s < loop.Segments.Count; s++)
        {
            var pl = loop.Segments[s].Polyline(EffectiveTol(loop.Segments[s], tol));
            for (int i = 0; i < pl.Count - 1; i++)
            {
                if (lp.Pts.Count > 0 && lp.Pts[^1].ApproxEquals(pl[i], 1e-12)) { lp.EdgeSeg[^1] = s; continue; }
                lp.Pts.Add(pl[i]); lp.EdgeSeg.Add(s);
            }
        }
        // Drop zero-length closing edge.
        while (lp.Pts.Count > 1 && lp.Pts[0].ApproxEquals(lp.Pts[^1], 1e-12)) { lp.Pts.RemoveAt(lp.Pts.Count - 1); lp.EdgeSeg.RemoveAt(lp.EdgeSeg.Count - 1); }
        return lp;
    }

    /// <summary>
    /// Chord tolerance for one segment: circular pieces are also limited to <see cref="MeshKernel.MaxArcStep"/> per
    /// facet so small holes and bosses keep their area/volume within ~0.15 %.
    /// </summary>
    internal static double EffectiveTol(Curve2d seg, double tol)
    {
        double r = seg switch { ArcSeg2d a => a.Radius, CircleSeg2d c => c.Radius, _ => 0 };
        return r > 0 ? Math.Max(1e-9, Math.Min(tol, r * (1 - Math.Cos(MeshKernel.MaxArcStep / 2)))) : tol;
    }

    public double SignedArea() => Polygon2d.SignedArea(Pts);

    private static Vec2d LeftNormal(Curve2d seg, Vec2d p, Vec2d chordA, Vec2d chordB)
    {
        switch (seg)
        {
            case ArcSeg2d a:
                {
                    var n = (a.Center - p).Normalized();
                    return a.Sweep >= 0 ? n : -n;
                }
            case CircleSeg2d c:
                {
                    var n = (c.Center - p).Normalized();
                    return c.Clockwise ? -n : n;
                }
            default:
                return (chordB - chordA).Normalized().Perp();
        }
    }

    /// <summary>Offsets the loop toward its left side (material side) by distance d with mitred corners.</summary>
    /// <remarks>
    /// At each vertex, nb and na are the left normals of the incoming and outgoing edges (for arcs, the radial
    /// direction at the vertex). The mitre point p + (nb + na) d / (1 + nb·na) lies at distance d from both offset
    /// edges; a denominator near 0 means the edges nearly fold back on each other (a hairpin turn).
    /// </remarks>
    public List<Vec2d> Offset(double d)
    {
        int n = Pts.Count;
        var res = new List<Vec2d>(n);
        for (int k = 0; k < n; k++)
        {
            int kp = (k - 1 + n) % n, kn = (k + 1) % n;
            var p = Pts[k];
            var nb = LeftNormal(Segs[EdgeSeg[kp]], p, Pts[kp], p);
            var na = LeftNormal(Segs[EdgeSeg[k]], p, p, Pts[kn]);
            double den = 1 + Vec2d.Dot(nb, na);
            if (den < 1e-3) throw new KernelException("Taper offset collapses a sharp corner of the profile.");
            res.Add(p + (nb + na) * (d / den));
        }
        return res;
    }

    /// <summary>True if the polygon list (all loops of one region) has any crossing between non-adjacent edges.</summary>
    public static bool SelfIntersects(IReadOnlyList<List<Vec2d>> loops)
    {
        var segs = new List<(Vec2d a, Vec2d b, int loop, int idx, int n)>();
        for (int l = 0; l < loops.Count; l++)
            for (int i = 0; i < loops[l].Count; i++)
                segs.Add((loops[l][i], loops[l][(i + 1) % loops[l].Count], l, i, loops[l].Count));
        for (int i = 0; i < segs.Count; i++)
            for (int j = i + 1; j < segs.Count; j++)
            {
                var s = segs[i]; var t = segs[j];
                if (s.loop == t.loop)
                {
                    int d = Math.Abs(s.idx - t.idx);
                    if (d == 1 || d == s.n - 1) continue;
                }
                if (Cross(s.a, s.b, t.a, t.b)) return true;
            }
        return false;
    }

    /// <summary>Proper crossing: each segment's end points lie strictly
    /// on opposite sides of the other (relative tolerance).</summary>
    private static bool Cross(Vec2d p1, Vec2d p2, Vec2d q1, Vec2d q2)
    {
        double scale = Math.Max(1e-12, Math.Max((p2 - p1).Length, (q2 - q1).Length));
        double eps = 1e-9 * scale * scale;
        double d1 = Vec2d.Cross(q2 - q1, p1 - q1), d2 = Vec2d.Cross(q2 - q1, p2 - q1);
        double d3 = Vec2d.Cross(p2 - p1, q1 - p1), d4 = Vec2d.Cross(p2 - p1, q2 - p1);
        return ((d1 > eps && d2 < -eps) || (d1 < -eps && d2 > eps)) && ((d3 > eps && d4 < -eps) || (d3 < -eps && d4 > eps));
    }
}

/// <summary>One closed lump described as stacked rings of corresponding points.</summary>
internal sealed class RingStack
{
    /// <summary>Positions [station][loop][point].</summary>
    public Vec3d[][][] Rings = Array.Empty<Vec3d[][]>();
    /// <summary>Segment id of each polygon edge [loop][edge] (shared by all stations).</summary>
    public int[][] EdgeSeg = Array.Empty<int[]>();
    /// <summary>2D coordinates for the start and end caps [loop][point] (outer loops CCW, holes CW); null = no cap.</summary>
    public Vec2d[][]? Cap0, Cap1;
    /// <summary>The last station connects back to the first (no caps).</summary>
    public bool Closed;
    /// <summary>Face group of each span (spans with different groups never share a face id); null = all in group 0.</summary>
    public int[]? SpanGroup;
    /// <summary>Face metadata for (loop, segment, spanGroup, firstSpanOfGroup).</summary>
    public Func<int, int, int, int, FaceInfo> FaceFor = (l, s, g, sp) => FaceInfo.Other();
}

/// <summary>Turns a <see cref="RingStack"/> into triangles: side
/// quads between consecutive stations plus end caps.</summary>
internal static class StationBuilder
{
    /// <summary>
    /// Adds the lump to the builder. Side quads run (a,b) along each loop edge and (a,d) along increasing station;
    /// caps are triangulated in 2D, so the lump's orientation follows from the sign of its volume (callers rely on
    /// <see cref="MeshBuilder.Build"/> flipping inside-out lumps).
    /// </summary>
    public static void Add(MeshBuilder b, RingStack rs)
    {
        b.BeginLump();
        int ns = rs.Rings.Length;
        int nl = rs.Rings[0].Length;
        var ids = new int[ns][][];
        for (int k = 0; k < ns; k++)
        {
            ids[k] = new int[nl][];
            for (int l = 0; l < nl; l++)
            {
                var pts = rs.Rings[k][l];
                ids[k][l] = new int[pts.Length];
                for (int i = 0; i < pts.Length; i++) ids[k][l][i] = b.AddVertex(pts[i]);
            }
        }
        int spans = rs.Closed ? ns : ns - 1;
        // One face per (loop, source segment, span group): all polygon edges that came from one profile curve form a
        // single side face along a smooth stretch of the path, and a sharp path corner starts new faces.
        var faceMap = new Dictionary<(int, int, int), int>();
        for (int l = 0; l < nl; l++)
        {
            int n = rs.Rings[0][l].Length;
            for (int e = 0; e < n; e++)
            {
                int seg = rs.EdgeSeg[l][e];
                for (int sp = 0; sp < spans; sp++)
                {
                    int g = rs.SpanGroup?[sp] ?? 0;
                    var key = (l, seg, g);
                    if (!faceMap.TryGetValue(key, out var f))
                    {
                        f = b.AddFace(rs.FaceFor(l, seg, g, sp));
                        faceMap[key] = f;
                    }
                    int k2 = (sp + 1) % ns;
                    int e2 = (e + 1) % n;
                    b.AddQuad(ids[sp][l][e], ids[sp][l][e2], ids[k2][l][e2], ids[k2][l][e], f);
                }
            }
        }
        if (!rs.Closed)
        {
            if (rs.Cap0 != null) AddCap(b, rs.Cap0, ids[0], true);
            if (rs.Cap1 != null) AddCap(b, rs.Cap1, ids[ns - 1], false);
        }
    }

    private static void AddCap(MeshBuilder b, Vec2d[][] cap, int[][] ids, bool flip)
    {
        var loops = new List<IReadOnlyList<PolyVertex>>();
        for (int l = 0; l < cap.Length; l++)
        {
            var pv = new List<PolyVertex>(cap[l].Length);
            for (int i = 0; i < cap[l].Length; i++) pv.Add(new PolyVertex(cap[l][i], ids[l][i]));
            loops.Add(pv);
        }
        int f = b.AddFace(FaceInfo.Plane(Vec3d.Zero, Vec3d.UnitZ));
        if (!b.AddRegion2D(loops, f, flip)) throw new KernelException("Could not triangulate the end cap of the profile (self-intersecting or degenerate loops).");
    }
}
