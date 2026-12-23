using System.Runtime.CompilerServices;
using TarazedCad.Core.Data;
using TarazedCad.Core.Eval;
using TarazedCad.Core.Session;
using TarazedCad.Geometry;
using TarazedCad.Mathematics;
using TarazedCad.Sketching;

namespace TarazedCad.Core.Inspect;

/// <summary>
/// The shortest distance between two things. <see cref="A"/> and <see cref="B"/> are the nearest point of each, in
/// world coordinates. <see cref="Angle"/> (radians, 0 to a right angle) is given where both have a direction: two
/// straight lines, two flat faces, or a line and a flat face. <see cref="Exact"/> is false where one of the two
/// nearest points lies on a surface or curve the display mesh gives no formula for (a spline face, a cone, a torus),
/// so that the distance is only as good as the mesh the body is drawn with.
/// </summary>
public sealed record Measurement(double Distance, Vec3d A, Vec3d B, double? Angle, bool Exact);

/// <summary>
/// Measures between any two selected things: bodies, faces, edges, sketch points and curves, construction and
/// origin planes and axes. For an edge and a face it is the nearest point of the edge to the nearest point of the
/// face, wherever on each that is.
/// </summary>
/// <remarks>
/// In two steps. First the nearest two points of the two things as they are drawn (triangles and line segments,
/// see <see cref="ProximitySet"/>), which finds the right place on each among all the places there are. Then that
/// pair is put right on the true shapes: the nearest point of the one thing to the other's point, the nearest point
/// of the other to that, and so on until neither moves (each step can only bring the two nearer). The nearest point
/// of a true shape to a point is by formula for a flat face, a cylinder, a ball, a straight edge and a circle,
/// which is what the display mesh records of a body; within a face's outline that is the foot on its surface, and
/// outside it the nearest point of the edges round the face. The measuring uses nothing of the geometry kernel, so
/// it is the same on any of them.
/// </remarks>
public static class Measuring
{
    public static bool CanMeasure(SelItem item) => item.Kind is SelKind.Body or SelKind.Face or SelKind.Edge or SelKind.SketchPoint or SelKind.SketchCurve
        or SelKind.ConstructionPlane or SelKind.ConstructionAxis or SelKind.OriginPlane or SelKind.OriginAxis;

    /// <summary>The distance between two selected things, or null where one of them is not something to measure to (or is gone).</summary>
    public static Measurement? Between(CadSession session, SelItem first, SelItem second)
    {
        var a = ThingOf(session, first); var b = ThingOf(session, second);
        if (a == null || b == null) return null;
        // Two endless things (planes, axes) by formula; an endless thing against a bounded one is laid out as far as the other reaches.
        if (a.Endless && b.Endless) return Endless(a, b);
        if (a.Endless) a.LayOut(b.Set.Bounds);
        if (b.Endless) b.LayOut(a.Set.Bounds);
        if (ProximitySet.Closest(a.Set, b.Set) is not { } pair) return null;

        Vec3d p = pair.OnA, q = pair.OnB;
        double size = 1 + a.Set.Bounds.Diagonal + b.Set.Bounds.Diagonal;
        bool exactA = false, exactB = false;
        for (int i = 0; i < 200; i++)
        {
            var (p2, e1) = a.Nearest(q);
            var (q2, e2) = b.Nearest(p2);
            double moved = Vec3d.Distance(p, p2) + Vec3d.Distance(q, q2);
            p = p2; q = q2; exactA = e1; exactB = e2;
            if (moved < 1e-13 * size) break;
        }
        double distance = Vec3d.Distance(p, q);
        // (Two things that cross or touch: the steps close in on the place for ever. Nothing, then.)
        if (distance < 1e-9 * size) { distance = 0; q = p; }
        return new Measurement(distance, p, q, AngleOf(a, b), exactA && exactB);
    }

    /// <summary>
    /// A measurement in words: "Distance 12.345 mm", with "≈" where it is only as good as the display mesh, the
    /// angle where there is one, and on request how far apart the two points are along each axis.
    /// </summary>
    public static string Describe(Measurement m, string lengthUnit, bool deltas = false)
    {
        // One decimal more than lengths are otherwise shown with: this is for reading off, not for typing in.
        string Length(double mm) => TarazedCad.Util.Units.Format(mm, lengthUnit, Expressions.UnitText.Decimals(lengthUnit) + 1);
        string text = $"Distance {(m.Exact ? "" : "≈ ")}{Length(m.Distance)}";
        if (deltas) text += $"  (Δx {Length(Math.Abs(m.B.X - m.A.X))}, Δy {Length(Math.Abs(m.B.Y - m.A.Y))}, Δz {Length(Math.Abs(m.B.Z - m.A.Z))})";
        if (m.Angle is { } angle) text += $"{(deltas ? "," : "  ")} angle {MathX.Deg(angle).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)}°";
        return text;
    }

