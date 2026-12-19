using System.Text;
using TarazedCad.Mathematics;
using TarazedCad.Step;

namespace TarazedCad.Kernel.Brep;

// STEP export of exact solids, written by TarazedCad itself.
//
// STEP describes a solid the same way this kernel does: faces cut out of surfaces by loops of edges that lie on
// curves. So a shape is written entity for entity:
//
//   Solid   → MANIFOLD_SOLID_BREP (BREP_WITH_VOIDS when it encloses hollow spaces) of CLOSED_SHELLs
//   Face    → ADVANCED_FACE on a PLANE, CYLINDRICAL_SURFACE, CONICAL_SURFACE, SPHERICAL_SURFACE, TOROIDAL_SURFACE,
//             SURFACE_OF_LINEAR_EXTRUSION, SURFACE_OF_REVOLUTION or B_SPLINE_SURFACE
//   Loop    → FACE_OUTER_BOUND / FACE_BOUND around an EDGE_LOOP of ORIENTED_EDGEs
//   Edge    → EDGE_CURVE on a LINE, CIRCLE, ELLIPSE or B_SPLINE_CURVE between two VERTEX_POINTs
//
// Three differences have to be bridged:
//  * STEP's round surfaces are always given by a right-handed axis system and have their normal pointing away from
//    the axis (or centre). Ours can be mirror images, so each face works out whether the two normals agree.
//  * STEP wants a face's loops counter-clockwise as seen from outside the solid; ours are counter-clockwise about the
//    surface's own normal. On a face whose outside is the other side they are written backwards.
//  * STEP has no squashed sphere, cone or torus. Those are written as B-spline surfaces, which describe them exactly.
//
// Edges carry only their curve in space (no curves in the faces' parameter planes), and the collapsed edges at poles
// and tips are left out: that is what STEP readers expect.

/// <summary>Writes the solids of one shape into a STEP file being written.</summary>
internal sealed class StepBrepWriter
{
    private readonly StepEmitter _e;
    // Each vertex, edge and curve is written once and shared by everything that uses it.
    private readonly Dictionary<Vertex, long> _vertices = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<Edge, long> _edges = new(ReferenceEqualityComparer.Instance);

    public StepBrepWriter(StepEmitter e) { _e = e; }

    private static string R(double v) => StepEmitter.R(v);

    /// <summary>Writes every solid of the shape under the given name; the faces come back in the shape's own face order.</summary>
    public StepWritten Write(BrepShape shape, string name)
    {
        var solids = new List<long>(); var faces = new List<long>();
        foreach (var solid in shape.Solids)
        {
            // The skins of the solid: sets of faces connected through shared edges. More than one means hollow
            // spaces inside; the skin with positive volume is the outer one, the others (inside out) are the voids.
            var skins = Skins(solid);
            var isVoid = new bool[skins.Count];
            if (skins.Count > 1)
                for (int k = 0; k < skins.Count; k++)
                    isVoid[k] = MassProps.Compute(new BrepShape((BrepKernel)shape.Kernel, new[] { new Solid(skins[k].Select(i => solid.Faces[i])) })).Volume < 0;
            if (isVoid.All(v => v)) throw new KernelException("STEP export: a solid has no outer skin.");

            // A void's faces are written facing out of the hollow (as if it were a solid of its own) and the whole
            // shell is then marked as reversed; that is the form other programs write and read.
            var skinOf = new int[solid.Faces.Count];
            for (int k = 0; k < skins.Count; k++) foreach (int i in skins[k]) skinOf[i] = k;
            var ids = new long[solid.Faces.Count];
            for (int i = 0; i < ids.Length; i++) ids[i] = FaceOut(solid.Faces[i], isVoid[skinOf[i]]);
            faces.AddRange(ids);

            var shells = skins.Select(s => _e.Ent($"CLOSED_SHELL('',({StepEmitter.Refs(s.Select(i => ids[i]))}))")).ToList();
            var outers = Enumerable.Range(0, skins.Count).Where(k => !isVoid[k]).ToList();
            var voids = Enumerable.Range(0, skins.Count).Where(k => isVoid[k]).ToList();
            for (int n = 0; n < outers.Count; n++)
            {
                // Every void belongs to the first outer skin (a proper solid has only one).
                if (n == 0 && voids.Count > 0)
                {
                    var oriented = voids.Select(k => _e.Ent($"ORIENTED_CLOSED_SHELL('',*,#{shells[k]},.F.)")).ToList();
                    solids.Add(_e.Ent($"BREP_WITH_VOIDS({StepEmitter.Str(name)},#{shells[outers[n]]},({StepEmitter.Refs(oriented)}))"));
                }
                else solids.Add(_e.Ent($"MANIFOLD_SOLID_BREP({StepEmitter.Str(name)},#{shells[outers[n]]})"));
            }
        }
        return new StepWritten(solids, faces);
    }

