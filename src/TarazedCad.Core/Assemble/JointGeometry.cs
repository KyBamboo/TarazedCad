using System.Globalization;
using TarazedCad.Core.Data;
using TarazedCad.Core.Eval;
using TarazedCad.Core.Features;
using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace TarazedCad.Core.Assemble;

/// <summary>A joint origin resolved on geometry: a frame in the local coordinates of its component.</summary>
/// <param name="Normal">The Z axis is an outward surface normal (planar faces, rims of holes): two such origins mate face to face.</param>
public sealed record ResolvedOrigin(string ComponentId, Mat4d Frame, bool Normal, string Description);

/// <summary>
/// Joint origins snapped to geometry (Fusion's joint origin snaps), resolved in the coordinates of the component that
/// owns the geometry so they follow the part wherever joints or explode steps move it, and re-found by the topology
/// hints when the geometry changes:
/// <list type="bullet">
/// <item>planar face → its centre, Z = outward normal;</item>
/// <item>cylindrical / conical face → its axis (middle, start or end of the face), Z along the axis;</item>
/// <item>circular edge → its centre, Z = normal of the planar face it bounds (outward), else the circle axis;</item>
/// <item>straight edge → its midpoint (or an end), Z along the edge;</item>
/// <item>component origin axes, construction axes, sketch lines and explicit axes.</item>
/// </list>
/// Directions of edges and axes are made canonical (largest component positive) and X is the component's X axis
/// projected across Z (Y when Z is along X), so both kernels — and two matching edges of two parts — give the same frame.
/// </summary>
public static class JointGeometry
{
    public static ResolvedOrigin Resolve(EvalContext ctx, AxisRef? r, JointSnap snap, string? componentKey, string label)
    {
        ComponentData NeedComponent()
        {
            var c = AssemblySolver.FindComponent(ctx.Doc, componentKey);
            if (c == null) throw new FeatureException(string.IsNullOrWhiteSpace(componentKey)
                ? $"Pick the {label} on the geometry of a component (or name the component)."
                : $"{label}: there is no component '{componentKey}'.");
            return c;
        }
        if (r == null)
        {
            var c = NeedComponent();
            return new ResolvedOrigin(c.Id, Mat4d.Identity, false, $"origin of {c.Name}");
        }
        switch (r.Kind)
        {
            case AxisRefKind.OriginX:
            case AxisRefKind.OriginY:
            case AxisRefKind.OriginZ:
                {
                    var c = NeedComponent();
                    var z = r.Kind == AxisRefKind.OriginX ? Vec3d.UnitX : r.Kind == AxisRefKind.OriginY ? Vec3d.UnitY : Vec3d.UnitZ;
                    if (r.Flip) z = -z;
                    return new ResolvedOrigin(c.Id, Frame(Vec3d.Zero, z), false, $"{r.Kind.ToString()[^1]} axis of {c.Name}");
                }
            case AxisRefKind.Face:
            case AxisRefKind.Edge:
                return OnBody(ctx, r, snap, label);
            case AxisRefKind.Construction:
            case AxisRefKind.SketchLine:
                {
                    var c = NeedComponent();
                    var world = ctx.ResolveAxis(r);
                    var toLocal = ctx.ComponentToWorld(c.Id).Inverse();
                    var a = world.Transformed(toLocal);
                    return new ResolvedOrigin(c.Id, Frame(a.Origin, a.Direction), false, r.ToString());
                }
            default:
                {
                    var c = NeedComponent();
                    var a = r.Axis ?? Axis3d.Z;
                    var d = r.Flip ? -a.Direction : a.Direction;
                    return new ResolvedOrigin(c.Id, Frame(a.Origin, d), false, $"point ({a.Origin.X:0.##}, {a.Origin.Y:0.##}, {a.Origin.Z:0.##}) of {c.Name}");
                }
        }
    }

