using System.Globalization;
using System.Text;
using TarazedCad.Mathematics;

namespace TarazedCad.Kernel.Brep;

/// <summary>
/// Writes a shape of the Tarazed kernel in OpenCascade's BRep text format (version 3), so OpenCascade can take over for
/// the operations the Tarazed kernel does not have yet, and so its checker can be run on Tarazed shapes in the tests.
/// </summary>
/// <remarks>
/// <para>
/// The two kernels describe a solid the same way (faces on surfaces, loops of edges, each edge with its place in the
/// face's parameter plane, seams, degenerate edges), so the topology is written one for one, faces and edges in the
/// same order: face 3 and edge 7 here are face 3 and edge 7 there.
/// </para>
/// <para>
/// The geometry differs in how it is measured. OpenCascade's lines are measured in millimetres along a unit
/// direction, its planes and cylinders along unit axes, its ellipses from their major axis; the Tarazed kernel's vectors
/// carry their lengths. So every curve gets a parameter change t' = k·t + c and every surface one for u and for v, and
/// each pcurve is rewritten through both.
/// </para>
/// <para>
/// Surfaces that are no longer round (a body scaled unequally or sheared) go over too. A sheared plane is a plane:
/// it is given square axes, and its pcurves are rewritten for them. A squashed cylinder is its ellipse swept along a
/// line, which OpenCascade has. A squashed cone, ball, ring or turned surface has no counterpart among OpenCascade's
/// simple surfaces: it goes over as a spline surface with the same (u, v), within 2e-9 mm of the true one
/// (<see cref="Squashed"/>), the way a loft surface does.
/// </para>
/// </remarks>
internal static class OcctText
{
    /// <summary>One shape record (vertex, edge, wire, face, shell, solid): its text and the records it is made of.</summary>
    private sealed class Node
    {
        public string Kind = "", Data = "", Flags = "";
        public readonly List<(Node Child, bool Forward)> Subs = new();
        public int Number;
    }

    /// <summary>How one parameter is re-measured for OpenCascade: p' = K·p + C.</summary>
    private readonly record struct Remap(double K, double C)
    {
        public static readonly Remap Same = new(1, 0);
        public double Of(double p) => K * p + C;
    }

    /// <summary>
    /// How a surface's (u, v) are re-measured for OpenCascade: u' = U.K·u + Lean·v + U.C and v' = V.K·v + V.C. (Lean
    /// is only ever other than 0 on a sheared plane, whose v axis is not square to its u axis here and is there.)
    /// </summary>
    private readonly record struct Remap2(Remap U, Remap V, double Lean = 0)
    {
        public static readonly Remap2 Same = new(Remap.Same, Remap.Same);
        public Vec2d Point(Vec2d p) => new(U.K * p.X + Lean * p.Y + U.C, V.K * p.Y + V.C);
        public Vec2d Vector(Vec2d d) => new(U.K * d.X + Lean * d.Y, V.K * d.Y);
    }