    /// <summary>
    /// One selected edge or sketch curve in words, for the view's corner: "Length 34.380 mm", and for a circle or an arc
    /// its diameter as well ("Length 31.416 mm  diameter 20.000 mm"), with "≈" where the length is only as good as the
    /// drawn line (a spline, an ellipse). Null for anything else, or for something that is gone.
    /// </summary>
    /// <remarks>A body's straight and round edges are measured exactly whatever the display mesh's fineness (<see cref="LengthOf"/>).</remarks>
    public static string? DescribeOne(CadSession s, SelItem item, string lengthUnit)
    {
        string Length(double mm) => TarazedCad.Util.Units.Format(mm, lengthUnit, Expressions.UnitText.Decimals(lengthUnit) + 1);
        string Say(double length, bool exact, double? diameter) =>
            $"Length {(exact ? "" : "≈ ")}{Length(length)}" + (diameter is { } d ? $"  diameter {Length(d)}" : "");
        switch (item.Kind)
        {
            case SelKind.Edge:
            {
                var body = s.State.Body(item.Key);
                if (body == null) return null;
                var mesh = body.Mesh(s.Kernel, s.Evaluator.Tessellation);
                if (item.Index < 0 || item.Index >= mesh.Edges.Count) return null;
                var e = mesh.Edges[item.Index];
                if (e.Points.Count < 2) return null;
                var (length, exact) = LengthOf(e);
                return Say(length, exact, e.Kind == CurveKind.Circle && e.Radius > 0 ? 2 * e.Radius : null);
            }
            case SelKind.SketchCurve:
            {
                if (!s.State.Sketches.TryGetValue(item.Key, out var sketch)) return null;
                var model = s.ActiveSketchId == item.Key && s.ActiveSketch is { } active ? active.Model : sketch.Model;
                if (model.Curves.FirstOrDefault(x => x.Id == item.Index) is not { } curve) return null;
                var c = model.ToCurve2d(curve);
                return c switch
                {
                    LineSeg2d line => Say(line.Length, true, null),
                    ArcSeg2d arc => Say(arc.Length, true, 2 * arc.Radius),
                    CircleSeg2d circle => Say(circle.Length, true, 2 * circle.Radius),
                    _ => Say(c.Length, false, null),
                };
            }
            default: return null;
        }
    }

    /// <summary>
    /// A body's edge's length: a straight one end to end, a round one by its radius and the angle it turns through (the
    /// angles its drawn points, which lie on the true circle, step through about the centre), both exact (true); any
    /// other by its drawn line (false).
    /// </summary>
    public static (double Length, bool Exact) LengthOf(MeshEdge e)
    {
        if (e.Points.Count < 2) return (0, true);
        if (e.Kind == CurveKind.Line) return (Vec3d.Distance(e.Points[0], e.Points[^1]), true);
        if (e.Kind == CurveKind.Circle && e.Radius > 0)
        {
            double turned = 0;
            for (int i = 1; i < e.Points.Count; i++)
            {
                Vec3d a = e.Points[i - 1] - e.Origin, b = e.Points[i] - e.Origin;
                turned += Math.Atan2(Vec3d.Cross(a, b).Length, Vec3d.Dot(a, b));
            }
            return (turned * e.Radius, true);
        }
        return (e.Length(), false);
    }

    // ---- what is measured to ----

    private sealed class Thing
    {
        /// <summary>The thing as it is drawn, in world coordinates.</summary>
        public ProximitySet Set = new();
        /// <summary>The nearest point of the true thing to a point (both in world coordinates), and whether that is by formula.</summary>
        public Func<Vec3d, (Vec3d P, bool Exact)> Nearest = null!;
        /// <summary>A straight thing's direction, or a flat thing's normal.</summary>
        public Vec3d? Direction;
        public bool Flat;
        /// <summary>A plane or an axis without ends: where it is, and (for <see cref="LayOut"/>) how to draw it over a given reach.</summary>
        public bool Endless;
        public Vec3d Origin;

