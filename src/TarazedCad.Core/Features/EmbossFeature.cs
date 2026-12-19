using TarazedCad.Core.Data;
using TarazedCad.Core.Eval;
using TarazedCad.Core.Expressions;
using TarazedCad.Core.Rna;
using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Mathematics;
using TarazedCad.Sketching;

namespace TarazedCad.Core.Features;

public enum EmbossMode
{
    /// <summary>Raised: the profiles are added on top of the face.</summary>
    Emboss,
    /// <summary>Engraved: the profiles are cut into the face.</summary>
    Deboss,
    /// <summary>Grooves along the strokes (single-line text) or outlines, cut by a round tool of the given width.</summary>
    EngraveStrokes,
}

/// <summary>
/// Fusion's Emboss: raises or engraves sketch text (or any closed profiles) on a planar or cylindrical face as real
/// geometry a shop can machine or a printer can print — unlike a decal, which is only a printed image for renders.
/// Planar faces: the profiles are projected onto the face along its normal and extruded (join or cut). Cylindrical
/// faces: the profiles are wrapped around the cylinder by arc length (they keep their size on the surface), with
/// radial walls. Engrave Strokes cuts a groove of the tool width along every stroke of single-line (Hershey) text, or
/// along the outlines of outline text and profiles (flat-bottomed, round ends and corners, like the cutter's path).
/// </summary>
[Feature("emboss", "Emboss", Category = "Create", Icon = "emboss", Order = 45,
    Description = "Raise or engrave sketch text or profiles on a planar or cylindrical face (real geometry, unlike a decal).")]
public sealed class EmbossFeature : Feature
{
    [Prop("Profiles", Subtype = PropSubtype.ProfileSelection, Order = -50, Description = "Sketch text (click a letter to take the whole text) or closed profiles.")]
    public List<ProfileRef> Profiles { get; set; } = new();

    [Prop("Face", Subtype = PropSubtype.TopoSelection, Order = -40, Description = "Planar or cylindrical face to emboss on. Empty = the face the profiles look at: a planar face facing the sketch's front, or a cylinder beside the sketch.")]
    public List<BodyTopoRef> Faces { get; set; } = new();

    [Prop("Type")] public EmbossMode Mode { get; set; } = EmbossMode.Deboss;

    [Prop("Depth", Subtype = PropSubtype.Distance, Description = "Height of raised text or depth of the engraving.")]
    public Expr Depth { get; set; } = "0.5 mm";

    [Prop("Tool Width", Subtype = PropSubtype.Distance, Description = "Cutter diameter for Engrave Strokes; also the stroke width of single-line text.")]
    public Expr ToolWidth { get; set; } = "0.4 mm";

    public override string? MissingInput() => Profiles.Count == 0 ? "Select sketch text or profiles." : null;

    public override void OnCreated(Document doc)
    {
        base.OnCreated(doc);
        foreach (var p in Profiles) doc.HiddenItems.Add(p.SketchId);
    }

    public override bool InitFromSelection(Selection selection, EvalState state, Document doc)
    {
        Profiles = selection.OfKind(SelKind.Profile).Where(s => s.Profile != null).Select(s => s.Profile!).ToList();
        Faces = selection.OfKind(SelKind.Face).Where(s => s.Topo != null).Select(s => new BodyTopoRef(s.Key, s.Topo!.Value)).Take(1).ToList();
        return Profiles.Count > 0;
    }

    public override string Summary() => $"{Mode} {Depth.Text}";

    public override void Evaluate(EvalContext ctx)
    {
        if (Profiles.Count == 0) throw new FeatureException("Select sketch text or profiles.");
        double depth = ctx.Length(Depth, "Depth");
        if (!(depth > 0)) throw new FeatureException("Depth must be positive.");
        double overlap = Math.Max(0.05, 0.1 * depth); // tools start inside/above the face: no coincident faces in the booleans
        var op = Mode == EmbossMode.Emboss ? FeatureOperation.Join : FeatureOperation.Cut;
        foreach (var group in Profiles.GroupBy(p => p.SketchId))
        {
            var sk = ctx.Sketch(group.Key);
            var regions = Regions(ctx, sk, group.ToList());
            if (regions.Count == 0) throw new FeatureException("The selection has no closed profile.");
            var faceRef = Faces.Count > 0 ? Faces[0] : AutoFace(ctx, sk.Frame, regions)
                ?? throw new FeatureException("No planar or cylindrical face faces the profiles: select the face to emboss on.");
            var (body, mesh, faceIdx) = ctx.ResolveTopo(faceRef.BodyKey, faceRef.Topo);
            if (body.Shape == null) throw new FeatureException("Reference (mesh) bodies cannot be embossed.");
            var mf = mesh.Faces[faceIdx];
            Shape tool = mf.Kind switch
            {
                SurfaceKind.Plane => PlanarTool(ctx, sk.Frame, regions, faceRef, depth, overlap),
                SurfaceKind.Cylinder => CylinderTool(ctx, sk.Frame, regions, body, mesh, faceIdx, depth, overlap),
                _ => throw new FeatureException($"Emboss works on planar and cylindrical faces; the selected face is {Rna.RnaProperty.Humanize(mf.Kind.ToString()).ToLowerInvariant()}."),
            };
            var affected = ctx.ApplyOperation(tool, op, new[] { body.Key });
            if (affected.Count == 0 && op == FeatureOperation.Cut) ctx.Warning("The engraving does not touch the body.");
        }
    }