    public static string Write(BrepShape shape)
    {
        var curves2 = new List<string>(); var curves3 = new List<string>(); var surfaces = new List<string>();
        var vertexNodes = new Dictionary<Vertex, Node>(ReferenceEqualityComparer.Instance);
        var edgeNodes = new Dictionary<Edge, (Node Node, Remap Map, List<string> Reps)>(ReferenceEqualityComparer.Instance);
        // Edges with a pcurve that is only close to exact (a fitted spline for a projected trace), and their
        // vertices: these are declared with a tolerance of 1e-6 instead of 1e-7, as OpenCascade's own cut edges are.
        // (1e-6 at least: more where the edge is a fitted spline that runs further than that from its face, which it
        // may by the modelling tolerance on a large body. Measured, so that what is declared is true.)
        var loose = new Dictionary<Edge, double>(ReferenceEqualityComparer.Instance);
        void Loosen(Edge e, Curve2 pc)
        {
            double off = 0;
            if (pc is ProjectedCurve2 pr)
                for (int k = 0; k <= 64; k++)
                {
                    double t = e.T0 + (e.T1 - e.T0) * k / 64;
                    var uv = pr.At(t);
                    off = Math.Max(off, Vec3d.Distance(pr.Surface.At(uv.X, uv.Y), e.At(t)));
                }
            loose[e] = Math.Max(loose.GetValueOrDefault(e), Math.Max(1e-6, 2 * (off + 1e-7)));
        }

        // Any edge that runs further beside one of its faces than the 1e-7 declared by default is declared as
        // loose as it is: OpenCascade holds an edge to the tolerance it is given with, point for point along it
        // (the edge's curve at t against the surface at the trace's t). This kernel asks a ten-millionth of the
        // body's size, which on a body of 5 mm is five times that; an edge read from a file within the one and
        // not the other was handed over as exact and the solid refused as invalid. Measured at nine places.
        void Measure(Edge e, Curve2 pc, Surface on)
        {
            if (e.IsDegenerate || e.Curve == null) return;
            double off = 0;
            for (int k = 0; k <= 8; k++)
            {
                double t = e.T0 + (e.T1 - e.T0) * k / 8;
                var uv = pc.At(t);
                off = Math.Max(off, Vec3d.Distance(on.At(uv.X, uv.Y), e.Curve.At(t)));
            }
            if (off > 5e-8) loose[e] = Math.Max(loose.GetValueOrDefault(e), 2 * (off + 1e-7));
        }

        Node Vert(Vertex v)
        {
            if (vertexNodes.TryGetValue(v, out var n)) return n;
            return vertexNodes[v] = new Node { Kind = "Ve", Data = $"1e-07\n{P(v.P)}\n0 0\n", Flags = "0101101" };
        }

        (Node Node, Remap Map, List<string> Reps) EdgeOf(Edge e)
        {
            if (edgeNodes.TryGetValue(e, out var x)) return x;
            var node = new Node { Kind = "Ed", Flags = "0101000" };
            node.Subs.Add((Vert(e.V0), true)); node.Subs.Add((Vert(e.V1), false));
            var reps = new List<string>();
            var map = Remap.Same;
            if (e.Curve != null)
            {
                var (rec, m) = Curve(e.Curve);
                map = m;
                curves3.Add(rec);
                reps.Add($"1  {curves3.Count} 0 {N(map.Of(e.T0))} {N(map.Of(e.T1))}");
            }
            return edgeNodes[e] = (node, map, reps);
        }

        (int Id, Remap2 Map) SurfaceOf(Surface s)
        {
            // One record per face, even where faces share a surface (the pieces of a split face do). OpenCascade
            // files an edge's pcurves under the surface they are on; two pieces of one cylinder that meet at its
            // seam each have their own pcurve of the seam edge, and under one surface record the second would be
            // taken for the first.
            var (rec, map) = SurfaceRecord(s);
            surfaces.Add(rec);
            return (surfaces.Count, map);
        }

        var solidNodes = new List<Node>();
        foreach (var solid in shape.Solids)
        {
            // One shell per skin: the outer one, and one for each hollow inside the solid.
            var skins = StepBrepWriter.Skins(solid);
            var shells = skins.Select(_ => new Node { Kind = "Sh", Flags = "0101100" }).ToList();
            var shellOf = new Node[solid.Faces.Count];
            for (int k = 0; k < skins.Count; k++) foreach (int i in skins[k]) shellOf[i] = shells[k];
            for (int fi = 0; fi < solid.Faces.Count; fi++)
            {
                var f = solid.Faces[fi];
                var shell = shellOf[fi];
                // A loft surface goes over in its B-spline form with the same (u, v): every curve of it that is no
                // polynomial (an arc) followed to within a fiftieth of the 1e-7 the edges are declared with, so the
                // edges' places on the face stay what they are here. (Not the exact weighted form for arcs: see
                // LoftSurface.ToSpline for what OpenCascade's volume integrals make of that.)
                // A squashed cone, ball, ring or turned surface likewise, over the part of it the face is on.
                // And a piece of a cylinder with a helix for an edge (the root of a thread's groove in half turns,
                // the crest left between its turns, each from the shaft's seam once round to the seam): left
                // cylinders, OpenCascade joins all such pieces of one thread into one face after whatever it does to
                // the body next, a band that winds round the shaft turn upon turn with no seam, and at three turns
                // it does not come back from that. Spline faces it leaves as they are.
                // (A face that reaches past the last line of its loft or spline surface, as a face may after its
                // neighbours have been moved, gets the surface carried on that far: see Covering.)
                // An offset surface goes over as what it is, OpenCascade's own offset surface (a distance and the
                // basis), wherever the basis is a surface OpenCascade has and the face lies within it: see AsOffset.
                // Elsewhere, as the spline surface that follows it over the face, to a fifth of that 1e-7 (ten
                // times closer takes three times the control points, and it has hundreds each way as it is).
                Surface written = f.Surface is LoftSurface or BSplineSurface ? Covering(f) : f.Surface is OffsetSurface off ? (Surface?)AsOffset(off, f) ?? off.ToSpline(2e-8, f) : IsSquashed(f.Surface) || BetweenHelices(f) ? Squashed(f) : f.Surface;
                var (sid, sm) = SurfaceOf(written);
                var face = new Node { Kind = "Fa", Data = $"0  1e-07 {sid} 0\n", Flags = "0101000" };
                // An edge the face uses twice is a seam: its two pcurves go into one record, the one of the forward
                // use first.
                var twice = f.Loops.SelectMany(l => l.Coedges).GroupBy(c => c.Edge, (IEqualityComparer<Edge>)ReferenceEqualityComparer.Instance)
                    .Where(g => g.Count() == 2 && !g.Key.IsDegenerate).ToDictionary(g => g.Key, g => g.ToList(), (IEqualityComparer<Edge>)ReferenceEqualityComparer.Instance);
                var seamDone = new HashSet<Edge>(ReferenceEqualityComparer.Instance);
                foreach (var ring in f.Loops.SelectMany(Rings))
                {
                    var wire = new Node { Kind = "Wi", Flags = "0101100" };
                    foreach (var c in ring)
                    {
                        var (en, map, reps) = EdgeOf(c.Edge);
                        wire.Subs.Add((en, c.Forward));
                        string range = $"{N(map.Of(c.Edge.T0))} {N(map.Of(c.Edge.T1))}";
                        if (twice.TryGetValue(c.Edge, out var pair))
                        {
                            if (!seamDone.Add(c.Edge)) continue;
                            Curve2 fwd = pair.First(x => x.Forward).Pcurve, rev = pair.First(x => !x.Forward).Pcurve;
                            if (fwd is ProjectedCurve2 || rev is ProjectedCurve2) { Loosen(c.Edge, fwd); Loosen(c.Edge, rev); }
                            Measure(c.Edge, fwd, f.Surface); Measure(c.Edge, rev, f.Surface);
                            curves2.Add(Pcurve(fwd, c.Edge, map, sm)); int a = curves2.Count;
                            curves2.Add(Pcurve(rev, c.Edge, map, sm)); int b = curves2.Count;
                            reps.Add($"3  {a} {b}CN {sid} 0 {range}");
                        }
                        else
                        {
                            var pc = c.Pcurve;
                            if (pc is ProjectedCurve2) Loosen(c.Edge, pc);
                            Measure(c.Edge, pc, f.Surface);
                            curves2.Add(Pcurve(pc, c.Edge, map, sm));
                            reps.Add($"2  {curves2.Count} {sid} 0 {range}");
                        }
                    }
                    face.Subs.Add((wire, true));
                }
                shell.Subs.Add((face, f.Sense));
            }
            var so = new Node { Kind = "So", Flags = shape.Solids.Count == 1 ? "1100000" : "0100000" };
            foreach (var shell in shells) so.Subs.Add((shell, true));
            solidNodes.Add(so);
        }
        // An edge whose end lies a hair beside its corner (less than the modelling tolerance, which is what this
        // kernel asks, but more than the 1e-7 declared by default) is declared as loose as it is, and its corners
        // with it. Measured, so that what is declared is true.
        foreach (var e in edgeNodes.Keys)
        {
            if (e.IsDegenerate) continue;
            double beside = Math.Max(Vec3d.Distance(e.At(e.T0), e.V0.P), Vec3d.Distance(e.At(e.T1), e.V1.P));
            if (beside > 5e-8) loose[e] = Math.Max(loose.GetValueOrDefault(e), 2 * (beside + 1e-7));
            // (An edge kept where a file has it, beside its faces: as loose as it was measured to be when it was read.)
            if (e.Slack > 0) loose[e] = Math.Max(loose.GetValueOrDefault(e), 2 * (e.Slack + 1e-7));
        }
        // Edge records can only be written once every face has added its pcurve.
        foreach (var (e, x) in edgeNodes)
        {
            x.Node.Data = $" {(loose.TryGetValue(e, out double within) ? N(within) : "1e-07")} 1 1 {(e.IsDegenerate ? 1 : 0)}\n{string.Join("\n", x.Reps)}\n0\n";
        }
        foreach (var (e, within) in loose)
            foreach (var v in new[] { e.V0, e.V1 })
            {
                // A corner is as loose as the loosest edge that ends in it.
                double most = loose.Where(o => ReferenceEquals(o.Key.V0, v) || ReferenceEquals(o.Key.V1, v)).Max(o => o.Value);
                vertexNodes[v].Data = $"{N(most)}\n{P(v.P)}\n0 0\n";
        }

        Node root;
        if (solidNodes.Count == 1) root = solidNodes[0];
        else
        {
            root = new Node { Kind = "Co", Flags = "1100000" };
            foreach (var s in solidNodes) root.Subs.Add((s, true));
        }

        // Records are listed parts first; a record is referred to by its number counted from the end of the list.
        var order = new List<Node>();
        var seen = new HashSet<Node>(ReferenceEqualityComparer.Instance);
        void Visit(Node n)
        {
            if (!seen.Add(n)) return;
            foreach (var (c, _) in n.Subs) Visit(c);
            order.Add(n);
        }
        Visit(root);
        for (int i = 0; i < order.Count; i++) order[i].Number = order.Count - i;

        var w = new StringBuilder();
        w.Append("\nCASCADE Topology V3, (c) Open Cascade\nLocations 0\n");
        w.Append($"Curve2ds {curves2.Count}\n"); foreach (var c in curves2) w.Append(c).Append('\n');
        w.Append($"Curves {curves3.Count}\n"); foreach (var c in curves3) w.Append(c).Append('\n');
        w.Append("Polygon3D 0\nPolygonOnTriangulations 0\n");
        w.Append($"Surfaces {surfaces.Count}\n"); foreach (var s in surfaces) w.Append(s).Append('\n');
        w.Append("Triangulations 0\n\n");
        w.Append($"TShapes {order.Count}\n");
        foreach (var n in order)
        {
            w.Append(n.Kind).Append('\n').Append(n.Data).Append('\n').Append(n.Flags).Append('\n');
            foreach (var (c, fwd) in n.Subs) w.Append(fwd ? '+' : '-').Append(c.Number).Append(" 0 ");
            w.Append("*\n");
        }
        w.Append("\n+1 0\n");
        return w.ToString();
    }