    private static ResolvedOrigin OnBody(EvalContext ctx, AxisRef r, JointSnap snap, string label)
    {
        var (body, mesh, idx) = ctx.ResolveTopo(r.BodyKey!, r.Topo!.Value);
        var name = ctx.BodyName(body);
        var comp = body.ComponentId;
        if (r.Kind == AxisRefKind.Face)
        {
            var f = mesh.Faces[idx];
            switch (f.Kind)
            {
                case SurfaceKind.Plane:
                    {
                        var n = mesh.FaceNormal(idx);
                        if (r.Flip) n = -n;
                        return new ResolvedOrigin(comp, Frame(mesh.FaceCentroid(idx), n), true, $"centre of a face of {name}");
                    }
                case SurfaceKind.Cylinder or SurfaceKind.Cone or SurfaceKind.Revolution or SurfaceKind.Torus:
                    {
                        // The face's extent along its (canonical) axis, from its triangle vertices; Snap picks the
                        // start, middle or end of that range on the axis.
                        var dir = Canon(f.Direction);
                        double lo = double.MaxValue, hi = double.MinValue;
                        for (int t = 0; t < mesh.TriangleCount; t++)
                        {
                            if (mesh.TriangleFace[t] != idx) continue;
                            for (int k = 0; k < 3; k++)
                            {
                                var s = Vec3d.Dot(mesh.Positions[mesh.Indices[3 * t + k]] - f.Origin, dir);
                                lo = Math.Min(lo, s); hi = Math.Max(hi, s);
                            }
                        }
                        if (lo > hi) lo = hi = 0;
                        var at = snap switch { JointSnap.Start => lo, JointSnap.End => hi, _ => (lo + hi) / 2 };
                        return new ResolvedOrigin(comp, Frame(f.Origin + dir * at, r.Flip ? -dir : dir), false, $"axis of a round face of {name}");
                    }
                case SurfaceKind.Sphere:
                    return new ResolvedOrigin(comp, Frame(f.Origin, r.Flip ? -Vec3d.UnitZ : Vec3d.UnitZ), false, $"centre of a sphere of {name}");
                default:
                    throw new FeatureException($"{label}: pick a planar or cylindrical face, or an edge.");
            }
        }
        var e = mesh.Edges[idx];
        switch (e.Kind)
        {
            case CurveKind.Circle or CurveKind.Ellipse:
                {
                    // Orient the axis like the outward normal of the planar face the circle bounds (a hole's rim, a boss top).
                    var axis = e.Direction.Normalized();
                    bool normal = false;
                    foreach (var fi in new[] { e.FaceA, e.FaceB })
                    {
                        if (fi < 0 || fi >= mesh.Faces.Count || mesh.Faces[fi].Kind != SurfaceKind.Plane) continue;
                        var n = mesh.FaceNormal(fi);
                        if (Math.Abs(Vec3d.Dot(n, axis)) < 0.999) continue;
                        axis = n; normal = true; break;
                    }
                    if (!normal) axis = Canon(axis);
                    if (r.Flip) axis = -axis;
                    return new ResolvedOrigin(comp, Frame(e.Origin, axis), normal, $"centre of a round edge of {name}");
                }
            default:
                {
                    if (e.Points.Count < 2) throw new FeatureException($"{label}: the edge has no length.");
                    var a = e.Points[0]; var b = e.Points[^1];
                    var dir = (b - a).Normalized();
                    if (dir.IsZero()) throw new FeatureException($"{label}: pick an open edge or a circle.");
                    // Order the end points along the canonical direction, so Start and End do not depend on which way
                    // the kernel happens to run the edge.
                    var canon = Canon(dir);
                    if (Vec3d.Dot(canon, dir) < 0) (a, b) = (b, a);
                    var p = snap switch { JointSnap.Start => a, JointSnap.End => b, _ => e.Kind == CurveKind.Line ? (a + b) * 0.5 : e.Midpoint() };
                    return new ResolvedOrigin(comp, Frame(p, r.Flip ? -canon : canon), false, $"{(snap == JointSnap.Middle ? "middle" : snap.ToString().ToLowerInvariant())} of an edge of {name}");
                }
        }
    }

    /// <summary>Frame (local → component) with Z along <paramref name="z"/> and a stable X.</summary>
    public static Mat4d Frame(Vec3d origin, Vec3d z, Vec3d? xHint = null) => Frame3d.FromNormal(origin, z, xHint).ToMatrix();

    /// <summary>Unit direction with its largest component made positive.</summary>
    public static Vec3d Canon(Vec3d d)
    {
        // Near-ties (within 1e-9) go to X, then Y, so a 45° direction gets the same sign from either kernel.
        d = d.Normalized();
        double ax = Math.Abs(d.X), ay = Math.Abs(d.Y), az = Math.Abs(d.Z);
        double big = ax >= ay - 1e-9 && ax >= az - 1e-9 ? d.X : ay >= az - 1e-9 ? d.Y : d.Z;
        return big < 0 ? -d : d;
    }