    /// <summary>
    /// The face the profiles look at: along the line through the profiles' centre normal to the sketch, the nearest
    /// planar face whose outward normal points to the sketch's front (+Z), or the nearest cylindrical face whose axis
    /// lies parallel to the sketch plane. Null when nothing qualifies.
    /// </summary>
    private static BodyTopoRef? AutoFace(EvalContext ctx, Frame3d sketch, List<Region2d> regions)
    {
        // Brute force over every triangle of every solid (world space): each face keeps its hit nearest the sketch, in
        // front of or behind it. Planar faces must face the same way as the sketch to within 0.5°; cylinders need their
        // axis within about 6° of the sketch plane (|cos| ≤ 0.1 against the sketch normal).
        var box = Box2d.Empty;
        foreach (var r in regions) box.Add(r.Bounds());
        var c = sketch.PointAt(box.Center);
        var n = sketch.ZDir;
        BodyTopoRef? best = null;
        double bestD = double.MaxValue;
        foreach (var body in ctx.SolidBodies)
        {
            var mesh = ctx.MeshOf(body);
            var world = ctx.ComponentToWorld(body.ComponentId);
            var hits = new Dictionary<int, double>();
            for (int t = 0; t < mesh.TriangleCount; t++)
            {
                int f = t < mesh.TriangleFace.Count ? mesh.TriangleFace[t] : -1;
                if (f < 0 || f >= mesh.Faces.Count) continue;
                var (a, b, d) = mesh.Triangle(t);
                a = world.TransformPoint(a); b = world.TransformPoint(b); d = world.TransformPoint(d);
                if (!RayTriangle(c, n, a, b, d, out var tt)) continue;
                if (!hits.TryGetValue(f, out var old) || Math.Abs(tt) < Math.Abs(old)) hits[f] = tt;
            }
            foreach (var (f, tt) in hits)
            {
                var mf = mesh.Faces[f];
                if (mf.Kind == SurfaceKind.Plane)
                {
                    var fn = world.TransformVector(mf.Direction.IsZero() ? mesh.FaceNormal(f) : mf.Direction).Normalized();
                    if (Vec3d.Dot(fn, n) < Math.Cos(MathX.Rad(0.5))) continue;
                }
                else if (mf.Kind == SurfaceKind.Cylinder)
                {
                    var ax = world.TransformVector(mf.Direction).Normalized();
                    if (Math.Abs(Vec3d.Dot(ax, n)) > 0.1) continue;
                }
                else continue;
                if (Math.Abs(tt) < bestD) { bestD = Math.Abs(tt); best = new BodyTopoRef(body.Key, TopoRef.Face(mesh, f)); }
            }
        }
        return best;
    }

    /// <summary>Line (both directions) through <paramref name="o"/> along <paramref name="dir"/> against a triangle.</summary>
    private static bool RayTriangle(Vec3d o, Vec3d dir, Vec3d a, Vec3d b, Vec3d c, out double t)
    {
        // Möller–Trumbore: solve o + t·dir = a + u·e1 + v·e2 by Cramer's rule. (u, v) are barycentric coordinates
        // (inside when u, v ≥ 0 and u + v ≤ 1, with a 1e-9 slack so edges between triangles are not missed); t is
        // signed, so hits behind the origin count too. A near-zero determinant means the line is parallel to the
        // triangle.
        t = 0;
        var e1 = b - a; var e2 = c - a;
        var pv = Vec3d.Cross(dir, e2);
        var det = Vec3d.Dot(e1, pv);
        if (Math.Abs(det) < 1e-14) return false;
        var inv = 1 / det;
        var tv = o - a;
        var u = Vec3d.Dot(tv, pv) * inv;
        if (u < -1e-9 || u > 1 + 1e-9) return false;
        var qv = Vec3d.Cross(tv, e1);
        var v = Vec3d.Dot(dir, qv) * inv;
        if (v < -1e-9 || u + v > 1 + 1e-9) return false;
        t = Vec3d.Dot(e2, qv) * inv;
        return true;
    }