    private static KernelException Refuse(string what) => new($"The Tarazed kernel cannot hand {what} to OpenCascade yet.");

    private static string N(double v) => (v + 0.0).ToString("R", CultureInfo.InvariantCulture);
    private static string P(Vec3d p) => $"{N(p.X)} {N(p.Y)} {N(p.Z)}";
    private static string P(Vec2d p) => $"{N(p.X)} {N(p.Y)}";

    /// <summary>
    /// The angle by which an ellipse O + cos t·A + sin t·B is turned from its major axis: with t' = t − φ it reads
    /// O + cos t'·P + sin t'·Q with P ⟂ Q and |P| ≥ |Q|. 0 for a circle.
    /// </summary>
    private static double MajorAngle(double aa, double ab, double bb)
    {
        if (Math.Abs(2 * ab) <= 1e-12 * (aa + bb) && Math.Abs(aa - bb) <= 1e-12 * (aa + bb)) return 0;
        return 0.5 * Math.Atan2(2 * ab, aa - bb);
    }

    /// <summary>A curve's OpenCascade record and how its parameter is re-measured.</summary>
    private static (string Record, Remap Map) Curve(Curve3 c)
    {
        switch (c)
        {
            case Line3 l:
                {
                    double len = l.D.Length;
                    return ($"1 {P(l.P)} {P(l.D / len)} ", new Remap(len, 0));
                }
            case Ellipse3 e:
                {
                    double phi = MajorAngle(Vec3d.Dot(e.A, e.A), Vec3d.Dot(e.A, e.B), Vec3d.Dot(e.B, e.B));
                    var major = e.A * Math.Cos(phi) + e.B * Math.Sin(phi); var minor = e.B * Math.Cos(phi) - e.A * Math.Sin(phi);
                    double ra = major.Length, rb = minor.Length;
                    Vec3d x = major / ra, y = minor / rb, n = Vec3d.Cross(x, y);
                    string frame = $"{P(e.O)} {P(n)} {P(x)} {P(y)}";
                    return (Math.Abs(ra - rb) <= 1e-12 * ra ? $"2 {frame} {N(ra)}" : $"3 {frame} {N(ra)} {N(rb)}", new Remap(1, -phi));
                }
            case BSpline3 b:
                return (Spline(b, p => P(p), Remap.Same), Remap.Same);
            default: throw Refuse($"a {c.GetType().Name}");
        }
    }

    /// <summary>B-spline curve record: flags, degree, counts, poles (with weights), then knots with multiplicities.</summary>
    private static string Spline(BSpline3 b, Func<Vec3d, string> pole, Remap knots)
    {
        var distinct = new List<(double K, int M)>();
        foreach (var k in b.Knots)
            if (distinct.Count > 0 && distinct[^1].K == k) distinct[^1] = (k, distinct[^1].M + 1);
            else distinct.Add((k, 1));
        var s = new StringBuilder();
        s.Append($"7 {(b.Weights != null ? 1 : 0)} 0  {b.Degree} {b.Poles.Length} {distinct.Count} ");
        for (int i = 0; i < b.Poles.Length; i++)
        {
            s.Append(' ').Append(pole(b.Poles[i]));
            if (b.Weights != null) s.Append(' ').Append(N(b.Weights[i]));
            s.Append(' ');
        }
        s.Append("\n");
        foreach (var (k, m) in distinct) s.Append(' ').Append(N(knots.Of(k))).Append(' ').Append(m);
        return s.ToString();
    }

    /// <summary>A surface's OpenCascade record and how u and v are re-measured.</summary>
    private static (string Record, Remap2 Map) SurfaceRecord(Surface s)
    {
        var (record, u, v) = Simple(s, out double lean);
        return (record, new Remap2(u, v, lean));
    }