    /// <summary>The faces of a solid grouped into skins: faces that share an edge are in the same skin.</summary>
    internal static List<List<int>> Skins(Solid solid)
    {
        int n = solid.Faces.Count;
        var parent = Enumerable.Range(0, n).ToArray();
        int Find(int x) { while (parent[x] != x) x = parent[x] = parent[parent[x]]; return x; }
        var firstUse = new Dictionary<Edge, int>(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < n; i++)
            foreach (var l in solid.Faces[i].Loops)
                foreach (var c in l.Coedges)
                {
                    if (c.Edge.IsDegenerate) continue;
                    if (firstUse.TryGetValue(c.Edge, out int j)) parent[Find(i)] = Find(j); else firstUse[c.Edge] = i;
                }
        var groups = new Dictionary<int, List<int>>();
        var order = new List<List<int>>();
        for (int i = 0; i < n; i++)
        {
            int r = Find(i);
            if (!groups.TryGetValue(r, out var g)) { groups[r] = g = new List<int>(); order.Add(g); }
            g.Add(i);
        }
        return order;
    }

    // ---- topology ----

    private long VertexOut(Vertex v) => _vertices.TryGetValue(v, out var id) ? id : _vertices[v] = _e.Ent($"VERTEX_POINT('',#{_e.Point(v.P)})");

    /// <summary>EDGE_CURVE from the edge's first vertex to its second, along the curve's own direction (hence the final .T.).</summary>
    private long EdgeOut(Edge e)
    {
        if (_edges.TryGetValue(e, out var id)) return id;
        long v0 = VertexOut(e.V0), v1 = VertexOut(e.V1), curve = CurveOut(e.Curve!);
        return _edges[e] = _e.Ent($"EDGE_CURVE('',#{v0},#{v1},#{curve},.T.)");
    }

    /// <summary>One face. <paramref name="turned"/>: write it facing the other way (the faces of a void).</summary>
    private long FaceOut(Face f, bool turned)
    {
        bool sense = f.Sense != turned;
        var (surface, opposite) = SurfaceOut(f);
        var bounds = new List<long>();
        for (int li = 0; li < f.Loops.Count; li++)
        {
            var real = f.Loops[li].Coedges.Where(c => !c.Edge.IsDegenerate).ToList();
            long loop;
            if (real.Count == 0) loop = _e.Ent($"VERTEX_LOOP('',#{VertexOut(f.Loops[li].Coedges[0].Start)})");
            else
            {
                // Seen from outside the solid the loop runs as stored when the outside is the surface's natural side,
                // and the other way round otherwise.
                var run = sense ? real.Select(c => (c.Edge, c.Forward)) : Enumerable.Reverse(real).Select(c => (c.Edge, !c.Forward));
                var oriented = run.Select(x => (Edge: EdgeOut(x.Edge), x.Item2)).ToList()
                    .Select(x => _e.Ent($"ORIENTED_EDGE('',*,*,#{x.Edge},{(x.Item2 ? ".T." : ".F.")})")).ToList();
                loop = _e.Ent($"EDGE_LOOP('',({StepEmitter.Refs(oriented)}))");
            }
            bounds.Add(_e.Ent($"{(li == 0 ? "FACE_OUTER_BOUND" : "FACE_BOUND")}('',#{loop},.T.)"));
        }
        // same_sense: the outside is on the side of the STEP surface's normal.
        return _e.Ent($"ADVANCED_FACE('',({StepEmitter.Refs(bounds)}),#{surface},{(sense != opposite ? ".T." : ".F.")})");
    }

