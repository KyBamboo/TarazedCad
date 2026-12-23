using System.Text.Json.Serialization;
using TarazedCad.Imaging;
using TarazedCad.Mathematics;

namespace TarazedCad.Geometry;

public enum SurfaceKind { Plane, Cylinder, Cone, Sphere, Torus, BSpline, Revolution, Extrusion, Offset, Other }
public enum CurveKind { Line, Circle, Ellipse, BSpline, Polyline, Other }

/// <summary>
/// Face record of a tessellated shape. Index in <see cref="ShapeMesh.Faces"/> equals the kernel's
/// topological face index so selections map straight back to the kernel.
/// </summary>
public sealed class MeshFace
{
    public SurfaceKind Kind { get; set; } = SurfaceKind.Other;
    /// <summary>Plane: point on plane. Cylinder/cone/torus/revolution: point on axis. Sphere: centre.</summary>
    public Vec3d Origin { get; set; }
    /// <summary>Plane: outward unit normal. Axis-symmetric surfaces: axis direction.</summary>
    public Vec3d Direction { get; set; }
    public double Radius { get; set; }
    /// <summary>Per-face colour from the source file (STEP styled items), if any.</summary>
    public ColorRgba? Color { get; set; }
    public string? Name { get; set; }
}

/// <summary>Edge record of a tessellated shape (display polyline + analytic hints).</summary>
public sealed class MeshEdge
{
    public CurveKind Kind { get; set; } = CurveKind.Other;
    public List<Vec3d> Points { get; set; } = new();
    /// <summary>Adjacent faces (topological indices), -1 if unknown/boundary.</summary>
    public int FaceA { get; set; } = -1;
    public int FaceB { get; set; } = -1;
    /// <summary>Line: start point. Circle: centre.</summary>
    public Vec3d Origin { get; set; }
    /// <summary>Line: unit direction. Circle: axis.</summary>
    public Vec3d Direction { get; set; }
    public double Radius { get; set; }
    /// <summary>Seam edges of periodic surfaces are not drawn.</summary>
    public bool IsSeam { get; set; }

    /// <summary>
    /// Point halfway along the polyline by length (not the middle vertex); <c>Origin</c> if there are no points.
    /// </summary>
    public Vec3d Midpoint()
    {
        if (Points.Count == 0) return Origin;
        double total = 0;
        for (int i = 1; i < Points.Count; i++) total += Vec3d.Distance(Points[i - 1], Points[i]);
        double half = total * 0.5, acc = 0;
        for (int i = 1; i < Points.Count; i++)
        {
            var seg = Vec3d.Distance(Points[i - 1], Points[i]);
            if (acc + seg >= half && seg > 0) return Vec3d.Lerp(Points[i - 1], Points[i], (half - acc) / seg);
            acc += seg;
        }
        return Points[^1];
    }

    public double Length()
    {
        double total = 0;
        for (int i = 1; i < Points.Count; i++) total += Vec3d.Distance(Points[i - 1], Points[i]);
        return total;
    }
}

/// <summary>
/// Triangulated boundary representation used for display, picking, rendering, mesh booleans and
/// mesh export. Triangles are counter-clockwise when seen from outside (outward normals).
/// Vertices are duplicated across faces so each face can carry its own normals (sharp CAD edges).
/// </summary>
public sealed class ShapeMesh
{
    public List<Vec3d> Positions { get; set; } = new();
    /// <summary>Per-vertex normals, same count as <see cref="Positions"/>.</summary>
    public List<Vec3d> Normals { get; set; } = new();
    /// <summary>Optional per-vertex texture coordinates.</summary>
    public List<Vec2d> UVs { get; set; } = new();
    /// <summary>Optional second set of texture coordinates (glTF TEXCOORD_1), used by textures with <c>UvSet = 1</c>.</summary>
    public List<Vec2d> UVs2 { get; set; } = new();
    /// <summary>Optional per-vertex colours (linear RGBA), multiplied into the material's base colour (glTF COLOR_0).</summary>
    public List<Imaging.ColorRgba> Colors { get; set; } = new();
    /// <summary>Triangle vertex indices, three per triangle.</summary>
    public List<int> Indices { get; set; } = new();
    /// <summary>Per-triangle face index into <see cref="Faces"/> (-1 if none).</summary>
    public List<int> TriangleFace { get; set; } = new();
    public List<MeshFace> Faces { get; set; } = new();
    public List<MeshEdge> Edges { get; set; } = new();

