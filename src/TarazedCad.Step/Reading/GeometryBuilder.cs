using System.Collections.Concurrent;
using TarazedCad.Mathematics;
using TarazedCad.Step.Geometry;
using TarazedCad.Step.Parsing;

namespace TarazedCad.Step.Reading;

/// <summary>Builds curve and surface objects from STEP entities (cached, thread safe). Coordinates stay in file units.</summary>
internal sealed class GeometryBuilder
{
    private readonly StepFile _f;
    // Caches by entity id (null = unsupported), shared by all
    // tessellator threads, so a curve used by many edges is built once.
    private readonly ConcurrentDictionary<long, Curve3?> _curves = new();
    private readonly ConcurrentDictionary<long, Surface3?> _surfaces = new();
    /// <summary>Radians per file angle unit (applied to CONICAL_SURFACE's semi-angle).</summary>
    public double AngleFactor { get; set; } = 1.0;
    /// <summary>Chord tolerance (file units) used to turn a COMPOSITE_CURVE into one polyline.</summary>
    public double CompositeDeflection { get; set; } = 0.01;

    public GeometryBuilder(StepFile f) { _f = f; }

    // ---- primitives ----
    /// <summary>CARTESIAN_POINT(name, coordinates) or VERTEX_POINT(name, point); a 2D point gets z = 0.</summary>
    public bool TryPoint(StepValue v, out Vec3d p)
    {
        p = default;
        var e = _f.Get(v);
        if (e == null) return false;
        if (e.Is("CARTESIAN_POINT")) return Coords(e.IsComplex ? e.PartArgs("CARTESIAN_POINT")! : e.Args, out p);
        if (e.Is("VERTEX_POINT")) return TryPoint(e.Arg(1), out p);
        return false;
    }

    private static bool Coords(StepValue[] args, out Vec3d p)
    {
        p = default;
        StepValue[] l = args.Length > 1 ? args[1].AsList() : args.Length == 1 ? args[0].AsList() : Array.Empty<StepValue>();
        if (l.Length < 2) return false;
        p = new Vec3d(l[0].AsDouble(0), l[1].AsDouble(0), l.Length > 2 ? l[2].AsDouble(0) : 0);
        return true;
    }

    public bool TryDirection(StepValue v, out Vec3d d)
    {
        d = default;
        var e = _f.Get(v);
        if (e == null || !e.Is("DIRECTION")) return false;
        return Coords(e.IsComplex ? e.PartArgs("DIRECTION")! : e.Args, out d);
    }

    /// <summary>
    /// AXIS2_PLACEMENT_3D(name, location, axis, ref_direction), AXIS1_PLACEMENT(name,
    /// location, axis) or AXIS2_PLACEMENT_2D(name, location, ref_direction) as a frame.
    /// A missing axis is +Z; for a missing reference direction see Frame.FromZX.
    /// </summary>
    public Frame? Axis2(StepValue v)
    {
        var e = _f.Get(v);
        if (e == null) return null;
        if (e.Is("AXIS2_PLACEMENT_3D"))
        {
            var a = e.IsComplex ? e.PartArgs("AXIS2_PLACEMENT_3D")! : e.Args;
            // simple: name, location, axis, ref ; complex part keeps the same layout
            if (!TryPoint(a.Length > 1 ? a[1] : StepValue.Missing, out var o)) return null;
            Vec3d z = Vec3d.UnitZ;
            if (a.Length > 2 && TryDirection(a[2], out var zz)) z = zz;
            Vec3d? x = null;
            if (a.Length > 3 && TryDirection(a[3], out var xx)) x = xx;
            return Frame.FromZX(o, z, x);
        }
        if (e.Is("AXIS1_PLACEMENT"))
        {
            if (!TryPoint(e.Arg(1), out var o)) return null;
            Vec3d z = Vec3d.UnitZ;
            if (TryDirection(e.Arg(2), out var zz)) z = zz;
            return Frame.FromZX(o, z, null);
        }
        if (e.Is("AXIS2_PLACEMENT_2D"))
        {
            if (!TryPoint(e.Arg(1), out var o)) return null;
            Vec3d x = Vec3d.UnitX;
            if (TryDirection(e.Arg(2), out var xx)) x = xx;
            return Frame.FromZX(o, Vec3d.UnitZ, x);
        }
        return null;
    }