    // ---- curves ----

    private long Vector(Vec3d d) => _e.Ent($"VECTOR('',#{_e.Dir(d.Normalized())},{R(d.Length)})");

    private long CurveOut(Curve3 c)
    {
        switch (c)
        {
            case Line3 l:
                // The vector keeps its length, so the STEP line has the same parameter as ours.
                return _e.Ent($"LINE('',#{_e.Point(l.P)},#{Vector(l.D)})");
            case Ellipse3 el when el.IsCircle(out var r):
                return _e.Ent($"CIRCLE('',#{_e.Axis(el.O, Vec3d.Cross(el.A, el.B).Normalized(), el.A.Normalized())},{R(r)})");
            case Ellipse3 el:
                {
                    // STEP wants the two principal axes. Ours may be any pair of conjugate half-diameters (after a
                    // shear); the point furthest from the centre is at the angle t0 below, and the axes are the
                    // point there and the direction of travel there.
                    double t0 = 0.5 * Math.Atan2(2 * Vec3d.Dot(el.A, el.B), el.A.LengthSquared - el.B.LengthSquared);
                    Vec3d major = el.A * Math.Cos(t0) + el.B * Math.Sin(t0), minor = el.B * Math.Cos(t0) - el.A * Math.Sin(t0);
                    return _e.Ent($"ELLIPSE('',#{_e.Axis(el.O, Vec3d.Cross(major, minor).Normalized(), major.Normalized())},{R(major.Length)},{R(minor.Length)})");
                }
            case BSpline3 b:
                {
                    var (knots, mults) = Knots(b.Knots);
                    string poles = StepEmitter.Refs(b.Poles.Select(_e.Point).ToList());
                    if (b.Weights == null)
                        return _e.Ent($"B_SPLINE_CURVE_WITH_KNOTS('',{b.Degree},({poles}),.UNSPECIFIED.,.F.,.F.,({mults}),({knots}),.UNSPECIFIED.)");
                    return _e.Ent($"( BOUNDED_CURVE() B_SPLINE_CURVE({b.Degree},({poles}),.UNSPECIFIED.,.F.,.F.) B_SPLINE_CURVE_WITH_KNOTS(({mults}),({knots}),.UNSPECIFIED.) CURVE() GEOMETRIC_REPRESENTATION_ITEM() RATIONAL_B_SPLINE_CURVE(({string.Join(",", b.Weights.Select(R))})) REPRESENTATION_ITEM('') )");
                }
            default: throw new KernelException("STEP export: unsupported curve.");
        }
    }

    /// <summary>A written-out knot vector as STEP has it: each distinct knot once, and how often it repeats.</summary>
    private static (string Knots, string Mults) Knots(IReadOnlyList<double> full)
    {
        var k = new List<double>(); var m = new List<int>();
        foreach (double x in full)
        {
            if (k.Count > 0 && x == k[^1]) m[^1]++;
            else { k.Add(x); m.Add(1); }
        }
        return (string.Join(",", k.Select(R)), string.Join(",", m));
    }

    // ---- surfaces ----