    [JsonIgnore] public int TriangleCount => Indices.Count / 3;
    [JsonIgnore] public int VertexCount => Positions.Count;
    [JsonIgnore] public bool IsEmpty => Indices.Count == 0;

    public int AddVertex(Vec3d p, Vec3d n)
    {
        Positions.Add(p); Normals.Add(n);
        return Positions.Count - 1;
    }

    public void AddTriangle(int a, int b, int c, int face = -1)
    {
        Indices.Add(a); Indices.Add(b); Indices.Add(c);
        TriangleFace.Add(face);
    }

    public (Vec3d A, Vec3d B, Vec3d C) Triangle(int t) => (Positions[Indices[3 * t]], Positions[Indices[3 * t + 1]], Positions[Indices[3 * t + 2]]);

    public Box3d Bounds()
    {
        var b = Box3d.Empty;
        foreach (var p in Positions) b.Add(p);
        foreach (var e in Edges) foreach (var p in e.Points) b.Add(p);
        return b;
    }

    public ShapeMesh Clone() => new()
    {
        Positions = new(Positions), Normals = new(Normals), UVs = new(UVs), UVs2 = new(UVs2), Colors = new(Colors), Indices = new(Indices), TriangleFace = new(TriangleFace),
        Faces = Faces.Select(f => new MeshFace { Kind = f.Kind, Origin = f.Origin, Direction = f.Direction, Radius = f.Radius, Color = f.Color, Name = f.Name }).ToList(),
        Edges = Edges.Select(e => new MeshEdge { Kind = e.Kind, Points = new(e.Points), FaceA = e.FaceA, FaceB = e.FaceB, Origin = e.Origin, Direction = e.Direction, Radius = e.Radius, IsSeam = e.IsSeam }).ToList(),
    };

    /// <summary>Returns a transformed copy. Mirroring transforms flip triangle winding to keep normals outward.</summary>
    public ShapeMesh Transformed(Mat4d m)
    {
        var r = Clone();
        // A mirror turns CCW triangles into CW ones; swapping two indices per triangle restores CCW-from-outside.
        bool flip = m.IsMirroring;
        for (int i = 0; i < r.Positions.Count; i++) r.Positions[i] = m.TransformPoint(r.Positions[i]);
        for (int i = 0; i < r.Normals.Count; i++) r.Normals[i] = m.TransformNormal(r.Normals[i]);
        if (flip)
            for (int t = 0; t < r.Indices.Count; t += 3) (r.Indices[t + 1], r.Indices[t + 2]) = (r.Indices[t + 2], r.Indices[t + 1]);
        foreach (var f in r.Faces)
        {
            f.Origin = m.TransformPoint(f.Origin);
            // A plane's Direction is a normal (needs the inverse-transpose); an axis is an ordinary direction.
            f.Direction = f.Kind == SurfaceKind.Plane ? m.TransformNormal(f.Direction) : m.TransformVector(f.Direction).Normalized();
        }
        foreach (var e in r.Edges)
        {
            for (int i = 0; i < e.Points.Count; i++) e.Points[i] = m.TransformPoint(e.Points[i]);
            e.Origin = m.TransformPoint(e.Origin);
            e.Direction = m.TransformVector(e.Direction).Normalized();
        }
        return r;
    }

    /// <summary>Appends another mesh, offsetting its face and edge indices.</summary>
    public void Append(ShapeMesh o)
    {
        int vBase = Positions.Count, fBase = Faces.Count;
        Positions.AddRange(o.Positions);
        Normals.AddRange(o.Normals);
        // Optional per-vertex channels survive only if both meshes have them; otherwise they are dropped so their
        // counts never disagree with Positions.
        if (UVs.Count == vBase && o.UVs.Count == o.Positions.Count) UVs.AddRange(o.UVs);
        else UVs.Clear();
        if (Colors.Count == vBase && o.Colors.Count == o.Positions.Count) Colors.AddRange(o.Colors);
        else Colors.Clear();
        if (UVs2.Count == vBase && o.UVs2.Count == o.Positions.Count) UVs2.AddRange(o.UVs2);
        else UVs2.Clear();
        foreach (var i in o.Indices) Indices.Add(i + vBase);
        foreach (var f in o.TriangleFace) TriangleFace.Add(f < 0 ? -1 : f + fBase);
        Faces.AddRange(o.Clone().Faces);
        foreach (var e in o.Clone().Edges)
        {
            if (e.FaceA >= 0) e.FaceA += fBase;
            if (e.FaceB >= 0) e.FaceB += fBase;
            Edges.Add(e);
        }
    }