        /// <summary>An endless thing drawn as far as the other thing reaches and a little more, so that the nearest place on it is on what is drawn.</summary>
        public void LayOut(Box3d other)
        {
            Set = new ProximitySet();
            var d = Direction!.Value;
            var middle = other.IsEmpty ? Origin : other.Center;
            double reach = (other.IsEmpty ? 0 : other.Diagonal) + 1;
            if (Flat)
            {
                var c = middle - d * Vec3d.Dot(middle - Origin, d);
                var x = d.AnyPerpendicular().Normalized(); var y = Vec3d.Cross(d, x);
                Vec3d p0 = c - x * reach - y * reach, p1 = c + x * reach - y * reach, p2 = c + x * reach + y * reach, p3 = c - x * reach + y * reach;
                Set.AddTriangle(p0, p1, p2); Set.AddTriangle(p0, p2, p3);
            }
            else
            {
                var c = Origin + d * Vec3d.Dot(middle - Origin, d);
                Set.AddSegment(c - d * reach, c + d * reach);
            }
        }
    }

    private static Thing Plane(Vec3d origin, Vec3d normal)
    {
        var n = normal.Normalized();
        return new Thing { Endless = true, Flat = true, Origin = origin, Direction = n, Nearest = q => (q - n * Vec3d.Dot(q - origin, n), true) };
    }

    private static Thing Axis(Vec3d origin, Vec3d direction)
    {
        var d = direction.Normalized();
        return new Thing { Endless = true, Origin = origin, Direction = d, Nearest = q => (origin + d * Vec3d.Dot(q - origin, d), true) };
    }

    private static Thing? ThingOf(CadSession s, SelItem item)
    {
        switch (item.Kind)
        {
            case SelKind.OriginPlane:
                return item.Key switch { "XY" => Plane(Vec3d.Zero, Vec3d.UnitZ), "XZ" => Plane(Vec3d.Zero, Vec3d.UnitY), "YZ" => Plane(Vec3d.Zero, Vec3d.UnitX), _ => null };
            case SelKind.OriginAxis:
                return item.Key switch { "X" => Axis(Vec3d.Zero, Vec3d.UnitX), "Y" => Axis(Vec3d.Zero, Vec3d.UnitY), "Z" => Axis(Vec3d.Zero, Vec3d.UnitZ), _ => null };
            case SelKind.ConstructionPlane:
            case SelKind.ConstructionAxis:
            {
                if (!s.State.Construction.TryGetValue(item.Key, out var c)) return null;
                return c.Kind switch
                {
                    ConstructionKind.Plane => Plane(c.Plane.Origin, c.Plane.ZDir),
                    ConstructionKind.Axis => Axis(c.Axis.Origin, c.Axis.Direction),
                    _ => PointThing(c.Point),
                };
            }
            case SelKind.SketchPoint:
            case SelKind.SketchCurve:
            {
                if (!s.State.Sketches.TryGetValue(item.Key, out var sketch)) return null;
                // (The sketch being drawn is measured as it stands, not as it was last recomputed.)
                var model = s.ActiveSketchId == item.Key && s.ActiveSketch is { } active ? active.Model : sketch.Model;
                if (item.Kind == SelKind.SketchPoint) return model.Points.FirstOrDefault(x => x.Id == item.Index) is { } point ? PointThing(sketch.Frame.PointAt(point.Position)) : null;
                return model.Curves.FirstOrDefault(x => x.Id == item.Index) is { } curve ? SketchCurve(sketch.Frame, model, curve) : null;
            }
            case SelKind.Body:
            case SelKind.Face:
            case SelKind.Edge:
            {
                var body = s.State.Body(item.Key);
                if (body == null) return null;
                var mesh = body.Mesh(s.Kernel, s.Evaluator.Tessellation);
                var world = EvalContext.ComponentToWorld(s.Doc, s.State, body.ComponentId);
                var info = Meshes.GetValue(mesh, m => new MeshInfo(m));
                if (item.Kind == SelKind.Face && (item.Index < 0 || item.Index >= mesh.Faces.Count)) return null;
                if (item.Kind == SelKind.Edge && (item.Index < 0 || item.Index >= mesh.Edges.Count)) return null;
                return BodyThing(info, world, item.Kind, item.Index);
            }
            default: return null;
        }
    }