    // ---------------- script specs ----------------

    /// <summary>
    /// Turns a script spec into a joint origin on a component's current geometry (resolved now, stored as a topology
    /// reference so it is re-found when the geometry changes):
    /// <c>origin</c> | <c>x</c> | <c>y</c> | <c>z</c> (component origin axes) · <c>face +Z</c> (outermost planar face facing +Z) ·
    /// <c>edge +Z -Y [start|end]</c> (straight edge between the outermost +Z and -Y faces) · <c>circle +Z [largest|smallest]</c>
    /// (round edge on the outermost +Z face) · <c>cylinder [largest|smallest] [start|end]</c> · <c>point x y z [+Z]</c> (component
    /// coordinates). Prefix <c>body &lt;name&gt;</c> to search one body only; append <c>flip</c> to reverse the Z axis.
    /// </summary>
    public static (AxisRef? Ref, JointSnap Snap) FromSpec(EvalContext ctx, string componentId, string? spec)
    {
        var tokens = (spec ?? "").Replace(',', ' ').Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        var snap = JointSnap.Middle;
        bool flip = false;
        if (tokens.RemoveAll(t => t.Equals("start", StringComparison.OrdinalIgnoreCase)) > 0) snap = JointSnap.Start;
        if (tokens.RemoveAll(t => t.Equals("end", StringComparison.OrdinalIgnoreCase)) > 0) snap = JointSnap.End;
        tokens.RemoveAll(t => t.Equals("middle", StringComparison.OrdinalIgnoreCase) || t.Equals("center", StringComparison.OrdinalIgnoreCase) || t.Equals("centre", StringComparison.OrdinalIgnoreCase));
        if (tokens.RemoveAll(t => t.Equals("flip", StringComparison.OrdinalIgnoreCase)) > 0) flip = true;
        string? bodyFilter = null;
        if (tokens.Count >= 2 && tokens[0].Equals("body", StringComparison.OrdinalIgnoreCase))
        {
            // Body names may contain spaces: everything up to the next keyword.
            var keywords = new[] { "face", "edge", "circle", "cylinder", "point" };
            int k = 1;
            var parts = new List<string>();
            while (k < tokens.Count && !keywords.Contains(tokens[k].ToLowerInvariant())) parts.Add(tokens[k++]);
            bodyFilter = string.Join(' ', parts);
            tokens = tokens.Skip(k).ToList();
        }
        AxisRef? Done(AxisRef? r) => r == null ? null : flip ? r with { Flip = true } : r;
        if (tokens.Count == 0 || tokens[0].Equals("origin", StringComparison.OrdinalIgnoreCase))
            return (flip ? AxisRef.Z with { Flip = true } : null, snap);
        var kind = tokens[0].ToLowerInvariant();
        switch (kind)
        {
            case "x": return (Done(AxisRef.X), snap);
            case "y": return (Done(AxisRef.Y), snap);
            case "z": return (Done(AxisRef.Z), snap);
            case "point":
                {
                    if (tokens.Count < 4) throw new ArgumentException("point needs x y z (component coordinates, mm).");
                    var p = new Vec3d(Num(tokens[1]), Num(tokens[2]), Num(tokens[3]));
                    var n = tokens.Count > 4 ? Dir(tokens[4]) : Vec3d.UnitZ;
                    return (Done(AxisRef.OfAxis(new Axis3d(p, n))), snap);
                }
        }
        var bodies = ctx.State.Bodies.Where(b => b.ComponentId == componentId)
            .Where(b => bodyFilter == null || string.Equals(ctx.BodyName(b), bodyFilter, StringComparison.OrdinalIgnoreCase) || b.Key == bodyFilter).ToList();
        if (bodies.Count == 0) throw new ArgumentException(bodyFilter != null ? $"No body '{bodyFilter}' in the component." : "The component has no bodies to snap to.");
        switch (kind)
        {
            case "face":
                {
                    if (tokens.Count < 2) throw new ArgumentException("face needs a direction, e.g. 'face +Z'.");
                    var (b, mesh, f) = OutermostFace(ctx, bodies, Dir(tokens[1])) ?? throw new ArgumentException($"No planar face facing {tokens[1]}.");
                    return (Done(AxisRef.OfFace(b.Key, TopoRef.Face(mesh, f))), snap);
                }
            case "edge":
                {
                    if (tokens.Count < 3) throw new ArgumentException("edge needs two face directions, e.g. 'edge +Z -Y'.");
                    // The longest straight edge shared by an outermost face of each direction (e.g. the top-front
                    // edge).
                    var d1 = Dir(tokens[1]); var d2 = Dir(tokens[2]);
                    var best = (Body: (EvalBody?)null, Mesh: (ShapeMesh?)null, Edge: -1, Len: 0.0);
                    foreach (var b in bodies)
                    {
                        var mesh = ctx.MeshOf(b);
                        var fa = ExtremeFaces(mesh, d1); var fb = ExtremeFaces(mesh, d2);
                        if (fa.Count == 0 || fb.Count == 0) continue;
                        for (int i = 0; i < mesh.Edges.Count; i++)
                        {
                            var e = mesh.Edges[i];
                            if (e.Kind != CurveKind.Line || e.IsSeam) continue;
                            bool between = (fa.Contains(e.FaceA) && fb.Contains(e.FaceB)) || (fa.Contains(e.FaceB) && fb.Contains(e.FaceA));
                            if (!between) continue;
                            var len = e.Length();
                            if (len > best.Len) best = (b, mesh, i, len);
                        }
                    }
                    if (best.Body == null) throw new ArgumentException($"No straight edge between the outermost {tokens[1]} and {tokens[2]} faces.");
                    return (Done(AxisRef.OfEdge(best.Body.Key, TopoRef.Edge(best.Mesh!, best.Edge))), snap);
                }
            case "circle":
                {
                    if (tokens.Count < 2) throw new ArgumentException("circle needs the direction of the face it is on, e.g. 'circle +Z'.");
                    var dir = Dir(tokens[1]);
                    bool smallest = tokens.Skip(2).Any(t => t.Equals("smallest", StringComparison.OrdinalIgnoreCase));
                    var found = (Body: (EvalBody?)null, Mesh: (ShapeMesh?)null, Edge: -1, R: 0.0);
                    // Circles whose axis is along dir; the one furthest along dir wins, ties (within 1 µm) broken by
                    // radius.
                    double top = double.MinValue;
                    foreach (var b in bodies)
                    {
                        var mesh = ctx.MeshOf(b);
                        for (int i = 0; i < mesh.Edges.Count; i++)
                        {
                            var e = mesh.Edges[i];
                            if (e.Kind != CurveKind.Circle || Math.Abs(Vec3d.Dot(e.Direction.Normalized(), dir)) < 0.999) continue;
                            var h = Vec3d.Dot(e.Origin, dir);
                            bool better = found.Body == null || h > top + 1e-6 || (Math.Abs(h - top) <= 1e-6 && (smallest ? e.Radius < found.R : e.Radius > found.R));
                            if (better) { found = (b, mesh, i, e.Radius); top = Math.Max(top, h); }
                        }
                    }
                    if (found.Body == null) throw new ArgumentException($"No round edge facing {tokens[1]}.");
                    return (Done(AxisRef.OfEdge(found.Body.Key, TopoRef.Edge(found.Mesh!, found.Edge))), snap);
                }
            case "cylinder":
                {
                    bool smallest = tokens.Skip(1).Any(t => t.Equals("smallest", StringComparison.OrdinalIgnoreCase));
                    // "cylinder near x y z": the round face nearest that point (component coordinates): the wall of
                    // the hole a pivot screw goes through, say, when the body has other round faces (bends, corners).
                    Vec3d? near = null;
                    int at = tokens.FindIndex(t => t.Equals("near", StringComparison.OrdinalIgnoreCase));
                    if (at >= 0)
                    {
                        if (tokens.Count < at + 4) throw new ArgumentException("'cylinder near' needs x y z (component coordinates, mm).");
                        near = new Vec3d(Num(tokens[at + 1]), Num(tokens[at + 2]), Num(tokens[at + 3]));
                    }
                    var found = (Body: (EvalBody?)null, Mesh: (ShapeMesh?)null, Face: -1, R: 0.0);
                    double nearest = double.MaxValue;
                    foreach (var b in bodies)
                    {
                        var mesh = ctx.MeshOf(b);
                        for (int i = 0; i < mesh.Faces.Count; i++)
                        {
                            var f = mesh.Faces[i];
                            if (f.Kind != SurfaceKind.Cylinder) continue;
                            if (near is { } p)
                            {
                                double d = mesh.DistanceToFace(i, p);
                                if (d < nearest) { nearest = d; found = (b, mesh, i, f.Radius); }
                            }
                            else if (found.Body == null || (smallest ? f.Radius < found.R : f.Radius > found.R)) found = (b, mesh, i, f.Radius);
                        }
                    }
                    if (found.Body == null) throw new ArgumentException("No cylindrical face.");
                    return (Done(AxisRef.OfFace(found.Body.Key, TopoRef.Face(found.Mesh!, found.Face))), snap);
                }
        }
        throw new ArgumentException($"Unknown joint origin '{spec}'. Use origin, x|y|z, face <dir>, edge <dir> <dir>, circle <dir>, cylinder [near x y z] or point x y z.");
    }