    private static (string Record, Remap U, Remap V) Simple(Surface s, out double lean)
    {
        lean = 0;
        switch (s)
        {
            case PlaneSurface p:
                {
                    // OpenCascade's plane has two unit axes square to each other. Its x is ours; its y is the part
                    // of ours that is square to x, and what is left of ours lies along x: one step of our v is
                    // `lean` along its u as well as `rise` along its v. (0 and |Y| on a plane that is not sheared.)
                    double lx = p.X.Length;
                    Vec3d x = p.X / lx;
                    lean = Vec3d.Dot(p.Y, x);
                    var upright = p.Y - x * lean;
                    double rise = upright.Length;
                    if (Math.Abs(lean) <= 1e-12 * rise) lean = 0;
                    Vec3d y = upright / rise;
                    return ($"1 {P(p.O)} {P(Vec3d.Cross(x, y))} {P(x)} {P(y)} ", new Remap(lx, 0), new Remap(rise, 0));
                }
            case CylinderSurface c:
                {
                    if (!c.TryRound(out var axis, out var r))
                    {
                        // Not round: to OpenCascade it is its base ellipse swept along C (a surface of extrusion).
                        var (rec, map) = Curve(new Ellipse3(c.O, c.A, c.B));
                        double len = c.C.Length;
                        return ($"6 {P(c.C / len)} \n{rec}", map, new Remap(len, 0));
                    }
                    return ($"2 {P(c.O)} {P(axis)} {P(c.A / r)} {P(c.B / r)} {N(r)}", Remap.Same, new Remap(c.C.Length, 0));
                }
            case ConeSurface c:
                {
                    if (!c.TryRound(out var axis)) throw Refuse("an elliptic cone as it is");
                    double a = c.A.Length, rise = c.C.Length, slant = Math.Sqrt(a * c.DR * a * c.DR + rise * rise);
                    if (c.R0 < 0) throw Refuse("a cone measured from beyond its tip");
                    // OpenCascade measures v along the slanted side and gives the half angle at the tip.
                    return ($"3 {P(c.O)} {P(axis)} {P(c.A / a)} {P(c.B / a)} {N(a * c.R0)}\n{N(Math.Atan2(a * c.DR, rise))}", Remap.Same, new Remap(slant, 0));
                }
            case SphereSurface c:
                {
                    if (!c.TryRound(out var r)) throw Refuse("an ellipsoid as it is");
                    return ($"4 {P(c.O)} {P(c.C / r)} {P(c.A / r)} {P(c.B / r)} {N(r)}", Remap.Same, Remap.Same);
                }
            case TorusSurface c:
                {
                    if (!c.TryRound(out var k)) throw Refuse("a squashed torus as it is");
                    return ($"5 {P(c.O)} {P(c.C / k)} {P(c.A / k)} {P(c.B / k)} {N(c.R * k)} {N(c.Rt * k)}", Remap.Same, Remap.Same);
                }
            case ExtrusionSurface x:
                {
                    var (rec, map) = Curve(x.Basis);
                    double len = x.D.Length;
                    return ($"6 {P(x.D / len)} \n{rec}", map, new Remap(len, 0));
                }
            case RevolutionSurface r:
                {
                    Vec3d ax = r.Local.TransformVector(Vec3d.UnitX), ay = r.Local.TransformVector(Vec3d.UnitY), az = r.Local.TransformVector(Vec3d.UnitZ);
                    double l = ax.Length;
                    const double e = 1e-9;
                    if (Math.Abs(ay.Length - l) > e * l || Math.Abs(az.Length - l) > e * l || Math.Abs(Vec3d.Dot(ax, ay)) > e * l * l || Math.Abs(Vec3d.Dot(ax, az)) > e * l * l || Math.Abs(Vec3d.Dot(ay, az)) > e * l * l)
                        throw Refuse("a squashed surface of revolution as it is");
                    // Turning by u in the local frame is turning by u about its Z in space, or about −Z when the frame
                    // is a mirror image.
                    bool mirrored = Vec3d.Dot(Vec3d.Cross(ax, ay), az) < 0;
                    var (rec, map) = Curve(r.Gen.Transformed(r.Local));
                    return ($"7 {P(r.Local.TransformPoint(Vec3d.Zero))} {P((mirrored ? -az : az) / l)} \n{rec}", Remap.Same, map);
                }
            case BSplineSurface b:
                {
                    // The same control points, weights and knots, so u and v are the same there as here. Flags:
                    // weighted in u, in v; periodic in u, in v (never: a closed one is written with its seam, like
                    // any closed surface here). Then the degrees, the counts, the control points row by row, and
                    // each direction's knots with how often each is written.
                    int nu = b.Poles.GetLength(0), nv = b.Poles.GetLength(1);
                    var (ku, kv) = (Distinct(b.UKnots), Distinct(b.VKnots));
                    int rational = b.Weights != null ? 1 : 0;
                    var t = new StringBuilder();
                    t.Append($"9 {rational} {rational} 0 0 {b.UDegree} {b.VDegree} {nu} {nv} {ku.Count} {kv.Count} \n");
                    for (int i = 0; i < nu; i++)
                    {
                        for (int j = 0; j < nv; j++)
                        {
                            t.Append(P(b.Poles[i, j]));
                            if (b.Weights != null) t.Append(' ').Append(N(b.Weights[i, j])).Append(' ');
                            t.Append(' ');
                        }
                        t.Append('\n');
                    }
                    t.Append('\n');
                    foreach (var (k, m) in ku) t.Append(N(k)).Append(' ').Append(m).Append('\n');
                    t.Append('\n');
                    foreach (var (k, m) in kv) t.Append(N(k)).Append(' ').Append(m).Append('\n');
                    return (t.ToString(), Remap.Same, Remap.Same);
                }
            case OffsetSurface o:
                {
                    // OpenCascade's offset surface: the distance, then the basis's own record. Its (u, v) are the
                    // basis's, re-measured as the basis's are; its normal is the basis's ∂u × ∂v, which points the
                    // other way from ours if exactly one of u and v is re-measured backwards.
                    var (record, u, v) = Simple(o.Basis, out lean);
                    if (lean != 0) throw Refuse("an offset of a sheared plane");
                    return ($"11 {N(u.K * v.K < 0 ? -o.D : o.D)}\n{record}", u, v);
                }
            default: throw Refuse($"a {s.GetType().Name}");
        }
    }

    /// <summary>The stretch of (u, v) a face's boundary reaches over, asked at 17 places along each edge's trace.</summary>
    private static (double U0, double U1, double V0, double V1) Reach(Face f)
    {
        double u0 = double.MaxValue, u1 = double.MinValue, v0 = double.MaxValue, v1 = double.MinValue;
        foreach (var l in f.Loops)
            foreach (var c in l.Coedges)
                for (int i = 0; i <= 16; i++)
                {
                    var uv = c.Pcurve.At(c.Edge.T0 + (c.Edge.T1 - c.Edge.T0) * i / 16);
                    u0 = Math.Min(u0, uv.X); u1 = Math.Max(u1, uv.X); v0 = Math.Min(v0, uv.Y); v1 = Math.Max(v1, uv.Y);
                }
        return (u0, u1, v0, v1);
    }