    private static Thing PointThing(Vec3d p)
    {
        var t = new Thing { Nearest = _ => (p, true) };
        t.Set.AddPoint(p);
        return t;
    }

    /// <summary>
    /// A sketch curve: drawn as a line of points, and the nearest point of the true curve found on the sketch's
    /// plane (the nearest point of a flat curve to a point off its plane is the nearest to the point's foot on the
    /// plane), from the nearest drawn point by Newton's steps on how far along the curve it is.
    /// </summary>
    private static Thing SketchCurve(Frame3d frame, SketchModel model, SkCurve curve)
    {
        var c = model.ToCurve2d(curve);
        const int Steps = 96;
        var t = new Thing();
        var drawn = new List<Vec3d>();
        for (int i = 0; i <= Steps; i++) drawn.Add(frame.PointAt(c.PointAt(i / (double)Steps)));
        t.Set.AddPolyline(drawn);
        if (curve.Type == SkCurveType.Line) { t.Direction = (drawn[^1] - drawn[0]).Normalized(); if (t.Direction.Value.IsZero()) t.Direction = null; }
        // (Round a closed curve, a circle, "how far along" runs on past the end into the beginning.)
        bool closed = c.IsClosed;
        Vec2d At(double u) => c.PointAt(closed ? u - Math.Floor(u) : Math.Clamp(u, 0, 1));
        Vec2d Slope(double u) => c.DerivativeAt(closed ? u - Math.Floor(u) : Math.Clamp(u, 0, 1));
        t.Nearest = q =>
        {
            var flat = frame.ToLocal(q);
            double best = double.MaxValue, at = 0;
            for (int i = 0; i <= Steps; i++) { double d = Vec2d.Distance(c.PointAt(i / (double)Steps), flat); if (d < best) { best = d; at = i / (double)Steps; } }
            // f(u) = (C(u) - q) . C'(u) is nought at the nearest point; its slope by a small difference.
            double F(double u) => Vec2d.Dot(At(u) - flat, Slope(u));
            double lo = at - 1.0 / Steps, hi = at + 1.0 / Steps, x = at;
            if (!closed) { lo = Math.Max(0, lo); hi = Math.Min(1, hi); }
            for (int i = 0; i < 40; i++)
            {
                double h = 1e-6, a = Math.Max(lo, x - h), b = Math.Min(hi, x + h);
                double slope = (F(b) - F(a)) / (b - a);
                if (!(Math.Abs(slope) > 1e-300)) break;
                double next = Math.Clamp(x - F(x) / slope, lo, hi);
                if (Math.Abs(next - x) < 1e-15) { x = next; break; }
                x = next;
            }
            // (Kept only if it is nearer than the drawn point it started from: a step can run to the end of its stretch.)
            if (Vec2d.Distance(At(x), flat) > best) x = at;
            return (frame.PointAt(At(x)), true);
        };
        return t;
    }

    // ---- bodies, by their display mesh ----

    private static readonly ConditionalWeakTable<ShapeMesh, MeshInfo> Meshes = new();

    /// <summary>What a display mesh is asked for when measuring, worked out once and kept with it. Everything in the body's own coordinates.</summary>
    private sealed class MeshInfo
    {
        public readonly ShapeMesh Mesh;
        public readonly double Size;
        private ProximitySet? _body;
        private readonly Dictionary<int, FaceInfo> _faces = new();
        private readonly Dictionary<int, ProximitySet> _edges = new();
        private List<int>[]? _edgesOfFace;

        public MeshInfo(ShapeMesh mesh) { Mesh = mesh; Size = 1 + mesh.Bounds().Diagonal; }

        /// <summary>All the body's triangles, each tagged with its face.</summary>
        public ProximitySet Body
        {
            get
            {
                if (_body != null) return _body;
                var set = new ProximitySet();
                for (int t = 0; t < Mesh.TriangleCount; t++) { var (a, b, c) = Mesh.Triangle(t); set.AddTriangle(a, b, c, Mesh.TriangleFace[t]); }
                return _body = set;
            }
        }

        public ProximitySet Edge(int e)
        {
            if (_edges.TryGetValue(e, out var set)) return set;
            set = new ProximitySet();
            set.AddPolyline(Mesh.Edges[e].Points, e);
            return _edges[e] = set;
        }