    private static (EvalBody, ShapeMesh, int)? OutermostFace(EvalContext ctx, IEnumerable<EvalBody> bodies, Vec3d dir)
    {
        (EvalBody, ShapeMesh, int)? best = null;
        double bestH = double.MinValue, bestArea = 0;
        foreach (var b in bodies)
        {
            var mesh = ctx.MeshOf(b);
            for (int i = 0; i < mesh.Faces.Count; i++)
            {
                if (mesh.Faces[i].Kind != SurfaceKind.Plane || Vec3d.Dot(mesh.FaceNormal(i), dir) < 0.999) continue;
                var h = Vec3d.Dot(mesh.FaceCentroid(i), dir);
                var area = mesh.FaceArea(i);
                // Outermost wins; among coplanar faces the largest.
                if (h > bestH + 1e-6 || (Math.Abs(h - bestH) <= 1e-6 && area > bestArea)) { best = (b, mesh, i); bestH = Math.Max(h, bestH); bestArea = area; }
            }
        }
        return best;
    }

    /// <summary>Planar faces of a mesh facing <paramref name="dir"/> at its outermost level along it.</summary>
    private static HashSet<int> ExtremeFaces(ShapeMesh mesh, Vec3d dir)
    {
        var cands = new List<(int F, double H)>();
        for (int i = 0; i < mesh.Faces.Count; i++)
            if (mesh.Faces[i].Kind == SurfaceKind.Plane && Vec3d.Dot(mesh.FaceNormal(i), dir) > 0.999) cands.Add((i, Vec3d.Dot(mesh.FaceCentroid(i), dir)));
        if (cands.Count == 0) return new HashSet<int>();
        var top = cands.Max(c => c.H);
        var tol = 1e-6 * Math.Max(1, mesh.Bounds().Diagonal);
        return cands.Where(c => c.H >= top - tol).Select(c => c.F).ToHashSet();
    }