    /// <summary>Signed volume (divergence theorem). Positive for a closed outward-oriented mesh.</summary>
    public double Volume()
    {
        double v = 0;
        // Each triangle and the world origin form a tetrahedron of signed volume a·(b×c)/6. Parts outside the solid
        // cancel between front and back faces, so any origin works. Units are mm³.
        for (int t = 0; t < TriangleCount; t++)
        {
            var (a, b, c) = Triangle(t);
            v += Vec3d.Dot(a, Vec3d.Cross(b, c));
        }
        return v / 6.0;
    }

    public double SurfaceArea()
    {
        double s = 0;
        for (int t = 0; t < TriangleCount; t++) { var (a, b, c) = Triangle(t); s += Vec3d.Cross(b - a, c - a).Length * 0.5; }
        return s;
    }

    /// <summary>
    /// How far a point is from a face: the least distance to the face's triangles (so a point on a hole's axis is
    /// one radius from the hole's wall). Used to pick "the face nearest this point" in scripts.
    /// </summary>
    public double DistanceToFace(int face, Vec3d p)
    {
        double best = double.MaxValue;
        for (int t = 0; t < TriangleCount; t++)
        {
            if (TriangleFace[t] != face) continue;
            var (a, b, c) = Triangle(t);
            best = Math.Min(best, Vec3d.Distance(p, ProximitySet.OnTriangle(p, a, b, c)));
        }
        return best;
    }

    /// <summary>Area-weighted centroid of a topological face.</summary>
    public Vec3d FaceCentroid(int face)
    {
        Vec3d sum = Vec3d.Zero; double area = 0;
        for (int t = 0; t < TriangleCount; t++)
        {
            if (TriangleFace[t] != face) continue;
            var (a, b, c) = Triangle(t);
            var ar = Vec3d.Cross(b - a, c - a).Length * 0.5;
            sum += (a + b + c) / 3.0 * ar; area += ar;
        }
        return area > 0 ? sum / area : Faces[face].Origin;
    }

    /// <summary>Area-weighted average normal of a topological face.</summary>
    public Vec3d FaceNormal(int face)
    {
        Vec3d sum = Vec3d.Zero;
        for (int t = 0; t < TriangleCount; t++)
        {
            if (TriangleFace[t] != face) continue;
            var (a, b, c) = Triangle(t);
            // The un-normalised cross product has length 2 × triangle area, so summing it weights by area.
            sum += Vec3d.Cross(b - a, c - a);
        }
        return sum.Normalized();
    }

    public double FaceArea(int face)
    {
        double area = 0;
        for (int t = 0; t < TriangleCount; t++)
        {
            if (TriangleFace[t] != face) continue;
            var (a, b, c) = Triangle(t);
            area += Vec3d.Cross(b - a, c - a).Length * 0.5;
        }
        return area;
    }

    /// <summary>
    /// Recomputes flat per-face vertex normals (splits shared vertices: three of its own per triangle). The optional
    /// per-vertex channels (UVs, UVs2, Colors) are split along with the positions when they have a value for every
    /// vertex, and dropped when they do not, so each one keeps the count of <see cref="Positions"/> or stays empty.
    /// </summary>
    public void ComputeFlatNormals()
    {
        int vc = Positions.Count, corners = Indices.Count;
        bool uv = UVs.Count == vc, uv2 = UVs2.Count == vc, col = Colors.Count == vc;
        var np = new List<Vec3d>(corners); var nn = new List<Vec3d>(corners); var ni = new List<int>(corners);
        var nuv = new List<Vec2d>(uv ? corners : 0); var nuv2 = new List<Vec2d>(uv2 ? corners : 0);
        var ncol = new List<Imaging.ColorRgba>(col ? corners : 0);
        for (int t = 0; t < TriangleCount; t++)
        {
            var (a, b, c) = Triangle(t);
            var n = Vec3d.Cross(b - a, c - a).Normalized();
            for (int k = 0; k < 3; k++)
            {
                int v = Indices[3 * t + k];
                ni.Add(np.Count); np.Add(Positions[v]); nn.Add(n);
                if (uv) nuv.Add(UVs[v]);
                if (uv2) nuv2.Add(UVs2[v]);
                if (col) ncol.Add(Colors[v]);
            }
        }
        Positions = np; Normals = nn; Indices = ni;
        UVs = uv ? nuv : new(); UVs2 = uv2 ? nuv2 : new(); Colors = col ? ncol : new();
    }