    public Vec3d[] Points(StepValue list)
    {
        var l = list.AsList();
        var r = new List<Vec3d>(l.Length);
        foreach (var v in l) if (TryPoint(v, out var p)) r.Add(p);
        return r.ToArray();
    }

    // ---- curves ----
    public Curve3? GetCurve(StepValue v) => v.IsRef ? GetCurve(v.RefId) : null;

    public Curve3? GetCurve(long id)
    {
        if (_curves.TryGetValue(id, out var c)) return c;
        c = BuildCurve(_f.Get(id), 0);
        _curves[id] = c;
        return c;
    }

    /// <summary>
    /// Supported curves: LINE(name, point, VECTOR(name, direction, magnitude)), CIRCLE / ELLIPSE(name,
    /// position, radius [, semi_axis_2]), HYPERBOLA, PARABOLA, POLYLINE, the B-spline family, TRIMMED_CURVE (its basis
    /// curve; the edge's vertices do the trimming), SURFACE_CURVE / SEAM_CURVE / INTERSECTION_CURVE
    /// (their 3D curve) and COMPOSITE_CURVE (sampled into a polyline). Anything else, or a malformed
    /// entity, gives null and the edge is drawn straight. depth stops reference cycles.
    /// </summary>
    private Curve3? BuildCurve(StepEntity? e, int depth)
    {
        if (e == null || depth > 8) return null;
        try
        {
            if (e.Is("B_SPLINE_CURVE") || e.IsAny("B_SPLINE_CURVE_WITH_KNOTS", "BEZIER_CURVE", "QUASI_UNIFORM_CURVE", "UNIFORM_CURVE")) return BuildBSplineCurve(e);
            if (e.Is("LINE"))
            {
                var a = e.IsComplex ? e.PartArgs("LINE")! : e.Args;
                if (!TryPoint(a.Length > 1 ? a[1] : StepValue.Missing, out var o)) return null;
                var ve = _f.Get(a.Length > 2 ? a[2] : StepValue.Missing);
                Vec3d d = Vec3d.UnitX;
                if (ve != null && ve.Is("VECTOR") && TryDirection(ve.Arg(1), out var dd)) d = dd;
                else if (ve != null && TryDirection(a[2], out var d2)) d = d2;
                return new LineCurve(o, d);
            }
            if (e.Is("CIRCLE") || e.Is("ELLIPSE"))
            {
                bool circle = e.Is("CIRCLE");
                var a = e.IsComplex ? e.PartArgs(circle ? "CIRCLE" : "ELLIPSE")! : e.Args;
                var f = Axis2(a.Length > 1 ? a[1] : StepValue.Missing);
                if (f == null) return null;
                if (circle) return new CircleCurve(f.Value, a[2].AsDouble());
                return new EllipseCurve(f.Value, a[2].AsDouble(), a[3].AsDouble());
            }
            if (e.Is("HYPERBOLA") || e.Is("PARABOLA"))
            {
                // HYPERBOLA(name, position, semi_axis, semi_imag_axis); PARABOLA(name, position, focal_dist).
                bool hyperbola = e.Is("HYPERBOLA");
                var a = e.IsComplex ? e.PartArgs(hyperbola ? "HYPERBOLA" : "PARABOLA")! : e.Args;
                var f = Axis2(a.Length > 1 ? a[1] : StepValue.Missing);
                if (f == null) return null;
                if (!hyperbola) return a[2].AsDouble() > 0 ? new ParabolaCurve(f.Value, a[2].AsDouble()) : null;
                return a[2].AsDouble() > 0 && a[3].AsDouble() > 0 ? new HyperbolaCurve(f.Value, a[2].AsDouble(), a[3].AsDouble()) : null;
            }
            if (e.Is("POLYLINE"))
            {
                var pts = Points(e.Arg(1));
                return pts.Length >= 2 ? new PolylineCurve(pts) : null;
            }
            if (e.Is("TRIMMED_CURVE"))
            {
                var basis = BuildCurve(_f.Get(e.Arg(1)), depth + 1);
                if (basis == null) return null;
                // TRIMMED_CURVE(name, basis_curve, trim_1, trim_2,
                // sense_agreement, master_representation): only the sense is used.
                return e.Arg(4).AsBool(true) ? basis : new ReversedCurve(basis);
            }
            if (e.IsAny("SURFACE_CURVE", "SEAM_CURVE", "INTERSECTION_CURVE", "BOUNDED_SURFACE_CURVE"))
            {
                var a = e.IsComplex ? (e.PartArgs("SURFACE_CURVE") ?? e.PartArgs("SEAM_CURVE") ?? e.PartArgs("INTERSECTION_CURVE") ?? e.Args) : e.Args;
                // simple: name, curve_3d, associated_geometry, master ; complex part: curve_3d, assoc, master
                var cv = _f.Get(e.IsComplex ? a[0] : e.Arg(1));
                return BuildCurve(cv, depth + 1);
            }
            if (e.Is("COMPOSITE_CURVE"))
            {
                var segs = new List<(Curve3, bool)>();
                foreach (var sv in e.Arg(1).AsList())
                {
                    var se = _f.Get(sv);
                    if (se == null) continue;
                    var pc = BuildCurve(_f.Get(se.Arg(2)), depth + 1);
                    if (pc != null) segs.Add((pc, se.Arg(1).AsBool(true)));
                }
                return segs.Count > 0 ? CurveUtil.ToPolyline(segs, CompositeDeflection, 0.2) : null;
            }
        }
        catch { /* malformed entity: treated as unsupported */ }
        return null;
    }