    /// <summary>
    /// The basis of an offset surface as it can be written for one: a kind STEP has and this program's reader makes
    /// an offset of, and smooth by its knots. Null otherwise.
    /// </summary>
    /// <remarks>
    /// Smooth by its knots: no inner knot of a spline written as often as the spline's degree, which would say
    /// "a corner may be here". OpenCascade's STEP reader (FreeCAD's, and many another program's) goes by that:
    /// it will not make an offset surface off a basis whose knots allow a corner, and drops the face from the
    /// body without saying so. A curve this kernel has carried on past its ends has such knots at its old ends and
    /// no corner there; it is written with the knots it needs (<see cref="BSpline3.Smoothest"/>).
    /// </remarks>
    private static Surface? Written(Surface basis)
    {
        static bool Smooth(double[] knots, int degree, int poles)
        {
            int run = 0;
            for (int i = degree + 1; i < poles; i++)
            {
                run = knots[i] == knots[i - 1] && i > degree + 1 ? run + 1 : 1;
                if (run >= degree) return false;
            }
            return true;
        }
        static BSpline3? Curve(BSpline3 c) => c.Smoothest() is var s && s.DeepestKnot < s.Degree ? s : null;
        return basis switch
        {
            BSplineSurface b => Smooth(b.UKnots, b.UDegree, b.Poles.GetLength(0)) && Smooth(b.VKnots, b.VDegree, b.Poles.GetLength(1)) ? b : null,
            CylinderSurface c => c,
            ExtrusionSurface { Basis: Ellipse3 } x => x,
            ExtrusionSurface { Basis: BSpline3 pushed } x => Curve(pushed) is { } s ? ReferenceEquals(s, pushed) ? x : new ExtrusionSurface(s, x.D) : null,
            RevolutionSurface { Gen: BSpline3 turned } r => Curve(turned) is { } s ? ReferenceEquals(s, turned) ? r : new RevolutionSurface(r.Local, s) : null,
            _ => null,
        };
    }