    private static double Num(string s) => double.Parse(s.Replace("mm", "", StringComparison.OrdinalIgnoreCase), NumberStyles.Float, CultureInfo.InvariantCulture);

    /// <summary>Parses +X, -Y, Z, "0,0,1"-style directions.</summary>
    public static Vec3d Dir(string s) => s.Trim().ToUpperInvariant() switch
    {
        "+X" or "X" => Vec3d.UnitX, "-X" => -Vec3d.UnitX,
        "+Y" or "Y" => Vec3d.UnitY, "-Y" => -Vec3d.UnitY,
        "+Z" or "Z" or "UP" or "TOP" => Vec3d.UnitZ, "-Z" or "DOWN" or "BOTTOM" => -Vec3d.UnitZ,
        _ => ParseVector(s) ?? throw new ArgumentException($"'{s}' is not a direction (+X, -Y, +Z, … or x;y;z)."),
    };

    private static Vec3d? ParseVector(string s)
    {
        var parts = s.Trim('(', ')', '[', ']').Split(';', ',');
        if (parts.Length != 3) return null;
        var v = new double[3];
        for (int i = 0; i < 3; i++) if (!double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out v[i])) return null;
        var d = new Vec3d(v[0], v[1], v[2]);
        return d.LengthSquared > 1e-18 ? d.Normalized() : null;
    }
}