        /// <summary>The edges round a face (not the seam a closed face is sewn up along, which is no end of it).</summary>
        public List<int> EdgesOf(int face)
        {
            if (_edgesOfFace == null)
            {
                _edgesOfFace = new List<int>[Mesh.Faces.Count];
                for (int f = 0; f < _edgesOfFace.Length; f++) _edgesOfFace[f] = new List<int>();
                for (int e = 0; e < Mesh.Edges.Count; e++)
                {
                    var edge = Mesh.Edges[e];
                    if (edge.IsSeam || edge.Points.Count == 0) continue;
                    if (edge.FaceA >= 0 && edge.FaceA < _edgesOfFace.Length) _edgesOfFace[edge.FaceA].Add(e);
                    if (edge.FaceB >= 0 && edge.FaceB < _edgesOfFace.Length && edge.FaceB != edge.FaceA) _edgesOfFace[edge.FaceB].Add(e);
                }
            }
            return face >= 0 && face < _edgesOfFace.Length ? _edgesOfFace[face] : new List<int>();
        }

        public FaceInfo Face(int f)
        {
            if (_faces.TryGetValue(f, out var info)) return info;
            info = new FaceInfo();
            for (int t = 0; t < Mesh.TriangleCount; t++)
                if (Mesh.TriangleFace[t] == f) { var (a, b, c) = Mesh.Triangle(t); info.Triangles.AddTriangle(a, b, c, t); }
            foreach (int e in EdgesOf(f)) info.Rim.AddPolyline(Mesh.Edges[e].Points, e);
            // How far the triangles stand off the true surface: the most that the middle of any triangle's side does.
            var face = Mesh.Faces[f];
            if (face.Kind is SurfaceKind.Cylinder or SurfaceKind.Sphere)
                for (int t = 0; t < Mesh.TriangleCount; t++)
                {
                    if (Mesh.TriangleFace[t] != f) continue;
                    var (a, b, c) = Mesh.Triangle(t);
                    foreach (var m in new[] { (a + b) * 0.5, (b + c) * 0.5, (c + a) * 0.5, (a + b + c) / 3 })
                        if (OnSurface(face, m) is { } on) info.StandOff = Math.Max(info.StandOff, Vec3d.Distance(on, m));
                }
            return _faces[f] = info;
        }
    }

    private sealed class FaceInfo
    {
        public readonly ProximitySet Triangles = new(), Rim = new();
        public double StandOff;
    }

    /// <summary>The foot of a point on a face's whole surface (as if the face had no outline), where the mesh records a formula for it.</summary>
    private static Vec3d? OnSurface(MeshFace face, Vec3d q)
    {
        var d = face.Direction.Normalized();
        switch (face.Kind)
        {
            case SurfaceKind.Plane:
                return d.IsZero() ? null : q - d * Vec3d.Dot(q - face.Origin, d);
            case SurfaceKind.Cylinder:
            {
                if (d.IsZero() || !(face.Radius > 0)) return null;
                var v = q - face.Origin;
                double along = Vec3d.Dot(v, d);
                var out_ = v - d * along;
                // (On the axis itself every point round the cylinder is as near as any other.)
                if (out_.Length < 1e-12 * (1 + face.Radius)) return null;
                return face.Origin + d * along + out_.Normalized() * face.Radius;
            }
            case SurfaceKind.Sphere:
            {
                var v = q - face.Origin;
                if (!(face.Radius > 0) || v.Length < 1e-12 * (1 + face.Radius)) return null;
                return face.Origin + v.Normalized() * face.Radius;
            }
            default: return null;
        }
    }