    /// <summary>
    /// B_SPLINE_CURVE(name, degree, control_points, form, closed, self_intersect) with the subtype
    /// B_SPLINE_CURVE_WITH_KNOTS(multiplicities, knots, knot_spec), or a uniform / quasi-uniform / Bézier form (default
    /// knot vectors); in a complex instance RATIONAL_B_SPLINE_CURVE(weights) adds weights. A knot vector of the wrong
    /// length (it must have control points + degree + 1 entries once expanded) rejects the curve.
    /// </summary>
    private BSplineCurve? BuildBSplineCurve(StepEntity e)
    {
        int degree; StepValue cpsV; bool closed; StepValue[]? mults = null, knots = null; StepValue weightsV = StepValue.Missing;
        string kind = "WK";
        if (e.IsComplex)
        {
            var b = e.PartArgs("B_SPLINE_CURVE");
            if (b == null) return null;
            degree = b[0].AsInt(); cpsV = b[1]; closed = b.Length > 3 && b[3].AsBool(false);
            var wk = e.PartArgs("B_SPLINE_CURVE_WITH_KNOTS");
            if (wk != null) { mults = wk[0].AsList(); knots = wk[1].AsList(); }
            else kind = e.Is("UNIFORM_CURVE") ? "U" : "Q";
            var rat = e.PartArgs("RATIONAL_B_SPLINE_CURVE");
            if (rat != null) weightsV = rat[0];
        }
        else
        {
            degree = e.Arg(1).AsInt(); cpsV = e.Arg(2); closed = e.Arg(4).AsBool(false);
            if (e.Type == "B_SPLINE_CURVE_WITH_KNOTS") { mults = e.Arg(6).AsList(); knots = e.Arg(7).AsList(); }
            else kind = e.Type == "UNIFORM_CURVE" ? "U" : "Q";
        }
        var cps = Points(cpsV);
        if (cps.Length < 2 || degree < 1) return null;
        double[] kv;
        if (knots != null && mults != null)
            kv = SplineBasis.Expand(knots.Select(k => k.AsDouble()).ToArray(), mults.Select(m => m.AsInt(1)).ToArray());
        else kv = SplineBasis.Default(degree, cps.Length, kind == "U");
        if (kv.Length != cps.Length + degree + 1) return null;
        double[]? w = null;
        if (weightsV.IsList) { w = weightsV.AsList().Select(x => x.AsDouble(1)).ToArray(); if (w.Length != cps.Length) w = null; }
        return new BSplineCurve(new SplineBasis(degree, kv, cps.Length), cps, w, closed);
    }