    /// <summary>
    /// Writes the face's surface. Opposite: the STEP surface's normal points the other way than ours (∂u × ∂v).
    /// </summary>
    private (long Id, bool Opposite) SurfaceOut(Face f)
    {
        switch (f.Surface)
        {
            case PlaneSurface p:
                return (_e.Ent($"PLANE('',#{_e.Axis(p.O, Vec3d.Cross(p.X, p.Y).Normalized(), p.X.Normalized())})"), false);

            case CylinderSurface c when c.TryRound(out var axis, out var r):
                // A STEP cylinder's normal points away from the axis. Ours does when (A, B, C) is right-handed.
                return (_e.Ent($"CYLINDRICAL_SURFACE('',#{_e.Axis(c.O, axis, c.A.Normalized())},{R(r)})"), LeftHanded(c.A, c.B, c.C));

            case CylinderSurface c:
                // Not round (an ellipse, or a circle pushed along a slanted line): the ellipse swept along C.
                return (_e.Ent($"SURFACE_OF_LINEAR_EXTRUSION('',#{CurveOut(new Ellipse3(c.O, c.A, c.B))},#{Vector(c.C)})"), false);

            case ExtrusionSurface x:
                return (_e.Ent($"SURFACE_OF_LINEAR_EXTRUSION('',#{CurveOut(x.Basis)},#{Vector(x.D)})"), false);

            case ConeSurface k when k.TryRound(out var axis):
                {
                    // The face's own half of the double cone: where the radius factor R0 + v·DR is furthest from 0.
                    double v = Samples(f).OrderByDescending(uv => Math.Abs(k.R0 + uv.Y * k.DR)).First().Y;
                    double s = k.A.Length, rho = k.R0 + v * k.DR;
                    bool opposite = LeftHanded(k.A, k.B, k.C) != (rho < 0);
                    if (Math.Abs(k.DR) * s < 1e-12 * k.C.Length)
                        return (_e.Ent($"CYLINDRICAL_SURFACE('',#{_e.Axis(k.O, axis, k.A.Normalized())},{R(Math.Abs(rho) * s)})"), opposite);
                    // STEP: a point on the axis, the radius there, and the half angle; the radius grows along the
                    // axis direction. The point is taken at the sampled height, where the radius is not zero.
                    bool grows = (rho > 0) == (k.DR > 0);
                    long place = _e.Axis(k.O + k.C * v, grows ? axis : -axis, k.A.Normalized());
                    return (_e.Ent($"CONICAL_SURFACE('',#{place},{R(Math.Abs(rho) * s)},{R(Math.Atan(Math.Abs(k.DR) * s / k.C.Length))})"), opposite);
                }

            case SphereSurface sp when sp.TryRound(out var r):
                return (_e.Ent($"SPHERICAL_SURFACE('',#{_e.Axis(sp.O, sp.C.Normalized(), sp.A.Normalized())},{R(r)})"), LeftHanded(sp.A, sp.B, sp.C));

            case TorusSurface t when t.TryRound(out var s):
                {
                    // With a negative ring radius ours is the same torus described from the far side, and its normal
                    // points into the tube.
                    bool opposite = LeftHanded(t.A, t.B, t.C) != (t.R < 0);
                    long place = _e.Axis(t.O, t.C.Normalized(), t.A.Normalized());
                    double major = Math.Abs(t.R) * s, minor = Math.Abs(t.Rt) * s;
                    if (major > minor * (1 + 1e-9)) return (_e.Ent($"TOROIDAL_SURFACE('',#{place},{R(major)},{R(minor)})"), opposite);
                    // The tube reaches the axis and the surface passes through itself there. STEP's name for that is
                    // a degenerate torus, of which a face uses the outer part (an apple) or the inner part (a lemon):
                    // the part where the distance factor R + r·cos v has the sign of R.
                    double v = Samples(f).OrderByDescending(uv => Math.Abs(t.R + t.Rt * Math.Cos(uv.Y))).First().Y;
                    bool outer = (t.R + t.Rt * Math.Cos(v) > 0) == (t.R > 0);
                    return (_e.Ent($"DEGENERATE_TOROIDAL_SURFACE('',#{place},{R(major)},{R(minor)},{(outer ? ".T." : ".F.")})"), opposite);
                }

            case LoftSurface l:
                // STEP has no surface "through these curves": its B-spline form with the same outside. The
                // unweighted form (exact for lines and splines, arcs followed to 2e-9 mm), not the exact weighted
                // one for arcs: programs built on OpenCascade measure a body read from the weighted form up to
                // 1 % wrong in volume (see LoftSurface.ToSpline), and a great many STEP readers are.
                return SurfaceOut(new Face(l.ToSpline(2e-9, false, out _), f.Sense, f.Loops));

            case OffsetSurface o:
                {
                    // STEP has an offset surface of its own (OFFSET_SURFACE: a basis and a distance along the
                    // basis's normal), exact and three lines long. It is written wherever the basis is a surface
                    // STEP has and the face lies within the basis's own range (the same question as for handing
                    // the face to OpenCascade, and the same answer: OcctText.AsOffset), and this program's own
                    // reader makes this kernel's offset surface of it again.
                    // Elsewhere (a face that runs on past the last line of a lofted basis, a basis that has been
                    // squashed or has a corner along one of its knots) the spline surface that follows this one
                    // over the face to 2e-8 mm.
                    if (OcctText.AsOffset(o, f, thin: true) is { } exact && Written(exact.Basis) is { } off)
                    {
                        var (basis, opposite) = SurfaceOut(new Face(off, f.Sense, f.Loops));
                        // (Along STEP's normal of the basis, which is ours or its opposite.)
                        return (_e.Ent($"OFFSET_SURFACE('',#{basis},{R(opposite ? -exact.D : exact.D)},.F.)"), opposite);
                    }
                    return SurfaceOut(new Face(o.ToSpline(2e-8, f), f.Sense, f.Loops));
                }

            case BSplineSurface b:
                {
                    // The same control points, weights and knots: STEP's spline surface is ours, with our (u, v) and
                    // so our normal. The control points are listed row by row (all of the first u, then the next).
                    int nu = b.Poles.GetLength(0), nv = b.Poles.GetLength(1);
                    var rows = new List<string>(); var wrows = new List<string>();
                    for (int i = 0; i < nu; i++)
                    {
                        rows.Add("(" + StepEmitter.Refs(Enumerable.Range(0, nv).Select(j => _e.Point(b.Poles[i, j])).ToList()) + ")");
                        if (b.Weights != null) wrows.Add("(" + string.Join(",", Enumerable.Range(0, nv).Select(j => R(b.Weights[i, j]))) + ")");
                    }
                    var (uk, um) = Knots(b.UKnots); var (vk, vm) = Knots(b.VKnots);
                    string closed = b.UClosed ? ".T." : ".F.";
                    if (b.Weights == null)
                        return (_e.Ent($"B_SPLINE_SURFACE_WITH_KNOTS('',{b.UDegree},{b.VDegree},({string.Join(",", rows)}),.UNSPECIFIED.,{closed},.F.,.F.,({um}),({vm}),({uk}),({vk}),.UNSPECIFIED.)"), false);
                    return (_e.Ent($"( BOUNDED_SURFACE() B_SPLINE_SURFACE({b.UDegree},{b.VDegree},({string.Join(",", rows)}),.UNSPECIFIED.,{closed},.F.,.F.) B_SPLINE_SURFACE_WITH_KNOTS(({um}),({vm}),({uk}),({vk}),.UNSPECIFIED.) GEOMETRIC_REPRESENTATION_ITEM() RATIONAL_B_SPLINE_SURFACE(({string.Join(",", wrows)})) REPRESENTATION_ITEM('') SURFACE() )"), false);
                }

            default:
                {
                    // Everything else is a curve turned about an axis and then placed by an affine map: a squashed
                    // sphere, cone or torus, a revolved ellipse or spline.
                    var (local, gen) = AsRevolution(f.Surface);
                    if (IsSimilarity(local))
                    {
                        // Round: a true surface of revolution. Turning counter-clockwise about the local Z looks
                        // clockwise in a mirrored placement, so there the axis is given the other way round; the
                        // STEP surface then has exactly our (u, v) and so our normal.
                        var z = local.TransformVector(Vec3d.UnitZ).Normalized();
                        long axis1 = _e.Ent($"AXIS1_PLACEMENT('',#{_e.Point(local.TransformPoint(Vec3d.Zero))},#{_e.Dir(BrepShape.Det3(local) > 0 ? z : -z)})");
                        return (_e.Ent($"SURFACE_OF_REVOLUTION('',#{CurveOut(gen.Transformed(local))},#{axis1})"), false);
                    }
                    var uv = Samples(f).ToList();
                    return (RevolvedSpline(local, gen, uv.Min(p => p.Y), uv.Max(p => p.Y)), false);
                }
        }
    }