    private static (Vec3d P, bool Exact) NearestOnFace(MeshInfo info, int f, Vec3d q)
    {
        var face = info.Mesh.Faces[f];
        var fi = info.Face(f);
        if (fi.Triangles.Count == 0) return (q, false);
        var drawn = fi.Triangles.Closest(q)!.Value;
        // A flat face whose direction was not recorded: its triangles' own.
        if (face.Kind == SurfaceKind.Plane && face.Direction.IsZero())
            face = new MeshFace { Kind = SurfaceKind.Plane, Origin = info.Mesh.FaceCentroid(f), Direction = info.Mesh.FaceNormal(f) };
        if (OnSurface(face, q) is not { } foot) return (drawn.OnB, false);
        // Is the foot within the face's outline? It is if the nearest drawn point to it is no further off than the
        // triangles stand off the surface, and is not on the drawn outline (where it would be for a foot beyond it).
        var under = fi.Triangles.Closest(foot)!.Value;
        double fine = 1e-9 * info.Size;
        bool within = under.Distance <= 2 * fi.StandOff + fine;
        bool onRim = fi.Rim.Count > 0 && fi.Rim.Closest(under.OnB)!.Value.Distance <= 1e-7 * info.Size;
        if (within && !onRim) return (foot, true);
        // On the outline itself (the foot is a point of one of the face's edges, as near as numbers go) it is the face's too.
        if (within)
            foreach (int e in info.EdgesOf(f))
            {
                var on = NearestOnEdge(info, e, foot);
                if (on.Exact && Vec3d.Distance(on.P, foot) <= fine) return (foot, true);
            }
        // Outside the outline: the nearest point of the edges round the face.
        (Vec3d P, bool Exact) best = (drawn.OnB, false); double least = double.MaxValue;
        foreach (int e in info.EdgesOf(f))
        {
            var on = NearestOnEdge(info, e, q);
            double d = Vec3d.Distance(on.P, q);
            if (d < least) { least = d; best = on; }
        }
        if (least == double.MaxValue) return within ? (foot, true) : (drawn.OnB, false);
        // (Within a hair of the outline, where a curved edge is drawn with straight pieces, there is no telling
        // from the mesh which side of the true edge the foot is on: the edge's point is given, and not called exact.)
        return within ? (best.P, false) : best;
    }

    private static (Vec3d P, bool Exact) NearestOnEdge(MeshInfo info, int e, Vec3d q)
    {
        var edge = info.Mesh.Edges[e];
        var pts = edge.Points;
        if (pts.Count == 0) return (q, false);
        if (pts.Count == 1) return (pts[0], true);
        var drawn = info.Edge(e).Closest(q)!.Value.OnB;
        switch (edge.Kind)
        {
            case CurveKind.Line:
                return (ProximitySet.OnSegment(q, pts[0], pts[^1]), true);
            case CurveKind.Circle:
            {
                var d = edge.Direction.Normalized();
                if (d.IsZero() || !(edge.Radius > 0)) break;
                var v = q - edge.Origin;
                var flat = v - d * Vec3d.Dot(v, d);
                if (flat.Length < 1e-12 * (1 + edge.Radius)) break;
                var on = edge.Origin + flat.Normalized() * edge.Radius;
                // A whole circle, or the point is over the arc: the drawn arc's nearest point to it is then not one
                // of the arc's two ends.
                bool whole = Vec3d.Distance(pts[0], pts[^1]) < 1e-9 * info.Size;
                var near = info.Edge(e).Closest(on)!.Value.OnB;
                double fine = 1e-9 * info.Size;
                if (whole || (Vec3d.Distance(near, pts[0]) > fine && Vec3d.Distance(near, pts[^1]) > fine)) return (on, true);
                // Past an end of the arc: that end.
                return (Vec3d.Distance(q, pts[0]) <= Vec3d.Distance(q, pts[^1]) ? pts[0] : pts[^1], true);
            }
        }
        return (drawn, false);
    }

    private static Thing BodyThing(MeshInfo info, Mat4d world, SelKind kind, int index)
    {
        var mesh = info.Mesh;
        bool moved = !world.IsIdentity;
        var back = moved ? world.Inverse() : world;
        Vec3d Out(Vec3d p) => moved ? world.TransformPoint(p) : p;
        Vec3d In(Vec3d p) => moved ? back.TransformPoint(p) : p;
        var local = kind switch { SelKind.Face => info.Face(index).Triangles, SelKind.Edge => info.Edge(index), _ => info.Body };
        var t = new Thing { Set = moved ? Moved(mesh, kind, index, world) : local };
        t.Nearest = kind switch
        {
            SelKind.Face => q => { var (p, exact) = NearestOnFace(info, index, In(q)); return (Out(p), exact); },
            SelKind.Edge => q => { var (p, exact) = NearestOnEdge(info, index, In(q)); return (Out(p), exact); },
            // A whole body: the face the nearest triangle belongs to.
            _ => q =>
            {
                var at = In(q);
                if (info.Body.Closest(at) is not { } nearest) return (q, false);
                var (p, exact) = NearestOnFace(info, nearest.TagB, at);
                return (Out(p), exact);
            },
        };
        if (kind == SelKind.Face && mesh.Faces[index].Kind is SurfaceKind.Plane or SurfaceKind.Cylinder)
        {
            var face = mesh.Faces[index];
            var d = face.Direction.IsZero() && face.Kind == SurfaceKind.Plane ? mesh.FaceNormal(index) : face.Direction;
            if (!d.IsZero()) { t.Direction = world.TransformVector(d).Normalized(); t.Flat = face.Kind == SurfaceKind.Plane; }
        }
        if (kind == SelKind.Edge && mesh.Edges[index].Kind == CurveKind.Line && mesh.Edges[index].Points.Count > 1)
        {
            var pts = mesh.Edges[index].Points;
            var d = world.TransformVector(pts[^1] - pts[0]).Normalized();
            if (!d.IsZero()) t.Direction = d;
        }
        return t;
    }