    /// <summary>
    /// The spline surface a face on a loft or a spline surface is handed over on: the loft's spline form, or the
    /// spline surface itself; and where the face reaches past the surface's last line (this kernel uses a
    /// free-form surface a little beyond it, OpenCascade takes it to end at its knots), that surface carried on
    /// as far as the face goes, if it can be.
    /// </summary>
    private static BSplineSurface Covering(Face f)
    {
        var s = (FreeSurface)f.Surface;
        BSplineSurface Plain() => s is LoftSurface l ? l.ToSpline(2e-9, false, out _) : (BSplineSurface)s;
        var (u0, u1, v0, v1) = Reach(f);
        if (!(u1 >= u0) || !(v1 >= v0)) return Plain();
        double eu = 1e-9 * Math.Max(1, u1 - u0), ev = 1e-9 * Math.Max(1, v1 - v0), mu = 0.02 * (u1 - u0) + eu, mv = 0.02 * (v1 - v0) + ev;
        bool lowU = u0 < s.UFirst - eu, highU = u1 > s.ULast + eu, lowV = v0 < s.VFirst - ev, highV = v1 > s.VLast + ev;
        if (!lowU && !highU && !lowV && !highV) return Plain();
        if ((lowU || highU) && s.UClosed) return Plain();
        double a = lowU ? u0 - mu : s.UFirst, b = highU ? u1 + mu : s.ULast, c = lowV ? v0 - mv : s.VFirst, d = highV ? v1 + mv : s.VLast;
        BSplineSurface? longer;
        try { longer = s is LoftSurface loft ? loft.ToSpline(2e-9, a, b, c, d) : ((BSplineSurface)s).Extended(a, b, c, d); }
        catch (KernelException) { longer = null; }
        // (Held against the surface itself where the face is: carried on a long way past a short last piece, a
        // spline is mostly rounding.)
        for (int i = 0; i <= 4 && longer != null; i++)
            for (int j = 0; j <= 4 && longer != null; j++)
            {
                double u = u0 + (u1 - u0) * i / 4, v = v0 + (v1 - v0) * j / 4;
                if (Vec3d.Distance(s.At(u, v), longer.At(u, v)) > 2e-8) longer = null;
            }
        return longer ?? Plain();
    }

    /// <summary>
    /// The face's offset surface in the form OpenCascade has for one: the same distance off a basis that
    /// OpenCascade has too, with the same (u, v). Null where there is no such form and the surface has to be
    /// followed by a spline instead.
    /// </summary>
    /// <remarks>
    /// <para>
    /// OpenCascade's offset surface is this kernel's: each point of the basis moved a fixed distance along the
    /// basis's own normal, at the same (u, v). Handed over as that, it is exact and a few lines long. The spline
    /// that follows an offset to 2e-8 mm has hundreds of control points each way; a bottle's inside went across
    /// as megabytes of them, and everything OpenCascade then did to the body it did slowly.
    /// </para>
    /// <para>
    /// The basis goes as it would for a face of its own: a spline surface as it is, a loft surface as its spline
    /// form (2e-9 mm from it), a swept or turned curve as OpenCascade's. A cone, ball or ring that has been
    /// squashed has no simple form there, and the offset of its spline copy would be the offset of something
    /// else: those keep the fitted spline.
    /// </para>
    /// <para>
    /// This kernel uses a free-form surface a little past its last line (the inside of a hollowed body runs on
    /// to the plane the body is open at; the offset faces of other programs' files reach a hair past their
    /// bases as a matter of course); OpenCascade takes a spline surface to end where its knots end, and a face
    /// that reaches past them is not one it can work on. So a spline basis the face reaches past is handed over
    /// carried on as far as the face needs: the same polynomial pieces, with its end knots further out
    /// (<see cref="BSplineSurface.Extended"/>). That is exact too. A loft surface's spline form is made over the
    /// stretch the face needs (<see cref="LoftSurface.ToSpline(double, double, double, double, double)"/>).
    /// </para>
    /// </remarks>
    /// <param name="thin">Write the basis with no knot it does not need (a STEP file wants that: see
    /// <see cref="BSpline3.Smoothest"/>). The loft's curves are thinned before its spline form is made.</param>
    internal static OffsetSurface? AsOffset(OffsetSurface off, Face f, bool thin = false)
    {
        if (off.Basis is not (BSplineSurface or LoftSurface or ExtrusionSurface or CylinderSurface or RevolutionSurface) || IsSquashed(off.Basis)) return null;
        var (u0, u1, v0, v1) = Reach(f);
        if (!(u1 >= u0) || !(v1 >= v0)) return null;
        // What "within" allows for rounding, and how much further than the face a basis is made to reach (an
        // edge's trace may bulge past the places it was asked at).
        double eu = 1e-9 * Math.Max(1, u1 - u0), ev = 1e-9 * Math.Max(1, v1 - v0), mu = 0.02 * (u1 - u0) + eu, mv = 0.02 * (v1 - v0) + ev;
        // A spline curve that reaches as far as the face does: itself, or itself carried on past its ends.
        Curve3? Reaching(Curve3 curve, double from, double to) =>
            curve is not BSpline3 spline || (from >= spline.First - 1e-9 * Math.Max(1, to - from) && to <= spline.Last + 1e-9 * Math.Max(1, to - from)) ? curve
            : spline.Extended(Math.Min(spline.First, from - 0.02 * (to - from)), Math.Max(spline.Last, to + 0.02 * (to - from)));
        Surface? basis;
        switch (off.Basis)
        {
            case LoftSurface given:
            {
                var loft = thin && given.Curves.Any(c => c is BSpline3 b && b.DeepestKnot >= b.Degree)
                    ? new LoftSurface(given.Curves.Select(c => c is BSpline3 b ? b.Smoothest() : c).ToList(), given.From, given.To, given.Stations, given.VDegree, given.Local, given.Kinks) : given;
                // Its plain spline form follows its arcs only as far as the loft goes: past the loft's last line
                // the two part company. A face that reaches past it gets the form made over the longer stretch.
                bool within = u0 >= -eu && u1 <= 1 + eu && v0 >= -ev && v1 <= 1 + ev;
                if (within) { basis = loft.ToSpline(2e-9, false, out _); break; }
                bool Point(double v) { loft.Eval(0.37, v, out _, out var su, out var sv); return su.Length <= 1e-9 * sv.Length; }
                if ((v0 < -ev && Point(0)) || (v1 > 1 + ev && Point(1))) return null;
                BSplineSurface? longer;
                try { longer = loft.ToSpline(2e-9, u0 < -eu ? u0 - mu : 0, u1 > 1 + eu ? u1 + mu : 1, v0 < -ev ? v0 - mv : 0, v1 > 1 + ev ? v1 + mv : 1); }
                catch (KernelException) { longer = null; }
                // (Held against the loft itself where the face is.)
                for (int i = 0; i <= 4 && longer != null; i++)
                    for (int j = 0; j <= 4 && longer != null; j++)
                    {
                        double u = u0 + (u1 - u0) * i / 4, v = v0 + (v1 - v0) * j / 4;
                        if (Vec3d.Distance(loft.At(u, v), longer.At(u, v)) > 2e-8) longer = null;
                    }
                basis = longer;
                break;
            }
            case BSplineSurface b:
            {
                bool within = u0 >= b.UFirst - eu && u1 <= b.ULast + eu && v0 >= b.VFirst - ev && v1 <= b.VLast + ev;
                if (within) { basis = b; break; }
                // Past an end where the surface comes to a point there is nothing to carry on to: this kernel's
                // offset keeps its side there, and the carried-on basis's normal turns over.
                bool Point(double v) { b.Eval(0.5 * (b.UFirst + b.ULast), v, out _, out var su, out var sv); return su.Length <= 1e-9 * sv.Length; }
                if ((v0 < b.VFirst - ev && Point(b.VFirst)) || (v1 > b.VLast + ev && Point(b.VLast))) return null;
                var longer = b.Extended(u0 < b.UFirst - eu ? u0 - mu : b.UFirst, u1 > b.ULast + eu ? u1 + mu : b.ULast, v0 < b.VFirst - ev ? v0 - mv : b.VFirst, v1 > b.VLast + ev ? v1 + mv : b.VLast);
                // (Looked at where the face is: a surface of many short pieces carried on for several times the
                // length of its last one is, out there, mostly rounding, and what is worked out for it may not be
                // what this kernel gets when it asks the surface itself.)
                var across = Box3d.Empty;
                foreach (var q in b.Poles) across.Add(q);
                for (int i = 0; i <= 4 && longer != null; i++)
                    for (int j = 0; j <= 4 && longer != null; j++)
                    {
                        double u = u0 + (u1 - u0) * i / 4, v = v0 + (v1 - v0) * j / 4;
                        if (Vec3d.Distance(b.At(u, v), longer.At(u, v)) > 1e-10 * Math.Max(1, across.Diagonal)) longer = null;
                    }
                basis = longer;
                break;
            }
            case ExtrusionSurface x:
                basis = Reaching(x.Basis, u0, u1) is { } pushed ? ReferenceEquals(pushed, x.Basis) ? x : new ExtrusionSurface(pushed, x.D) : null;
                break;
            case RevolutionSurface r:
                basis = Reaching(r.Gen, v0, v1) is { } turned ? ReferenceEquals(turned, r.Gen) ? r : new RevolutionSurface(r.Local, turned) : null;
                break;
            default:
                basis = off.Basis;
                break;
        }
        if (basis == null) return null;
        return ReferenceEquals(basis, off.Basis) ? off : new OffsetSurface(basis, off.D, off.UFirst, off.ULast, off.VFirst, off.VLast);
    }