    private static bool LeftHanded(Vec3d a, Vec3d b, Vec3d c) => Vec3d.Dot(Vec3d.Cross(a, b), c) < 0;

    /// <summary>A move, turn, mirror or equal scale: the maps that keep a surface of revolution one.</summary>
    internal static bool IsSimilarity(Mat4d m)
    {
        Vec3d x = m.TransformVector(Vec3d.UnitX), y = m.TransformVector(Vec3d.UnitY), z = m.TransformVector(Vec3d.UnitZ);
        double l = x.Length;
        const double e = 1e-9;
        return l > 0 && Math.Abs(y.Length - l) <= e * l && Math.Abs(z.Length - l) <= e * l
            && Math.Abs(Vec3d.Dot(x, y)) <= e * l * l && Math.Abs(Vec3d.Dot(x, z)) <= e * l * l && Math.Abs(Vec3d.Dot(y, z)) <= e * l * l;
    }

    /// <summary>Points of the face's boundary in its (u, v) plane: the ends and the middle of every edge.</summary>
    private static IEnumerable<Vec2d> Samples(Face f)
    {
        foreach (var l in f.Loops)
            foreach (var c in l.Coedges)
                for (int i = 0; i <= 8; i++)
                    yield return c.Pcurve.At(c.Edge.T0 + (c.Edge.T1 - c.Edge.T0) * i / 8);
    }