    /// <summary>The drawn pieces of a body, face or edge that sits in a component that has been moved, in world coordinates.</summary>
    private static ProximitySet Moved(ShapeMesh mesh, SelKind kind, int index, Mat4d world)
    {
        var set = new ProximitySet();
        if (kind == SelKind.Edge) { set.AddPolyline(mesh.Edges[index].Points.Select(world.TransformPoint).ToList(), index); return set; }
        for (int t = 0; t < mesh.TriangleCount; t++)
        {
            if (kind == SelKind.Face && mesh.TriangleFace[t] != index) continue;
            var (a, b, c) = mesh.Triangle(t);
            set.AddTriangle(world.TransformPoint(a), world.TransformPoint(b), world.TransformPoint(c), mesh.TriangleFace[t]);
        }
        return set;
    }

    // ---- angles, and two endless things ----

    private static double? AngleOf(Thing a, Thing b)
    {
        if (a.Direction is not { } d1 || b.Direction is not { } d2) return null;
        double dot = Math.Clamp(Math.Abs(Vec3d.Dot(d1, d2)), 0, 1);
        // Two lines, or two flat things by their normals: the angle between the two directions. A line and a flat
        // thing: what the line makes with the plane, which is a right angle less what it makes with the normal.
        return a.Flat == b.Flat ? Math.Acos(dot) : Math.Asin(dot);
    }

    private static Measurement Endless(Thing a, Thing b)
    {
        Vec3d d1 = a.Direction!.Value, d2 = b.Direction!.Value;
        double? angle = AngleOf(a, b);
        if (a.Flat && b.Flat)
        {
            // Two planes: apart only if parallel.
            if (Vec3d.Cross(d1, d2).Length < 1e-12) { var q = b.Nearest(a.Origin).P; return new Measurement(Vec3d.Distance(a.Origin, q), a.Origin, q, angle, true); }
            var along = Vec3d.Cross(d1, d2).Normalized();
            // A point on both: from a's origin, across a (square to the line they share) until b is met.
            var across = Vec3d.Cross(along, d1);
            var p = a.Origin + across * (Vec3d.Dot(b.Origin - a.Origin, d2) / Vec3d.Dot(across, d2));
            return new Measurement(0, p, p, angle, true);
        }
        if (a.Flat != b.Flat)
        {
            var (plane, line) = a.Flat ? (a, b) : (b, a);
            Vec3d n = plane.Direction!.Value, d = line.Direction!.Value;
            double slope = Vec3d.Dot(d, n);
            Vec3d onLine, onPlane;
            if (Math.Abs(slope) < 1e-12) { onLine = line.Origin; onPlane = plane.Nearest(onLine).P; }
            else { onLine = line.Origin + d * (Vec3d.Dot(plane.Origin - line.Origin, n) / slope); onPlane = onLine; }
            return a.Flat ? new Measurement(Vec3d.Distance(onLine, onPlane), onPlane, onLine, angle, true) : new Measurement(Vec3d.Distance(onLine, onPlane), onLine, onPlane, angle, true);
        }
        // Two lines: the nearest points of each to the other (for parallel lines, from the first one's origin).
        var r = a.Origin - b.Origin;
        double e = Vec3d.Dot(d1, d2), c = Vec3d.Dot(d1, r), f = Vec3d.Dot(d2, r), denom = 1 - e * e;
        double s = denom > 1e-12 ? (e * f - c) / denom : 0;
        var pa = a.Origin + d1 * s;
        var pb = b.Nearest(pa).P;
        return new Measurement(Vec3d.Distance(pa, pb), pa, pb, angle, true);
    }
}