    /// <summary>
    /// True for a face on a cylinder that has a helix for an edge (an edge that goes round the cylinder and along it
    /// at once): the root of a thread's groove, the crest left between its turns.
    /// </summary>
    internal static bool BetweenHelices(Face f)
    {
        if (f.Surface is not CylinderSurface) return false;
        bool helix = false; double u0 = double.MaxValue, u1 = double.MinValue;
        foreach (var l in f.Loops)
            foreach (var c in l.Coedges)
            {
                Vec2d a = c.UvStart, b = c.UvEnd;
                u0 = Math.Min(u0, Math.Min(a.X, b.X)); u1 = Math.Max(u1, Math.Max(a.X, b.X));
                if (c.Pcurve is Line2 line && c.Edge.Curve is BSpline3 && Math.Abs(line.D.X) > 1e-9 * line.D.Length && Math.Abs(line.D.Y) > 1e-9 * line.D.Length) helix = true;
            }
        return helix;
    }

    /// <summary>True for a cone, ball, ring or turned surface that is no longer round: scaled unequally, or sheared.</summary>
    internal static bool IsSquashed(Surface s) => s switch
    {
        ConeSurface c => !c.TryRound(out _),
        SphereSurface c => !c.TryRound(out _),
        TorusSurface c => !c.TryRound(out _),
        RevolutionSurface r => !StepBrepWriter.IsSimilarity(r.Local),
        _ => false,
    };

    /// <summary>
    /// The face's squashed cone, ball, ring or turned surface as a spline surface with the same (u, v), over the part
    /// of the surface the face is on: within 2e-9 mm of the true surface there, a fiftieth of the 1e-7 the edges are
    /// declared with, so the edges' places on the face stay what they are here.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Every such surface is a curve g(v), turned by u about an axis and then placed by a matrix that squashes it:
    /// L·(g.x·cos u − g.y·sin u, g.x·sin u + g.y·cos u, g.z). That is a sum of products, each of something in u
    /// alone with something in v alone, so splines for cos and sin over the face's stretch of u and a spline for g
    /// over its stretch of v give the surface's spline at once: control point (i, j) is that same expression with
    /// the i-th control point of (cos, sin) and the j-th of g.
    /// </para>
    /// <para>
    /// Unweighted splines that follow cos and sin at their even rate, not the exact weighted form of a circle. The
    /// exact form turns at an uneven rate, so every pcurve on it would have to be drawn again, and OpenCascade's own
    /// volume and area integrals come out wrong on weighted surfaces by up to a percent (see LoftSurface.ToSpline).
    /// </para>
    /// <para>
    /// Only the part the face is on, because a spline surface that is not closed ends where its knots end, and a
    /// face may lie across the place where u starts again. A face that goes all the way round gets exactly one turn,
    /// from its seam, and the spline surface closes on itself there as the true one does. A little is added round a
    /// face that does not (a pcurve may bulge past its sampled points), but never past a place where the surface
    /// comes to a point: a ball's poles, a cone's tip.
    /// </para>
    /// </remarks>
    internal static BSplineSurface Squashed(Face f)
    {
        // (A cylinder is the straight line (1, 0, v) turned.)
        var (local, gen) = f.Surface is CylinderSurface round0 ? (Mat4d.FromBasis(round0.O, round0.A, round0.B, round0.C), new Line3(Vec3d.UnitX, Vec3d.UnitZ)) : StepBrepWriter.AsRevolution(f.Surface);
        double u0 = double.MaxValue, u1 = double.MinValue, v0 = double.MaxValue, v1 = double.MinValue;
        foreach (var l in f.Loops)
            foreach (var c in l.Coedges)
                for (int i = 0; i <= 64; i++)
                {
                    var uv = c.Pcurve.At(c.Edge.T0 + (c.Edge.T1 - c.Edge.T0) * i / 64);
                    u0 = Math.Min(u0, uv.X); u1 = Math.Max(u1, uv.X); v0 = Math.Min(v0, uv.Y); v1 = Math.Max(v1, uv.Y);
                }
        const double turn = 2 * Math.PI;
        // u: one whole turn, or the face's stretch and a fiftieth more at each end (less if that would overlap).
        if (u1 - u0 >= turn - 1e-9) u1 = u0 + turn;
        else { double more = Math.Min(0.02 * (u1 - u0) + 1e-6, 0.49 * (turn - (u1 - u0))); u0 -= more; u1 += more; }
        // v: the same round a ring's tube. Elsewhere no further than the surface goes or comes to a point.
        if (f.Surface is TorusSurface)
        {
            if (v1 - v0 >= turn - 1e-9) v1 = v0 + turn;
            else { double more = Math.Min(0.02 * (v1 - v0) + 1e-6, 0.49 * (turn - (v1 - v0))); v0 -= more; v1 += more; }
        }
        else
        {
            double low = double.NegativeInfinity, high = double.PositiveInfinity;
            switch (f.Surface)
            {
                case SphereSurface: low = -Math.PI / 2; high = Math.PI / 2; break;
                case ConeSurface k when Math.Abs(k.DR) > 0:
                    {
                        // The tip, where the radius R0 + v·DR is nothing: the face is on one side of it.
                        double tip = -k.R0 / k.DR;
                        if (0.5 * (v0 + v1) > tip) low = tip; else high = tip;
                        break;
                    }
                case RevolutionSurface { Gen: BSpline3 turned }: low = turned.First; high = turned.Last; break;
            }
            double more = 0.02 * (v1 - v0) + 1e-6;
            v0 = Math.Min(v0, Math.Max(v0 - more, low));
            v1 = Math.Max(v1, Math.Min(v1 + more, high));
        }

        // How much the placing stretches lengths at most, and how far from the axis the curve gets: an error of e in
        // cos and sin moves a point by up to stretch·reach·e, one of e in the curve by up to stretch·e.
        Vec3d lx = local.TransformVector(Vec3d.UnitX), ly = local.TransformVector(Vec3d.UnitY), lz = local.TransformVector(Vec3d.UnitZ);
        double stretch = Math.Sqrt(Vec3d.Dot(lx, lx) + Vec3d.Dot(ly, ly) + Vec3d.Dot(lz, lz));
        bool polynomial = gen is Line3 || gen is BSpline3 { Weights: null };
        var along = polynomial ? Nurbs.Of(gen, v0, v1) : Nurbs.Fitted(gen, v0, v1, 1e-9 / stretch);
        double reach = Math.Max(along.Poles.Max(g => Math.Sqrt(g.Point.X * g.Point.X + g.Point.Y * g.Point.Y)), 1e-12);
        var round = Nurbs.Fitted(new Ellipse3(Vec3d.Zero, Vec3d.UnitX, Vec3d.UnitY), u0, u1, Math.Max(1e-9 / (stretch * reach), 2e-13));

        int nu = round.Poles.Length, nv = along.Poles.Length;
        var poles = new Vec3d[nu, nv];
        for (int i = 0; i < nu; i++)
        {
            var c = round.Poles[i].Point;
            for (int j = 0; j < nv; j++)
            {
                var g = along.Poles[j].Point;
                poles[i, j] = local.TransformPoint(new Vec3d(g.X * c.X - g.Y * c.Y, g.X * c.Y + g.Y * c.X, g.Z));
            }
        }
        // (The splines run over 0 … 1; the surface over the face's own stretch of u and v.)
        return new BSplineSurface(round.Degree, along.Degree, round.Knots.Select(k => u0 + k * (u1 - u0)).ToArray(), along.Knots.Select(k => v0 + k * (v1 - v0)).ToArray(), poles);
    }