    // ---- surfaces ----
    public Surface3? GetSurface(StepValue v) => v.IsRef ? GetSurface(v.RefId) : null;

    public Surface3? GetSurface(long id)
    {
        if (_surfaces.TryGetValue(id, out var s)) return s;
        s = BuildSurface(_f.Get(id));
        _surfaces[id] = s;
        return s;
    }

    /// <summary>
    /// Supported surfaces: PLANE, CYLINDRICAL_SURFACE, CONICAL_SURFACE(radius, semi_angle), SPHERICAL_SURFACE,
    /// (DEGENERATE_)TOROIDAL_SURFACE, SURFACE_OF_REVOLUTION(name, curve, axis), SURFACE_OF_LINEAR_EXTRUSION(name,
    /// curve, vector), OFFSET_SURFACE(name, basis, distance) and the B-spline family; elementary surfaces are placed by
    /// an AXIS2_PLACEMENT_3D. Other types (rectangular trimmed surfaces, ...) give null and their faces are
    /// approximated or skipped.
    /// </summary>
    private Surface3? BuildSurface(StepEntity? e)
    {
        if (e == null) return null;
        try
        {
            var a = e.IsComplex ? null : e.Args;
            if (e.Is("B_SPLINE_SURFACE") || e.IsAny("B_SPLINE_SURFACE_WITH_KNOTS", "BEZIER_SURFACE", "QUASI_UNIFORM_SURFACE", "UNIFORM_SURFACE")) return BuildBSplineSurface(e);
            if (a == null) return null;
            switch (e.Type)
            {
                case "PLANE": { var f = Axis2(e.Arg(1)); return f == null ? null : new PlaneSurface(f.Value); }
                case "CYLINDRICAL_SURFACE": { var f = Axis2(e.Arg(1)); return f == null ? null : new CylinderSurface(f.Value, e.Arg(2).AsDouble()); }
                case "CONICAL_SURFACE":
                {
                    var f = Axis2(e.Arg(1)); if (f == null) return null;
                    return new ConeSurface(f.Value, e.Arg(2).AsDouble(), e.Arg(3).AsDouble() * AngleFactor);
                }
                case "SPHERICAL_SURFACE": { var f = Axis2(e.Arg(1)); return f == null ? null : new SphereSurface(f.Value, e.Arg(2).AsDouble()); }
                case "TOROIDAL_SURFACE":
                case "DEGENERATE_TOROIDAL_SURFACE":
                {
                    var f = Axis2(e.Arg(1)); if (f == null) return null;
                    // DEGENERATE_TOROIDAL_SURFACE(…, select_outer): .F. picks the inner part of a self-crossing torus.
                    bool inner = e.Type == "DEGENERATE_TOROIDAL_SURFACE" && !e.Arg(4).AsBool(true);
                    return new TorusSurface(f.Value, e.Arg(2).AsDouble(), e.Arg(3).AsDouble(), inner);
                }
                case "SURFACE_OF_REVOLUTION":
                {
                    var c = GetCurve(e.Arg(1)); var ax = Axis2(e.Arg(2));
                    if (c == null || ax == null) return null;
                    return new RevolutionSurface(c, ax.Value.O, ax.Value.Z);
                }
                case "OFFSET_SURFACE":
                {
                    // OFFSET_SURFACE(name, basis_surface, distance, self_intersect). The distance is a length of the file.
                    var basis = GetSurface(e.Arg(1));
                    double d = e.Arg(2).AsDouble();
                    if (basis == null || double.IsNaN(d)) return null;
                    // (The offset of an offset is one offset of the first basis: both move along the same normals.)
                    if (basis is OffsetSurface inner) return new OffsetSurface(inner.Basis, inner.D + d);
                    return d == 0 ? basis : new OffsetSurface(basis, d);
                }
                case "SURFACE_OF_LINEAR_EXTRUSION":
                {
                    var c = GetCurve(e.Arg(1));
                    var ve = _f.Get(e.Arg(2));
                    if (c == null || ve == null) return null;
                    Vec3d d;
                    if (ve.Is("VECTOR") && TryDirection(ve.Arg(1), out var dd)) d = dd;
                    else if (TryDirection(e.Arg(2), out var d2)) d = d2;
                    else return null;
                    return new ExtrusionSurface(c, d);
                }
            }
        }
        catch { }
        return null;
    }