    /// <summary>Sketch-plane regions of the selection for the current mode (stroke grooves widened by the tool radius).</summary>
    private List<Region2d> Regions(EvalContext ctx, SketchEval sk, List<ProfileRef> refs)
    {
        var regions = new List<Region2d>();
        var strokes = new List<IReadOnlyList<Vec2d>>();
        foreach (var r in refs)
        {
            if (r.TextId != 0)
            {
                var t = sk.Model.TryText(r.TextId) ?? throw new FeatureException("A text used by Emboss was deleted. Re-select it.");
                if (Mode == EmbossMode.EngraveStrokes || t.IsStrokeFont) strokes.AddRange(sk.Model.TextStrokes(t.Id));
                else
                {
                    var tr = sk.Model.TextRegions(t.Id);
                    if (tr.Count == 0) throw new FeatureException($"The text \"{t.Text}\" has no glyphs{(sk.Model.TextGeometryOf(t).Note is { } n ? ": " + n : ".")}");
                    regions.AddRange(tr);
                }
                continue;
            }
            var idx = EvalContext.MatchRegion(sk.Regions, r);
            if (idx < 0) throw new FeatureException("A profile used by Emboss no longer exists. Re-select the profile.");
            var reg = sk.Regions[idx];
            // Engrave Strokes on a profile follows its outer loop and holes as closed polylines (5 µm chord tolerance).
            if (Mode == EmbossMode.EngraveStrokes)
                foreach (var loop in new[] { reg.Outer }.Concat(reg.Holes))
                {
                    var poly = loop.ToPolygon(0.005);
                    if (poly.Count >= 2) { poly.Add(poly[0]); strokes.Add(poly); }
                }
            else regions.Add(reg);
        }
        if (strokes.Count > 0)
        {
            double w = ctx.Length(ToolWidth, "Tool width");
            if (!(w > 0)) throw new FeatureException("Tool width must be positive.");
            // The area a round cutter of that diameter sweeps along the polylines: the union of one capsule per
            // segment, i.e. the strokes grown by the tool radius with round caps and joins.
            regions.AddRange(RegionBoolean.StrokeOutline(strokes, w / 2));
        }
        return regions;
    }

    private Shape PlanarTool(EvalContext ctx, Frame3d sketch, List<Region2d> regions, BodyTopoRef faceRef, double depth, double overlap)
    {
        var face = ctx.FacePlane(faceRef.BodyKey, faceRef.Topo);
        var n = face.ZDir;
        double cos = Vec3d.Dot(sketch.ZDir, n);
        // Offsets along the outward normal: raised from just inside the face, engraved up to just above it.
        var (lo, hi) = Mode == EmbossMode.Emboss ? (-overlap, depth) : (-depth, overlap);
        if (Math.Abs(cos) >= Math.Cos(MathX.Rad(0.5)))
        {
            // Parallel sketch: extrude in the sketch frame moved onto the face (curves unchanged, arcs stay arcs).
            // shift = distance from the sketch plane to the face plane along the sketch normal. The extrude runs along
            // the sketch normal, so when that points into the face (cos < 0) the offsets are mirrored.
            double shift = Vec3d.Dot(face.Origin - sketch.Origin, n) / cos;
            var f = new Frame3d(sketch.Origin + sketch.ZDir * shift, sketch.XDir, sketch.YDir);
            var range = cos > 0 ? (lo, hi) : (-hi, -lo);
            return ctx.Kernel.Extrude(new PlanarProfile(f, regions), range.Item1, range.Item2);
        }
        if (Math.Abs(cos) < 1e-3) throw new FeatureException("The sketch plane is perpendicular to the face: the profiles cannot be projected onto it.");
        // Tilted sketch: project the profiles onto the face along its normal (exact affine map of the curves).
        var map = CurveMap.Affine2.Projection(sketch, face, n);
        var mapped = regions.Select(r => CurveMap.Map(r, map).Normalized()).ToList();
        return ctx.Kernel.Extrude(new PlanarProfile(face, mapped), lo, hi);
    }