    /// <summary>
    /// Ray pick against triangles. Returns nearest hit distance and triangle index (its face is
    /// <c>TriangleFace[triangle]</c>), or false. Tests every triangle; no acceleration structure.
    /// </summary>
    public bool Raycast(Ray3d ray, out double t, out int triangle)
    {
        t = double.MaxValue; triangle = -1;
        for (int i = 0; i < TriangleCount; i++)
        {
            var (a, b, c) = Triangle(i);
            if (ray.IntersectTriangle(a, b, c, out var tt, out _, out _) && tt < t) { t = tt; triangle = i; }
        }
        return triangle >= 0;
    }

    /// <summary>Simple sanity validation used by tests and kernels.</summary>
    public IEnumerable<string> Validate()
    {
        if (Normals.Count != Positions.Count) yield return $"normals {Normals.Count} != positions {Positions.Count}";
        if (Indices.Count % 3 != 0) yield return "index count not a multiple of 3";
        if (TriangleFace.Count != TriangleCount) yield return $"triangleFace {TriangleFace.Count} != triangles {TriangleCount}";
        foreach (var i in Indices) if (i < 0 || i >= Positions.Count) { yield return $"index {i} out of range"; break; }
        foreach (var f in TriangleFace) if (f >= Faces.Count) { yield return $"face index {f} out of range"; break; }
        foreach (var p in Positions) if (double.IsNaN(p.X) || double.IsNaN(p.Y) || double.IsNaN(p.Z)) { yield return "NaN position"; break; }
    }
}

public enum TopoKind { Face, Edge, Vertex }

/// <summary>
/// Reference to a sub-shape of a body (a face or an edge). Features store these to pick inputs such
/// as fillet edges or shell faces. <see cref="Index"/> is the topological index at the time of picking;
/// <see cref="Hint"/> (centroid/midpoint) and <see cref="HintDir"/> (normal/tangent) let
/// <see cref="TopoResolver"/> re-find the entity after an upstream edit renumbers topology.
/// </summary>
public readonly record struct TopoRef(TopoKind Kind, int Index, Vec3d Hint, Vec3d HintDir)
{
    /// <summary>
    /// The face's or edge's name when it was picked (v194): made from how the body came to be (which feature made the
    /// face and from what: the sketch line an extrude's side came from, the edge a round replaced), so it is found again
    /// by name however the body's faces and edges were numbered after a change further back (Core: TopoNames). Null
    /// for picks without one (designs saved before, bodies whose faces have no names).
    /// </summary>
    public string? Name { get; init; }

    public static TopoRef Face(ShapeMesh m, int face) => new(TopoKind.Face, face, m.FaceCentroid(face), m.FaceNormal(face));
    public static TopoRef Edge(ShapeMesh m, int edge)
    {
        var e = m.Edges[edge];
        var dir = e.Kind == CurveKind.Line ? e.Direction : e.Points.Count > 1 ? (e.Points[^1] - e.Points[0]).Normalized() : e.Direction;
        return new(TopoKind.Edge, edge, e.Midpoint(), dir);
    }
}

/// <summary>Re-resolves <see cref="TopoRef"/>s against a (possibly re-numbered) tessellation.</summary>
public static class TopoResolver
{
    /// <summary>
    /// Whether the stored index still names the face or edge picked: its centroid (and normal) or midpoint is still
    /// where the pick was, to within <paramref name="tol"/> of the model's size.
    /// </summary>
    public static bool Holds(ShapeMesh mesh, TopoRef r, double tol = 1e-3)
    {
        var scale = Math.Max(1.0, mesh.Bounds().Diagonal);
        if (r.Kind == TopoKind.Face)
            return r.Index >= 0 && r.Index < mesh.Faces.Count && Vec3d.Distance(mesh.FaceCentroid(r.Index), r.Hint) <= tol * scale
                && (r.HintDir.IsZero() || Vec3d.Dot(mesh.FaceNormal(r.Index), r.HintDir) > 0.999);
        if (r.Kind == TopoKind.Edge)
            return r.Index >= 0 && r.Index < mesh.Edges.Count && Vec3d.Distance(mesh.Edges[r.Index].Midpoint(), r.Hint) <= tol * scale;
        return false;
    }