    /// <summary>
    /// B_SPLINE_SURFACE(name, u_degree, v_degree, control_points, form, u_closed, v_closed, self_intersect) with
    /// B_SPLINE_SURFACE_WITH_KNOTS(u_multiplicities, v_multiplicities, u_knots, v_knots, knot_spec), or a uniform form;
    /// RATIONAL_B_SPLINE_SURFACE(weights) in a complex instance. control_points is a list over u of lists over v.
    /// </summary>
    private BSplineSurface? BuildBSplineSurface(StepEntity e)
    {
        int du, dv; StepValue cpsV; bool uc, vc; StepValue[]? um = null, vm = null, uk = null, vk = null; StepValue wV = StepValue.Missing;
        bool uniform = false;
        if (e.IsComplex)
        {
            var b = e.PartArgs("B_SPLINE_SURFACE");
            if (b == null) return null;
            du = b[0].AsInt(); dv = b[1].AsInt(); cpsV = b[2]; uc = b.Length > 4 && b[4].AsBool(false); vc = b.Length > 5 && b[5].AsBool(false);
            var wk = e.PartArgs("B_SPLINE_SURFACE_WITH_KNOTS");
            if (wk != null) { um = wk[0].AsList(); vm = wk[1].AsList(); uk = wk[2].AsList(); vk = wk[3].AsList(); }
            else uniform = e.Is("UNIFORM_SURFACE");
            var rat = e.PartArgs("RATIONAL_B_SPLINE_SURFACE");
            if (rat != null) wV = rat[0];
        }
        else
        {
            du = e.Arg(1).AsInt(); dv = e.Arg(2).AsInt(); cpsV = e.Arg(3); uc = e.Arg(5).AsBool(false); vc = e.Arg(6).AsBool(false);
            if (e.Type == "B_SPLINE_SURFACE_WITH_KNOTS") { um = e.Arg(8).AsList(); vm = e.Arg(9).AsList(); uk = e.Arg(10).AsList(); vk = e.Arg(11).AsList(); }
            else uniform = e.Type == "UNIFORM_SURFACE";
        }
        var rows = cpsV.AsList();
        int nu = rows.Length;
        if (nu < 2 || du < 1 || dv < 1) return null;
        int nv = rows[0].AsList().Length;
        if (nv < 2) return null;
        var P = new Vec3d[nu, nv];
        for (int i = 0; i < nu; i++)
        {
            var r = rows[i].AsList();
            if (r.Length != nv) return null;
            for (int j = 0; j < nv; j++) if (!TryPoint(r[j], out P[i, j])) return null;
        }
        double[] ku = uk != null && um != null ? SplineBasis.Expand(uk.Select(k => k.AsDouble()).ToArray(), um.Select(m => m.AsInt(1)).ToArray()) : SplineBasis.Default(du, nu, uniform);
        double[] kvv = vk != null && vm != null ? SplineBasis.Expand(vk.Select(k => k.AsDouble()).ToArray(), vm.Select(m => m.AsInt(1)).ToArray()) : SplineBasis.Default(dv, nv, uniform);
        if (ku.Length != nu + du + 1 || kvv.Length != nv + dv + 1) return null;
        double[,]? W = null;
        if (wV.IsList)
        {
            var wr = wV.AsList();
            if (wr.Length == nu)
            {
                W = new double[nu, nv];
                for (int i = 0; i < nu; i++) { var r = wr[i].AsList(); if (r.Length != nv) { W = null; break; } for (int j = 0; j < nv; j++) W[i, j] = r[j].AsDouble(1); }
            }
        }
        return new BSplineSurface(new SplineBasis(du, ku, nu), new SplineBasis(dv, kvv, nv), P, W, uc, vc);
    }
}