    private Shape CylinderTool(EvalContext ctx, Frame3d sketch, List<Region2d> regions, EvalBody body, ShapeMesh mesh, int faceIdx, double depth, double overlap)
    {
        if (ctx.Kernel is not ICylinderWrapKernel wrap) throw new FeatureException($"The {ctx.Kernel.Name} cannot emboss on cylinders.");
        var mf = mesh.Faces[faceIdx];
        var world = ctx.ComponentToWorld(body.ComponentId);
        var a = world.TransformVector(mf.Direction).Normalized();
        var o = world.TransformPoint(mf.Origin);
        double radius = mf.Radius;
        if (!(radius > 0) || a.IsZero()) throw new FeatureException("The cylindrical face has no usable axis.");
        if (!IsConvex(mesh, faceIdx, mf))
            throw new FeatureException("Emboss inside a bore is not supported: select an outer cylindrical face (a boss, lid or housing).");
        // The side of the cylinder facing the sketch normal receives the profiles (what you see looking at the sketch).
        var nz = sketch.ZDir;
        var xr = nz - a * Vec3d.Dot(nz, a);
        if (xr.Length < 0.1) throw new FeatureException("The sketch plane is (nearly) perpendicular to the cylinder axis: sketch on a plane parallel to the axis, e.g. tangent to the face.");
        xr = xr.Normalized();
        // xr = radial direction toward the sketch (its normal with the axial part removed); c = a × xr is the
        // circumferential direction at that line, so (c, a) span the tangent plane there.
        var c = Vec3d.Cross(a, xr);
        // Sketch (x, y) → (u, v): projection onto the plane tangent along the xr line (u along the circumference).
        // u is later wrapped round the cylinder as arc length; v runs along the axis from the face's axis origin.
        var map = new CurveMap.Affine2(
            Vec3d.Dot(sketch.XDir, c), Vec3d.Dot(sketch.YDir, c),
            Vec3d.Dot(sketch.XDir, a), Vec3d.Dot(sketch.YDir, a),
            Vec3d.Dot(sketch.Origin - o, c), Vec3d.Dot(sketch.Origin - o, a));
        var uv = regions.Select(r => CurveMap.Map(r, map).Normalized()).ToList();
        // Radial extent of the tool: from just inside the surface out to radius + depth (emboss), or from radius -
        // depth out to just outside (deboss).
        double r0, r1;
        if (Mode == EmbossMode.Emboss) { r0 = radius - overlap; r1 = radius + depth; }
        else { r0 = radius - depth; r1 = radius + overlap; }
        if (r0 <= radius * 1e-3) throw new FeatureException($"The engraving depth {depth:G4} mm is too deep for a cylinder of radius {radius:G4} mm.");
        return wrap.WrapOnCylinder(uv, new Axis3d(o, a), xr, radius, r0, r1);
    }

    /// <summary>True when the face's triangles face away from its axis (an outer cylinder, not a bore).</summary>
    private static bool IsConvex(ShapeMesh mesh, int faceIdx, MeshFace mf)
    {
        // Sums (unnormalised triangle normal) · (radial vector from the axis to the triangle centre) over the face: an
        // area-weighted vote, positive when the triangles face outwards. Component coordinates throughout.
        double s = 0;
        var a = mf.Direction.Normalized();
        for (int t = 0; t < mesh.TriangleCount; t++)
        {
            if (mesh.TriangleFace.Count <= t || mesh.TriangleFace[t] != faceIdx) continue;
            var (p, q, r) = mesh.Triangle(t);
            var nrm = Vec3d.Cross(q - p, r - p);
            var cen = (p + q + r) / 3;
            var d = cen - mf.Origin; var radial = d - a * Vec3d.Dot(d, a);
            s += Vec3d.Dot(nrm, radial);
        }
        return s >= 0;
    }
}

/// <summary>Exact affine images of sketch curves (conics become rational B-splines when the map is not a similarity).</summary>
public static class CurveMap
{
    /// <summary>x' = A x + B y + Tx, y' = C x + D y + Ty.</summary>
    public readonly record struct Affine2(double A, double B, double C, double D, double Tx, double Ty)
    {
        public Vec2d Apply(Vec2d p) => new(A * p.X + B * p.Y + Tx, C * p.X + D * p.Y + Ty);

        /// <summary>Rotation/reflection with uniform scale (conics keep their type).</summary>
        public bool IsSimilarity
        {
            get
            {
                // The images of the unit x and y vectors, (A, C) and (B, D), are equally long and square to each other.
                double c1 = A * A + C * C, c2 = B * B + D * D, dot = A * B + C * D;
                return Math.Abs(c1 - c2) <= 1e-12 * Math.Max(c1, c2) && Math.Abs(dot) <= 1e-12 * Math.Max(c1, c2);
            }
        }

        /// <summary>Maps sketch coordinates onto <paramref name="target"/> by projection along <paramref name="dir"/>.</summary>
        public static Affine2 Projection(Frame3d sketch, Frame3d target, Vec3d dir)
        {
            // Parallel projection onto a plane is an affine map, so it is fixed by the images of three points: the
            // sketch origin and the tips of its X and Y unit vectors. P(q) slides q along dir until it meets the target
            // plane (line-plane intersection) and returns target-local (u, v).
            var n = target.ZDir;
            double dn = Vec3d.Dot(dir, n);
            Vec2d P(Vec3d q)
            {
                var t = Vec3d.Dot(target.Origin - q, n) / dn;
                return target.ToLocal(q + dir * t);
            }
            var o = P(sketch.Origin); var x = P(sketch.Origin + sketch.XDir) - o; var y = P(sketch.Origin + sketch.YDir) - o;
            return new Affine2(x.X, y.X, x.Y, y.Y, o.X, o.Y);
        }
    }