    /// <summary>
    /// Any of the turned surfaces in one form: the curve Gen(v) in a local frame, turned by u about the local Z axis,
    /// then placed by Local. The (u, v) are the surface's own.
    /// </summary>
    internal static (Mat4d Local, Curve3 Gen) AsRevolution(Surface s) => s switch
    {
        RevolutionSurface r => (r.Local, r.Gen),
        // (R0 + v·DR, 0, v): a straight line.
        ConeSurface k => (Mat4d.FromBasis(k.O, k.A, k.B, k.C), new Line3(new Vec3d(k.R0, 0, 0), new Vec3d(k.DR, 0, 1))),
        // (cos v, 0, sin v): the unit circle in the XZ plane.
        SphereSurface sp => (Mat4d.FromBasis(sp.O, sp.A, sp.B, sp.C), new Ellipse3(Vec3d.Zero, Vec3d.UnitX, Vec3d.UnitZ)),
        // (R + r·cos v, 0, r·sin v): the tube's circle.
        TorusSurface t => (Mat4d.FromBasis(t.O, t.A, t.B, t.C), new Ellipse3(new Vec3d(t.R, 0, 0), Vec3d.UnitX * t.Rt, Vec3d.UnitZ * t.Rt)),
        _ => throw new KernelException("STEP export: unsupported surface."),
    };

    /// <summary>
    /// A turned surface under any affine placement as a rational B-spline surface. A full circle is exactly a
    /// degree-2 rational spline with nine control points on a square (weights 1 at the side middles, √½ at the
    /// corners); turning each control point of the generating curve round that square, weights multiplied, gives the
    /// surface, and an affine map of the control points maps the surface. (The NURBS Book, algorithm A8.1.)
    /// </summary>
    private long RevolvedSpline(Mat4d local, Curve3 gen, double v0, double v1)
    {
        var (deg, knots, poles, weights) = AsSpline(gen, v0, v1);
        double h = Math.Sqrt(0.5);
        (double X, double Y, double W)[] ring = { (1, 0, 1), (1, 1, h), (0, 1, 1), (-1, 1, h), (-1, 0, 1), (-1, -1, h), (0, -1, 1), (1, -1, h), (1, 0, 1) };
        var rows = new List<string>(); var wrows = new List<string>();
        foreach (var (cx, cy, cw) in ring)
        {
            var ids = poles.Select(g => _e.Point(local.TransformPoint(new Vec3d(g.X * cx - g.Y * cy, g.X * cy + g.Y * cx, g.Z)))).ToList();
            rows.Add("(" + StepEmitter.Refs(ids) + ")");
            wrows.Add("(" + string.Join(",", weights.Select(w => R(w * cw))) + ")");
        }
        var (vk, vm) = Knots(knots);
        return _e.Ent($"( BOUNDED_SURFACE() B_SPLINE_SURFACE(2,{deg},({string.Join(",", rows)}),.UNSPECIFIED.,.F.,.F.,.F.) B_SPLINE_SURFACE_WITH_KNOTS((3,2,2,2,3),({vm}),(0.,0.25,0.5,0.75,1.),({vk}),.UNSPECIFIED.) GEOMETRIC_REPRESENTATION_ITEM() RATIONAL_B_SPLINE_SURFACE(({string.Join(",", wrows)})) REPRESENTATION_ITEM('') SURFACE() )");
    }