    /// <summary>
    /// The face or edge still where the pick was (its centroid or midpoint within <paramref name="tol"/> of the model's
    /// size of the stored point, a face facing the same way, an edge along the same line), whatever its index now; -1
    /// when none is. Seams are skipped.
    /// </summary>
    public static int At(ShapeMesh mesh, TopoRef r, double tol = 1e-3)
    {
        if (Holds(mesh, r, tol)) return r.Index;
        var near = tol * Math.Max(1.0, mesh.Bounds().Diagonal);
        int best = -1; double bd = double.MaxValue;
        if (r.Kind == TopoKind.Face)
            for (int f = 0; f < mesh.Faces.Count; f++)
            {
                double d = Vec3d.Distance(mesh.FaceCentroid(f), r.Hint);
                if (d <= near && d < bd && (r.HintDir.IsZero() || Vec3d.Dot(mesh.FaceNormal(f), r.HintDir) > 0.999)) { bd = d; best = f; }
            }
        else if (r.Kind == TopoKind.Edge)
            for (int e = 0; e < mesh.Edges.Count; e++)
            {
                var ed = mesh.Edges[e];
                if (ed.IsSeam) continue;
                double d = Vec3d.Distance(ed.Midpoint(), r.Hint);
                var dir = ed.Kind == CurveKind.Line ? ed.Direction : ed.Points.Count > 1 ? (ed.Points[^1] - ed.Points[0]).Normalized() : ed.Direction;
                if (d <= near && d < bd && (r.HintDir.IsZero() || dir.IsZero() || Math.Abs(Vec3d.Dot(dir, r.HintDir)) > 0.999)) { bd = d; best = e; }
            }
        return best;
    }

    /// <summary>Returns the index of the best match, or -1 if nothing is within tolerance.</summary>
    public static int Resolve(ShapeMesh mesh, TopoRef r, double tol = 1e-3)
    {
        // Distances are measured as fractions of the model's size so the thresholds work for any part scale.
        // tol = 1e-3 means the old index is trusted if its hint point moved less than 0.1 % of the diagonal.
        var scale = Math.Max(1.0, mesh.Bounds().Diagonal);
        // Lower is better: relative distance to the hint, plus up to 0.05 for a direction mismatch (sign ignored).
        double Score(Vec3d p, Vec3d d)
        {
            var dist = Vec3d.Distance(p, r.Hint) / scale;
            var dirPenalty = r.HintDir.IsZero() || d.IsZero() ? 0 : (1 - Math.Abs(Vec3d.Dot(d, r.HintDir)));
            return dist + 0.05 * dirPenalty;
        }
        if (r.Kind == TopoKind.Face)
        {
            if (Holds(mesh, r, tol)) return r.Index;
            // Otherwise search all faces, skipping any whose normal is more than 60° from the remembered one;
            // a best score of 0.25 or more (a quarter of the model size away) counts as lost.
            int best = -1; double bs = double.MaxValue;
            for (int f = 0; f < mesh.Faces.Count; f++)
            {
                var n = mesh.FaceNormal(f);
                if (!r.HintDir.IsZero() && Vec3d.Dot(n, r.HintDir) < 0.5) continue;
                var s = Score(mesh.FaceCentroid(f), n);
                if (s < bs) { bs = s; best = f; }
            }
            return bs < 0.25 ? best : -1;
        }
        if (r.Kind == TopoKind.Edge)
        {
            if (Holds(mesh, r, tol)) return r.Index;
            int best = -1; double bs = double.MaxValue;
            for (int e = 0; e < mesh.Edges.Count; e++)
            {
                var ed = mesh.Edges[e];
                if (ed.IsSeam) continue;
                var dir = ed.Kind == CurveKind.Line ? ed.Direction : ed.Points.Count > 1 ? (ed.Points[^1] - ed.Points[0]).Normalized() : ed.Direction;
                var s = Score(ed.Midpoint(), dir);
                if (s < bs) { bs = s; best = e; }
            }
            return bs < 0.25 ? best : -1;
        }
        return -1;
    }
}