    public static Region2d Map(Region2d r, Affine2 m) => new(Map(r.Outer, m), r.Holes.Select(h => Map(h, m)).ToList());

    public static Loop2d Map(Loop2d l, Affine2 m) => new(l.Segments.Select(s => Map(s, m)).ToList());

    public static Curve2d Map(Curve2d c, Affine2 m)
    {
        // Lines and B-splines are affine-invariant: mapping their points / control points (weights and knots unchanged)
        // gives the exact image. A circle or arc stays one under a similarity; otherwise it becomes an ellipse, which
        // is represented exactly by mapping its rational B-spline form.
        switch (c)
        {
            case LineSeg2d l: return new LineSeg2d(m.Apply(l.A), m.Apply(l.B));
            case SplineSeg2d s: return new SplineSeg2d(s.ControlPoints.Select(m.Apply).ToList(), s.Degree, new List<double>(s.Knots), s.Weights.Count > 0 ? new List<double>(s.Weights) : null);
        }
        if (m.IsSimilarity) return c.Transformed(m.Apply);
        var bs = ToRational(c);
        return new SplineSeg2d(bs.ControlPoints.Select(m.Apply).ToList(), bs.Degree, new List<double>(bs.Knots), new List<double>(bs.Weights));
    }

    /// <summary>Exact rational quadratic B-spline of an arc, circle or elliptical arc (at most 90° per span).</summary>
    public static SplineSeg2d ToRational(Curve2d c)
    {
        Vec2d center; double rx, ry, rot, start, sweep;
        switch (c)
        {
            case ArcSeg2d a: center = a.Center; rx = ry = a.Radius; rot = 0; start = a.StartAngle; sweep = a.Sweep; break;
            case CircleSeg2d ci: center = ci.Center; rx = ry = ci.Radius; rot = 0; start = ci.StartAngle; sweep = ci.Clockwise ? -MathX.TwoPi : MathX.TwoPi; break;
            case EllipseSeg2d e: center = e.Center; rx = e.MajorRadius; ry = e.MinorRadius; rot = e.Rotation; start = e.StartParam; sweep = e.Sweep; break;
            default: throw new ArgumentException($"Cannot convert {c.GetType().Name} to a rational B-spline.");
        }
        // Standard NURBS conic construction (Piegl &amp; Tiller, The NURBS Book, ch. 7): n equal spans of at most 90°.
        // Each span is a quadratic with end points on the curve and a middle control point where the end tangents meet:
        // the mid-angle point pushed out by 1/cos(step/2), weighted cos(step/2). Spans join at double knots. Built on
        // the unit circle, then scaled by (rx, ry), rotated and moved, which is exact for ellipses too.
        int n = Math.Max(1, (int)Math.Ceiling(Math.Abs(sweep) / (Math.PI / 2) - 1e-9));
        double step = sweep / n, w = Math.Cos(step / 2);
        Vec2d E(double t, double scale) => center + new Vec2d(rx * Math.Cos(t) * scale, ry * Math.Sin(t) * scale).Rotate(rot);
        var cps = new List<Vec2d>(); var ws = new List<double>(); var knots = new List<double> { 0, 0, 0 };
        for (int i = 0; i < n; i++)
        {
            double t0 = start + step * i;
            if (i == 0) { cps.Add(E(t0, 1)); ws.Add(1); }
            cps.Add(E(t0 + step / 2, 1 / w)); ws.Add(w);
            cps.Add(E(t0 + step, 1)); ws.Add(1);
            if (i + 1 < n) { knots.Add((i + 1.0) / n); knots.Add((i + 1.0) / n); }
        }
        knots.Add(1); knots.Add(1); knots.Add(1);
        return new SplineSeg2d(cps, 2, knots, ws);
    }
}