    /// <summary>Each knot once, with how many times it is written.</summary>
    private static List<(double K, int M)> Distinct(double[] knots)
    {
        var distinct = new List<(double K, int M)>();
        foreach (var k in knots)
            if (distinct.Count > 0 && distinct[^1].K == k) distinct[^1] = (k, distinct[^1].M + 1);
            else distinct.Add((k, 1));
        return distinct;
    }

    /// <summary>
    /// A loop as the rings OpenCascade wants it in: one that comes back to a corner it has already left, at the
    /// same place on the surface, is cut there into two. (A file may write a hole that touches the outline at a
    /// corner as one boundary with the outline: round the outline to the corner, round the hole, and on. This
    /// kernel takes the loop as it comes; OpenCascade's checker calls a wire that passes a corner twice wrongly
    /// oriented and the solid invalid.) Not where the two visits are at different (u, v): that is a seam or a
    /// pole, the same corner at two places of the surface's own numbers.
    /// </summary>
    internal static List<List<Coedge>> Rings(Loop l)
    {
        var rings = new List<List<Coedge>>();
        var open = new List<Coedge>();
        foreach (var c in l.Coedges)
        {
            open.Add(c);
            // (Not back to where the loop itself began: that is the loop closing, or will be.)
            for (int i = open.Count - 1; i >= 1; i--)
            {
                if (!ReferenceEquals(open[i].Start, c.End)) continue;
                if (Vec2d.Distance(open[i].UvStart, c.UvEnd) > 1e-9 * (1 + open[i].UvStart.Length)) continue;
                // Only a hole: a part that runs the other way round from the rest of the loop. A part that runs
                // the same way is a lobe of the face itself, joined to the rest at that corner, and stays in
                // the one ring (cut off, it would be a second outline beside the first, which is no face).
                var part = open.GetRange(i, open.Count - i);
                var rest = l.Coedges.Where(x => !part.Contains(x)).ToList();
                if (Math.Sign(Swept(part)) * Math.Sign(Swept(rest)) >= 0) continue;
                // And a hole in the rest: its far side lies inside what the rest goes round. (A closed edge a few
                // thousandths long hanging off the outside of an outline goes round next to nothing either way,
                // and is no hole in it.)
                var around = Traced(rest); var own = Traced(part);
                // (Of some size, too: a hundred-thousandth of the rest across at least. Files have closed edges a
                // hundredth of a micron long at a corner, left over from whatever rounded it; whether such a
                // speck falls inside or outside the outline is rounding.)
                static double Across(List<Coedge> run)
                {
                    var box = Box3d.Empty;
                    foreach (var x in run)
                        if (x.Edge.IsDegenerate) box.Add(x.Edge.V0.P);
                        else for (int k = 0; k <= 8; k++) box.Add(x.Edge.At(x.Edge.T0 + (x.Edge.T1 - x.Edge.T0) * k / 8));
                    return box.Diagonal;
                }
                if (Across(part) < 1e-5 * Across(rest)) continue;
                var far = own.OrderByDescending(q => Vec2d.Distance(q, own[0])).First();
                bool inside = false;
                for (int a = 0, b = around.Count - 1; a < around.Count; b = a++)
                    if ((around[a].Y > far.Y) != (around[b].Y > far.Y) && far.X < around[a].X + (far.Y - around[a].Y) * (around[b].X - around[a].X) / (around[b].Y - around[a].Y)) inside = !inside;
                if (!inside) continue;
                rings.Add(part);
                open.RemoveRange(i, open.Count - i);
                break;
            }
        }
        if (open.Count > 0) rings.Insert(0, open);
        return rings;
    }

    /// <summary>A run of coedges as points in (u, v), sixteen to each.</summary>
    private static List<Vec2d> Traced(List<Coedge> run)
    {
        var points = new List<Vec2d>();
        foreach (var c in run)
        {
            const int n = 16;
            for (int k = 0; k < n; k++)
            {
                if (c.Edge.IsDegenerate) { points.Add(Vec2d.Lerp(c.UvStart, c.UvEnd, (double)k / n)); continue; }
                double t = c.Edge.T0 + (c.Edge.T1 - c.Edge.T0) * k / n;
                points.Add(c.Pcurve.At(c.Forward ? t : c.Edge.T0 + c.Edge.T1 - t));
            }
        }
        return points;
    }

