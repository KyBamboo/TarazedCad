using System.Globalization;
using System.Text;
using TarazedCad.Geometry;
using TarazedCad.Imaging;
using TarazedCad.Mathematics;

namespace TarazedCad.Step;

/// <summary>One body handed to <see cref="StepWriter"/>: a closed (or open) triangle mesh placed by <see cref="Transform"/>.</summary>
public sealed record StepWriteBody(string Name, ShapeMesh Mesh, ColorRgba? Color, Mat4d Transform);

/// <summary>
/// AP214 (AUTOMOTIVE_DESIGN) writer. Every body becomes one product holding a FACETED_BREP: coplanar adjacent
/// triangles of the same mesh face are merged into one planar FACE_SURFACE (outer bound plus holes as POLY_LOOPs).
/// Several bodies (or a placed body) are wrapped in an assembly with NEXT_ASSEMBLY_USAGE_OCCURRENCE and
/// ITEM_DEFINED_TRANSFORMATION placements. Colours become STYLED_ITEMs on solids and faces.
/// </summary>
public static class StepWriter
{
    public static void Write(string path, IReadOnlyList<StepWriteBody> bodies, string? author = null, string? organization = null)
    {
        ArgumentNullException.ThrowIfNull(bodies);
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read, 1 << 20);
        using var sw = new StreamWriter(fs, new UTF8Encoding(false), 1 << 20) { NewLine = "\n" };
        new Emitter(sw).Run(Path.GetFileName(path), Path.GetFileNameWithoutExtension(path), bodies, author, organization);
    }

    // ------------------------------------------------------------------------------------------------

    /// <summary>The mesh writer: the shared <see cref="StepEmitter"/> plus faceted bodies and a one-level assembly.</summary>
    private sealed class Emitter : StepEmitter
    {
        public Emitter(StreamWriter w) : base(w) { }

        public void Run(string fileName, string rootName, IReadOnlyList<StepWriteBody> bodiesIn, string? author, string? organization)
        {
            Begin(fileName, author, organization);
            long prodCtx = ProductContext, pdCtx = DefinitionContext;

            // Placements that cannot be expressed as an axis system (scale, mirror) are baked into the mesh.
            var bodies = new List<(string Name, ShapeMesh Mesh, ColorRgba? Color, Mat4d Placement)>();
            foreach (var b in bodiesIn)
            {
                var m = b.Transform;
                if (m.IsRigid) bodies.Add((b.Name, b.Mesh, b.Color, m));
                else bodies.Add((b.Name, b.Mesh.Transformed(m), b.Color, Mat4d.Identity));
            }
            // One body at the origin is written as a plain part; anything
            // else becomes an assembly with one occurrence per body.
            bool assembly = bodies.Count != 1 || !bodies[0].Placement.ApproxEquals(Mat4d.Identity, 1e-12);
            if (bodies.Count == 1 && assembly)
            {
                // a single placed body: bake the placement so the file stays a plain part
                var b0 = bodies[0];
                bodies[0] = (b0.Name, b0.Mesh.Transformed(b0.Placement), b0.Color, Mat4d.Identity);
                assembly = false;
            }

            var parts = new List<(long Pd, long Rep, long OriginAxis)>();
            foreach (var b in bodies)
                parts.Add(WriteProduct(b.Name, b.Mesh, b.Color, prodCtx, pdCtx));

            if (assembly)
            {
                // Assembly: a root product whose SHAPE_REPRESENTATION holds one axis placement per
                // body. Each body is a NEXT_ASSEMBLY_USAGE_OCCURRENCE in the root, placed by
                // ITEM_DEFINED_TRANSFORMATION(part origin, placement in the root) through a
                // CONTEXT_DEPENDENT_SHAPE_REPRESENTATION (the usual AP214 form of assembly placements).
                long rootProd = Ent($"PRODUCT({Str(rootName)},{Str(rootName)},'',(#{prodCtx}))");
                Ent($"PRODUCT_RELATED_PRODUCT_CATEGORY('assembly',$,(#{rootProd}))");
                long rootPdf = Ent($"PRODUCT_DEFINITION_FORMATION('','',#{rootProd})");
                long rootPd = Ent($"PRODUCT_DEFINITION('design','',#{rootPdf},#{pdCtx})");
                long rootPds = Ent($"PRODUCT_DEFINITION_SHAPE('','',#{rootPd})");
                long rootAxis = Axis(Vec3d.Zero, Vec3d.UnitZ, Vec3d.UnitX);
                var placementAxes = new List<long>();
                foreach (var b in bodies)
                {
                    var m = b.Placement;
                    placementAxes.Add(Axis(m.Translation, m.AxisZ.Normalized(), m.AxisX.Normalized()));
                }
                var items = new StringBuilder($"#{rootAxis}");
                foreach (var pa in placementAxes) items.Append($",#{pa}");
                long rootRep = Ent($"SHAPE_REPRESENTATION({Str(rootName)},({items}),#{Context})");
                Ent($"SHAPE_DEFINITION_REPRESENTATION(#{rootPds},#{rootRep})");
                for (int i = 0; i < bodies.Count; i++)
                {
                    long nauo = Ent($"NEXT_ASSEMBLY_USAGE_OCCURRENCE('{i + 1}',{Str(bodies[i].Name)},'',#{rootPd},#{parts[i].Pd},$)");
                    long pds = Ent($"PRODUCT_DEFINITION_SHAPE('Placement','Placement of an item',#{nauo})");
                    long idt = Ent($"ITEM_DEFINED_TRANSFORMATION('','',#{parts[i].OriginAxis},#{placementAxes[i]})");
                    long rr = Ent($"( REPRESENTATION_RELATIONSHIP('','',#{parts[i].Rep},#{rootRep}) REPRESENTATION_RELATIONSHIP_WITH_TRANSFORMATION(#{idt}) SHAPE_REPRESENTATION_RELATIONSHIP() )");
                    Ent($"CONTEXT_DEPENDENT_SHAPE_REPRESENTATION(#{rr},#{pds})");
                }
            }
            End();
        }

        /// <summary>
        /// One part: PRODUCT → PRODUCT_DEFINITION_FORMATION → PRODUCT_DEFINITION → PRODUCT_DEFINITION_SHAPE →
        /// SHAPE_DEFINITION_REPRESENTATION → FACETED_BREP_SHAPE_REPRESENTATION (closed mesh) or
        /// MANIFOLD_SURFACE_SHAPE_REPRESENTATION (open). Its STYLED_ITEMs are collected in a
        /// MECHANICAL_DESIGN_GEOMETRIC_PRESENTATION_REPRESENTATION.
        /// </summary>
        private (long Pd, long Rep, long OriginAxis) WriteProduct(string name, ShapeMesh mesh, ColorRgba? color, long prodCtx, long pdCtx)
        {
            long prod = Ent($"PRODUCT({Str(name)},{Str(name)},'',(#{prodCtx}))");
            Ent($"PRODUCT_RELATED_PRODUCT_CATEGORY('part',$,(#{prod}))");
            long pdf = Ent($"PRODUCT_DEFINITION_FORMATION('','',#{prod})");
            long pd = Ent($"PRODUCT_DEFINITION('design','',#{pdf},#{pdCtx})");
            long pds = Ent($"PRODUCT_DEFINITION_SHAPE('','',#{pd})");
            long origin = Axis(Vec3d.Zero, Vec3d.UnitZ, Vec3d.UnitX);

            var brep = new FacetedBrep(this, mesh);
            var styled = new List<long>();
            long solid = brep.Write(name, color, styled, out bool closed);
            long rep;
            if (closed)
                rep = Ent($"FACETED_BREP_SHAPE_REPRESENTATION('',(#{origin},#{solid}),#{Context})");
            else
                rep = Ent($"MANIFOLD_SURFACE_SHAPE_REPRESENTATION('',(#{origin},#{solid}),#{Context})");
            Ent($"SHAPE_DEFINITION_REPRESENTATION(#{pds},#{rep})");
            if (styled.Count > 0)
                Ent($"MECHANICAL_DESIGN_GEOMETRIC_PRESENTATION_REPRESENTATION('',({string.Join(",", styled.Select(s => "#" + s))}),#{Context})");
            return (pd, rep, origin);
        }

        // --------------------------------------------------------------------------------------------

        /// <summary>
        /// A triangle mesh as a FACETED_BREP (closed) or SHELL_BASED_SURFACE_MODEL (open) of planar faces.
        /// </summary>
        private sealed class FacetedBrep
        {
            private readonly Emitter _e;
            private readonly ShapeMesh _m;
            public FacetedBrep(Emitter e, ShapeMesh m) { _e = e; _m = m; }

            private sealed class Tri { public int A, B, C; public int Face; public Vec3d N; public double D; }

            public long Write(string name, ColorRgba? color, List<long> styled, out bool closed)
            {
                // ---- weld vertices ----
                var bb = _m.Bounds();
                double diag = bb.IsEmpty ? 1.0 : Math.Max(bb.Diagonal, 1e-9);
                // Vertices are welded on a grid of 1e-9 of the mesh size,
                // so triangles of different mesh faces share corners.
                double q = Math.Max(diag * 1e-9, 1e-9);
                var map = new Dictionary<(long, long, long), int>();
                var wpos = new List<Vec3d>();
                var vmap = new int[_m.Positions.Count];
                for (int i = 0; i < vmap.Length; i++)
                {
                    var p = _m.Positions[i];
                    var key = ((long)Math.Round(p.X / q), (long)Math.Round(p.Y / q), (long)Math.Round(p.Z / q));
                    if (!map.TryGetValue(key, out int id)) { id = wpos.Count; wpos.Add(p); map[key] = id; }
                    vmap[i] = id;
                }
                // ---- triangles ----
                var tris = new List<Tri>(_m.TriangleCount);
                for (int t = 0; t < _m.TriangleCount; t++)
                {
                    int a = vmap[_m.Indices[3 * t]], b = vmap[_m.Indices[3 * t + 1]], c = vmap[_m.Indices[3 * t + 2]];
                    if (a == b || b == c || a == c) continue;
                    var n = Vec3d.Cross(wpos[b] - wpos[a], wpos[c] - wpos[a]);
                    double len = n.Length;
                    if (len < 1e-14 * diag * diag) continue;
                    n /= len;
                    tris.Add(new Tri { A = a, B = b, C = c, Face = t < _m.TriangleFace.Count ? _m.TriangleFace[t] : -1, N = n, D = Vec3d.Dot(n, wpos[a]) });
                }
                // ---- group coplanar neighbours of the same mesh face ----
                // Union-find (with path halving): two triangles join when they share an
                // edge in opposite directions, belong to the same mesh face and lie in one
                // plane (normals within 1e-10, plane offsets within 1e-7 of the size).
                var parent = new int[tris.Count];
                for (int i = 0; i < parent.Length; i++) parent[i] = i;
                int Find(int x) { while (parent[x] != x) { parent[x] = parent[parent[x]]; x = parent[x]; } return x; }
                var directed = new Dictionary<long, int>(tris.Count * 3, LongComparer.Instance);
                static long Key(int a, int b) => ((long)a << 32) | (uint)b;
                for (int i = 0; i < tris.Count; i++)
                {
                    var t = tris[i];
                    directed[Key(t.A, t.B)] = i; directed[Key(t.B, t.C)] = i; directed[Key(t.C, t.A)] = i;
                }
                double flat = 1e-7 * diag;
                for (int i = 0; i < tris.Count; i++)
                {
                    var t = tris[i];
                    foreach (var (a, b) in new[] { (t.A, t.B), (t.B, t.C), (t.C, t.A) })
                    {
                        if (!directed.TryGetValue(Key(b, a), out int j)) continue;
                        var u = tris[j];
                        if (u.Face != t.Face) continue;
                        if (Vec3d.Dot(t.N, u.N) < 1 - 1e-10) continue;
                        if (Math.Abs(t.D - u.D) > flat) continue;
                        int ri = Find(i), rj = Find(j);
                        if (ri != rj) parent[ri] = rj;
                    }
                }
                var groups = new Dictionary<int, List<int>>();
                for (int i = 0; i < tris.Count; i++)
                {
                    int r = Find(i);
                    if (!groups.TryGetValue(r, out var l)) groups[r] = l = new List<int>();
                    l.Add(i);
                }

                // ---- closedness ----
                // Closed when every directed edge has its twin (each edge used once in each direction).
                closed = true;
                foreach (var kv in directed) { int a = (int)(kv.Key >> 32), b = (int)(kv.Key & 0xFFFFFFFF); if (!directed.ContainsKey(Key(b, a))) { closed = false; break; } }

                // ---- emit points (only used vertices) ----
                var pid = new long[wpos.Count];
                var faceIds = new List<long>();
                long Pt(int v) { if (pid[v] == 0) pid[v] = _e.Point(wpos[v]); return pid[v]; }

                var faceStyleItems = new List<(long Face, ColorRgba Color)>();
                foreach (var g in groups.Values)
                {
                    var tri0 = tris[g[0]];
                    var gset = new HashSet<int>(g);
                    // boundary half-edges of the group
                    // Boundary half-edges of the group: those whose twin is not in the group.
                    var outgoing = new Dictionary<int, List<(int From, int To)>>();
                    foreach (var ti in g)
                    {
                        var t = tris[ti];
                        foreach (var (a, b) in new[] { (t.A, t.B), (t.B, t.C), (t.C, t.A) })
                        {
                            if (directed.TryGetValue(Key(b, a), out int j) && gset.Contains(j)) continue;
                            if (!outgoing.TryGetValue(a, out var l)) outgoing[a] = l = new List<(int, int)>();
                            l.Add((a, b));
                        }
                    }
                    // average normal of the group
                    Vec3d n = Vec3d.Zero; double areaSum = 0;
                    foreach (var ti in g)
                    {
                        var t = tris[ti];
                        var c = Vec3d.Cross(wpos[t.B] - wpos[t.A], wpos[t.C] - wpos[t.A]);
                        n += c; areaSum += c.Length;
                    }
                    n = n.Normalized();
                    if (n.IsZero()) continue;
                    var loops = TraceLoops(outgoing, wpos, n);
                    if (loops.Count == 0) continue;
                    // area of each loop projected on n
                    var info = loops.Select(l => (Loop: l, Area: ProjectedArea(l, wpos, n))).ToList();
                    // Loops running counter-clockwise about the group normal (positive projected area) are outer
                    // boundaries, clockwise ones holes; each hole goes to the outer loop that contains it.
                    var outers = info.Where(x => x.Area > 0).OrderByDescending(x => x.Area).ToList();
                    var holes = info.Where(x => x.Area < 0).ToList();
                    if (outers.Count == 0) continue;
                    var holeOwner = new List<(List<int> Loop, double Area)>[outers.Count];
                    for (int k = 0; k < outers.Count; k++) holeOwner[k] = new();
                    foreach (var h in holes)
                    {
                        int owner = 0;
                        if (outers.Count > 1)
                        {
                            owner = -1;
                            for (int k = outers.Count - 1; k >= 0 && owner < 0; k--)
                                if (PointInLoop(wpos[h.Loop[0]], outers[k].Loop, wpos, n)) owner = k;
                            if (owner < 0) owner = 0;
                        }
                        holeOwner[owner].Add((h.Loop, h.Area));
                    }
                    for (int k = 0; k < outers.Count; k++)
                    {
                        var ol = outers[k].Loop;
                        // plane frame
                        var o = wpos[ol[0]];
                        var xd = (wpos[ol[1]] - o); xd -= n * Vec3d.Dot(xd, n);
                        if (xd.Length < 1e-12) xd = n.AnyPerpendicular(); else xd = xd.Normalized();
                        long axis = _e.Axis(o, n, xd);
                        long plane = _e.Ent($"PLANE('',#{axis})");
                        var bounds = new List<long>();
                        string Loop(List<int> l) => $"POLY_LOOP('',({string.Join(",", l.Select(v => "#" + Pt(v)))}))";
                        long lo = _e.Ent(Loop(ol));
                        bounds.Add(_e.Ent($"FACE_OUTER_BOUND('',#{lo},.T.)"));
                        foreach (var h in holeOwner[k])
                        {
                            long lh = _e.Ent(Loop(h.Loop));
                            bounds.Add(_e.Ent($"FACE_BOUND('',#{lh},.T.)"));
                        }
                        long face = _e.Ent($"FACE_SURFACE('',({string.Join(",", bounds.Select(b => "#" + b))}),#{plane},.T.)");
                        faceIds.Add(face);
                        // A face colour is written only where it differs from the body colour.
                        if (tri0.Face >= 0 && tri0.Face < _m.Faces.Count && _m.Faces[tri0.Face].Color is ColorRgba fc && (color == null || !fc.Equals(color.Value)))
                            faceStyleItems.Add((face, fc));
                    }
                }

                long shell = closed
                    ? _e.Ent($"CLOSED_SHELL('',({string.Join(",", faceIds.Select(f => "#" + f))}))")
                    : _e.Ent($"OPEN_SHELL('',({string.Join(",", faceIds.Select(f => "#" + f))}))");
                long solid = closed
                    ? _e.Ent($"FACETED_BREP({Str(name)},#{shell})")
                    : _e.Ent($"SHELL_BASED_SURFACE_MODEL({Str(name)},(#{shell}))");
                if (color.HasValue) styled.Add(_e.Ent($"STYLED_ITEM('color',(#{_e.StyleFor(color.Value)}),#{solid})"));
                foreach (var (f, c) in faceStyleItems) styled.Add(_e.Ent($"STYLED_ITEM('color',(#{_e.StyleFor(c)}),#{f})"));
                return solid;
            }

            /// <summary>
            /// Signed area of a 3D loop projected on n (half the sum of p[i] × p[i+1], dotted with n);
            /// positive when the loop runs counter-clockwise about n.
            /// </summary>
            private static double ProjectedArea(List<int> loop, List<Vec3d> p, Vec3d n)
            {
                double x = 0, y = 0, z = 0;
                for (int i = 0, j = loop.Count - 1; i < loop.Count; j = i++)
                {
                    var c = Vec3d.Cross(p[loop[j]], p[loop[i]]);
                    x += c.X; y += c.Y; z += c.Z;
                }
                return 0.5 * Vec3d.Dot(new Vec3d(x, y, z), n);
            }

            /// <summary>Even-odd crossing test in the plane normal to n.</summary>
            private static bool PointInLoop(Vec3d pt, List<int> loop, List<Vec3d> p, Vec3d n)
            {
                var ux = n.AnyPerpendicular(); var uy = Vec3d.Cross(n, ux);
                double px = Vec3d.Dot(pt, ux), py = Vec3d.Dot(pt, uy);
                bool inside = false;
                for (int i = 0, j = loop.Count - 1; i < loop.Count; j = i++)
                {
                    double ax = Vec3d.Dot(p[loop[i]], ux), ay = Vec3d.Dot(p[loop[i]], uy), bx = Vec3d.Dot(p[loop[j]], ux), by = Vec3d.Dot(p[loop[j]], uy);
                    if ((ay > py) != (by > py) && px < (bx - ax) * (py - ay) / (by - ay) + ax) inside = !inside;
                }
                return inside;
            }

            /// <summary>Chains directed boundary edges into closed loops (at pinch vertices the sharpest left turn keeps loops separate).</summary>
            private static List<List<int>> TraceLoops(Dictionary<int, List<(int From, int To)>> outgoing, List<Vec3d> p, Vec3d n)
            {
                var loops = new List<List<int>>();
                var used = new HashSet<(int, int)>();
                foreach (var start in outgoing.Values.SelectMany(l => l).ToList())
                {
                    if (used.Contains(start)) continue;
                    var loop = new List<int>();
                    var cur = start;
                    int guard = 0;
                    while (true)
                    {
                        used.Add(cur);
                        loop.Add(cur.From);
                        if (cur.To == start.From) break;
                        if (!outgoing.TryGetValue(cur.To, out var cands)) { loop.Clear(); break; }
                        (int, int) best = default; bool found = false; double bestAng = double.NegativeInfinity;
                        var din = (p[cur.To] - p[cur.From]).Normalized();
                        foreach (var c in cands)
                        {
                            if (used.Contains(c)) continue;
                            var dout = (p[c.To] - p[c.From]).Normalized();
                            double ang = Math.Atan2(Vec3d.Dot(Vec3d.Cross(din, dout), n), Vec3d.Dot(din, dout));
                            if (ang > bestAng) { bestAng = ang; best = (c.From, c.To); found = true; }
                        }
                        if (!found || ++guard > 10_000_000) { loop.Clear(); break; }
                        cur = best;
                    }
                    if (loop.Count >= 3) loops.Add(loop);
                }
                return loops;
            }
        }
    }
}