    /// <summary>The piece of a curve from a to b as a (rational) B-spline: degree, written-out knots, control points, weights.</summary>
    private static (int Degree, double[] Knots, Vec3d[] Poles, double[] Weights) AsSpline(Curve3 c, double a, double b)
    {
        switch (c)
        {
            case Line3 l:
                if (!(b > a)) b = a + 1;
                return (1, new[] { a, a, b, b }, new[] { l.At(a), l.At(b) }, new[] { 1.0, 1.0 });
            case Ellipse3 el:
                {
                    // Arcs of at most a quarter turn; each is three control points: its two ends (weight 1) and the
                    // point where the end tangents meet (weight cos of half the arc's angle).
                    if (!(b > a)) { a = 0; b = MathX.TwoPi; }
                    int n = Math.Max(1, (int)Math.Ceiling((b - a) / (Math.PI / 2) - 1e-9));
                    double step = (b - a) / n, half = step / 2;
                    var poles = new List<Vec3d> { el.At(a) }; var w = new List<double> { 1 }; var k = new List<double> { a, a, a };
                    for (int i = 0; i < n; i++)
                    {
                        double mid = a + step * (i + 0.5), end = i == n - 1 ? b : a + step * (i + 1);
                        poles.Add(el.O + (el.A * Math.Cos(mid) + el.B * Math.Sin(mid)) / Math.Cos(half)); w.Add(Math.Cos(half));
                        poles.Add(el.At(end)); w.Add(1);
                        k.Add(end); k.Add(end);
                    }
                    k.Add(b);
                    return (2, k.ToArray(), poles.ToArray(), w.ToArray());
                }
            case BSpline3 s:
                return (s.Degree, s.Knots, s.Poles, s.Weights ?? Enumerable.Repeat(1.0, s.Poles.Length).ToArray());
            default: throw new KernelException("STEP export: unsupported curve.");
        }
    }
}

/// <summary>STEP export of whole designs from the Tarazed kernel: the component tree handed to <see cref="StepAssemblyWriter"/>.</summary>
internal static class StepExport
{
    /// <summary>
    /// Writes the trees (already <see cref="ExportNode.Normalized"/>: rigid placements only). A body's own transform
    /// is applied to its geometry, exactly, whatever kind of matrix it is.
    /// </summary>
    public static void Write(string path, IReadOnlyList<ExportNode> tops, Func<Shape, BrepShape> native)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new KernelException("STEP export: no file name given.");
        if (tops.Sum(t => t.BodyCount) == 0) throw new KernelException("STEP export: there is nothing to export.");
        StepNode Node(ExportNode n)
        {
            var o = new StepNode { Name = n.Name, Transform = n.Transform };
            foreach (var b in n.Bodies)
            {
                var shape = native(b.Shape);
                var placed = b.Transform.IsIdentity ? shape : shape.Transformed(b.Transform);
                o.Bodies.Add(new StepBody
                {
                    Name = b.Name, Color = b.Color, FaceColors = b.FaceColors,
                    Key = Key(placed, b),
                    Write = (e, name) => new StepBrepWriter(e).Write(placed, name),
                });
            }
            foreach (var c in n.Children) o.Children.Add(Node(c));
            return o;
        }
        try { StepAssemblyWriter.Write(path, tops.Select(Node).ToList()); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new KernelException("STEP export: could not write the file. " + e.Message); }
    }

    /// <summary>Everything about a body that ends up in the file, so equal bodies can be recognised.</summary>
    private static string Key(BrepShape placed, ExportItem b)
    {
        var sb = new StringBuilder(placed.CacheKey).Append('|').Append(b.Name).Append('|');
        if (b.Color is { } c) sb.Append(c.R).Append(',').Append(c.G).Append(',').Append(c.B).Append(',').Append(c.A);
        if (b.FaceColors != null)
            foreach (var (face, fc) in b.FaceColors.OrderBy(kv => kv.Key))
                sb.Append('|').Append(face).Append(':').Append(fc.R).Append(',').Append(fc.G).Append(',').Append(fc.B).Append(',').Append(fc.A);
        return sb.ToString();
    }
}