    /// <summary>The area a run of coedges goes round in (u, v), counter-clockwise positive (as if closed from its end to its start).</summary>
    private static double Swept(List<Coedge> run)
    {
        var points = Traced(run);
        double sum = 0;
        for (int i = 1; i + 1 < points.Count; i++) sum += 0.5 * Vec2d.Cross(points[i] - points[0], points[i + 1] - points[0]);
        return sum;
    }

    /// <summary>A pcurve rewritten for the re-measured edge parameter and surface parameters.</summary>
    private static string Pcurve(Curve2 c, Edge e, Remap t, Remap2 on)
    {
        Vec2d Pt(Vec2d p) => on.Point(p);
        Vec2d Vc(Vec2d d) => on.Vector(d);
        // An ellipse OpenCascade can write as one: turned as the edge's own curve was, its two axes come out
        // square to each other, the first no shorter than the second, and neither nothing.
        bool Proper(Ellipse2 el)
        {
            double phi = -t.C;
            Vec2d a = Vc(el.A), b = Vc(el.B);
            Vec2d major = a * Math.Cos(phi) + b * Math.Sin(phi), minor = b * Math.Cos(phi) - a * Math.Sin(phi);
            double ra = major.Length, rb = minor.Length;
            return rb > 1e-9 * ra && ra >= rb * (1 - 1e-12) && Math.Abs(Vec2d.Dot(major, minor)) <= 1e-9 * ra * rb;
        }
        switch (c)
        {
            case Line2 l:
                {
                    // q(t') = M(P) + (t' − c)/k · M(D).
                    var d = Vc(l.D) / t.K;
                    // A trace that runs along one of the surface's own lines to within rounding runs along it
                    // exactly. (A seam read from a file is found from its two ends, and their u differ in the
                    // seventeenth digit. OpenCascade takes a seam's trace for one only if it is exactly upright:
                    // given one that leans by 1e-17 it says the face is valid, then draws nothing of it and
                    // counts its area as nought. The side of every can, cup and chamfered foot came out so.)
                    if (Math.Abs(d.X) <= 1e-12 * Math.Abs(d.Y)) d = new Vec2d(0, d.Y);
                    else if (Math.Abs(d.Y) <= 1e-12 * Math.Abs(d.X)) d = new Vec2d(d.X, 0);
                    var p = Pt(l.P) - d * t.C;
                    if (Math.Abs(d.Length - 1) <= 1e-12) return $"1 {P(p)} {P(d)} ";
                    // Not at one unit per unit of parameter: OpenCascade's 2D line cannot say that, a two-point spline can.
                    double t0 = t.Of(e.T0), t1 = t.Of(e.T1);
                    return $"7 0 0  1 2 2  {P(p + d * t0)}  {P(p + d * t1)} \n {N(t0)} 2 {N(t1)} 2";
                }
            case Ellipse2 el when e.Curve is not Ellipse3 || !Proper(el):
                {
                    // (Or the edge is an ellipse, but its trace is not one OpenCascade can write: an arc seen edge-on
                    // by a flat face it stands square to, which an edge kept beside its face may be, has a trace
                    // that runs out along a line and back, both its axes one way. OpenCascade refuses to make
                    // that ellipse, and what its reader then does is worse than refusing: it leaves the record
                    // out without a word and takes every later trace in the file for the one before it.)
                    // The trace is an ellipse by the edge's parameter, but the edge itself is no ellipse (the edge of an
                    // arc wrapped round a cylinder: a spline in space, an ellipse in the cylinder's own angle and
                    // height). OpenCascade's ellipse counts its parameter from its longer axis, and the edge's curve
                    // cannot be turned to match as an ellipse's own is. So the trace goes as a spline that follows it
                    // at the same parameter (to 1e-12 of the parameter plane's units: as good as exact).
                    var follows = Followed.Spline(u => new Vec3d(el.At(u).X, el.At(u).Y, 0), u => new Vec3d(el.Deriv(u).X, el.Deriv(u).Y, 0),
                        u => new Vec3d(-(el.A.X * Math.Cos(u) + el.B.X * Math.Sin(u)), -(el.A.Y * Math.Cos(u) + el.B.Y * Math.Sin(u)), 0),
                        e.T0, e.T1, Array.Empty<double>(), 1e-12, () => Refuse("an ellipse in a face's parameter plane that cannot be followed"));
                    return Spline(follows, p => P(Pt(p.XY)), t);
                }
            case Ellipse2 el:
                {
                    // The same turn to the major axis as the edge's own curve got (its parameter shift says how much).
                    double phi = -t.C;
                    Vec2d a = Vc(el.A), b = Vc(el.B);
                    var major = a * Math.Cos(phi) + b * Math.Sin(phi); var minor = b * Math.Cos(phi) - a * Math.Sin(phi);
                    double ra = major.Length, rb = minor.Length;
                    string frame = $"{P(Pt(el.O))} {P(major / ra)} {P(minor / rb)}";
                    return Math.Abs(ra - rb) <= 1e-12 * ra ? $"2 {frame} {N(ra)}" : $"3 {frame} {N(ra)} {N(rb)}";
                }
            case BSpline2 b:
                return Spline(b.Curve, p => P(Pt(p.XY)), t);
            case ProjectedCurve2 pr:
                {
                    // OpenCascade has no such curve: it gets a spline that stays within 1e-7 of the trace in space, inside
                    // the 1e-6 such an edge is declared with. (Tighter would need thousands of control points, which
                    // OpenCascade's checker takes minutes to get through.)
                    // An edge kept where a file has it, beside its face, is declared as loose as it lies (twice
                    // the gap: see Measure), and its trace is followed to a hundredth of the gap: well inside
                    // what is declared. To 1e-7 the trace of an edge half a tenth of a millimetre off a spline
                    // surface cannot be followed in any number of pieces worth handing over; its slope turns a
                    // little at every one of the surface's knots it crosses.
                    double gap = 0;
                    for (int i = 0; i <= 8; i++)
                    {
                        double at = pr.T0 + (pr.T1 - pr.T0) * i / 8;
                        var uv = pr.At(at);
                        gap = Math.Max(gap, Vec3d.Distance(pr.Surface.At(uv.X, uv.Y), pr.Curve.At(at)));
                    }
                    return Spline(pr.ToSpline(Math.Max(1e-7, 0.01 * gap)).Curve, p => P(Pt(p.XY)), t);
                }
            default: throw Refuse($"a {c.GetType().Name}");
        }
    }
}
