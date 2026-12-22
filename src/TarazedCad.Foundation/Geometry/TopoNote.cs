using TarazedCad.Mathematics;

namespace TarazedCad.Geometry;

/// <summary>
/// Which flat face, or which edge, of a body a pick was (v193): its place among the body's faces rather than where it
/// stood, so it is found again however far the body is moved or resized (a <see cref="TopoRef"/>'s point is where the
/// pick was, and a move of more than a quarter of the body's size, or one that brings a neighbour nearer that point,
/// loses it or takes the neighbour).
/// <para>
/// A flat face is noted by its normal and by the level of its plane among the planes of the body's flat faces with that
/// normal, counted from the outermost (the top face of a block: the highest of the faces facing up). An edge is noted by
/// the flat face it bounds (as a face), what is on its other side (a flat face as a face, or the kind and axis of a
/// curved one), its kind and, if straight, its direction; and by its place among the body's edges that share all that,
/// ordered across the face (straight edges by their offset across their line, then along it; round ones by their
/// centre, then the larger first).
/// </para>
/// <para>
/// A note fits a body only while the body has as many such levels (and as many such edges) as when it was taken: once
/// faces or edges come or go, which one it was is no longer certain, and the pick is found as before, by where it was.
/// Nothing is noted for a curved face, or for an edge with no flat face beside it.
/// </para>
/// <para>
/// The note also keeps the body's box when it was taken. Where the pick would be now (each coordinate of its point
/// kept at its distance from the side of the box it was nearer) checks what the note names: if another face or edge of
/// the same sort is much nearer that place than the one the note names, the faces changed order (a post cut down below
/// the block's top it stood above: the block's top is now the uppermost) and the pick is found as before, by where it
/// was.
/// </para>
/// <para>
/// A body moved as a whole (a Move or Copy, Align, Scale, a pattern or mirror copy) is noted in its own frame, as it was
/// made (<see cref="Placed"/>), so a Move before the pick that later turns it another way, or one put in before it
/// afterwards, does not change which face or edge the note names; the picked point and the face's plane are carried
/// along with the body by the motion it had since.
/// </para>
/// </summary>
public sealed record TopoNote
{
    public TopoKind Kind { get; init; }
    /// <summary>The flat face's outward normal (for an edge, that of the flat face it bounds).</summary>
    public Vec3d Normal { get; init; }
    /// <summary>The level of its plane among the planes of the body's flat faces facing <see cref="Normal"/>, the outermost 0.</summary>
    public int Level { get; init; }
    /// <summary>How many such levels the body had.</summary>
    public int Levels { get; init; }
    /// <summary>Edge: its kind.</summary>
    public CurveKind Curve { get; init; }
    /// <summary>Edge, straight: its direction (either way along it).</summary>
    public Vec3d Along { get; init; }
    /// <summary>Edge: the kind of the face on its other side.</summary>
    public SurfaceKind OtherKind { get; init; }
    /// <summary>Edge: the other face's normal if flat, else its axis (zero if it has none).</summary>
    public Vec3d OtherDir { get; init; }
    /// <summary>Edge, other face flat: its level among the body's flat faces facing <see cref="OtherDir"/>.</summary>
    public int OtherLevel { get; init; }
    public int OtherLevels { get; init; }
    /// <summary>Edge: its place among the body's edges that match all the above, and how many there were.</summary>
    public int Rank { get; init; }
    public int Count { get; init; }
    /// <summary>The body's box when the note was taken.</summary>
    public Vec3d Min { get; init; }
    public Vec3d Max { get; init; }
    /// <summary>
    /// How the body had been moved as a whole when the note was taken (<c>EvalBody.Placed</c>). When set, the
    /// directions, levels and box above are in the body's own frame (as made, before it was moved); when null (notes
    /// taken before v193 kept it), they are where the body stood.
    /// </summary>
    public Mat4d? Placed { get; init; }

    /// <summary>
    /// The note for flat face <paramref name="face"/> of a body; null for a face that is not flat. With
    /// <paramref name="placed"/>, how the body has been moved as a whole, it is noted in the body's own frame.
    /// </summary>
    public static TopoNote? OfFace(ShapeMesh mesh, int face, Mat4d? placed = null)
    {
        if ((uint)face >= (uint)mesh.Faces.Count || mesh.Faces[face].Kind != SurfaceKind.Plane) return null;
        mesh = Own(mesh, placed);
        var t = new Table(mesh);
        var n = t.Normal[face];
        var levels = t.Levels(n);
        int level = t.LevelOf(levels, face);
        var box = mesh.Bounds();
        return level < 0 ? null : new TopoNote { Kind = TopoKind.Face, Normal = n, Level = level, Levels = levels.Count, Min = box.Min, Max = box.Max, Placed = placed };
    }

    /// <summary>
    /// The note for edge <paramref name="edge"/> of a body; null for a seam, an edge without two faces, or one with no
    /// flat face beside it. With <paramref name="placed"/>, it is noted in the body's own frame (see <see cref="OfFace"/>).
    /// </summary>
    public static TopoNote? OfEdge(ShapeMesh mesh, int edge, Mat4d? placed = null)
    {
        if ((uint)edge >= (uint)mesh.Edges.Count) return null;
        mesh = Own(mesh, placed);
        var ed = mesh.Edges[edge];
        if (ed.IsSeam || ed.FaceA < 0 || ed.FaceB < 0) return null;
        int on = mesh.Faces[ed.FaceA].Kind == SurfaceKind.Plane ? ed.FaceA : mesh.Faces[ed.FaceB].Kind == SurfaceKind.Plane ? ed.FaceB : -1;
        if (on < 0) return null;
        int other = on == ed.FaceA ? ed.FaceB : ed.FaceA;
        var t = new Table(mesh);
        var n = t.Normal[on];
        var levels = t.Levels(n);
        int level = t.LevelOf(levels, on);
        if (level < 0) return null;
        var of = mesh.Faces[other];
        bool flat = of.Kind == SurfaceKind.Plane;
        var od = t.Normal[other];
        int otherLevel = -1, otherLevels = 0;
        if (flat)
        {
            var ol = t.Levels(od);
            otherLevel = t.LevelOf(ol, other);
            otherLevels = ol.Count;
            if (otherLevel < 0) return null;
        }
        var note = new TopoNote
        {
            Kind = TopoKind.Edge, Normal = n, Level = level, Levels = levels.Count, Curve = ed.Kind,
            Along = ed.Kind == CurveKind.Line ? Canonical(Dir(ed)) : Vec3d.Zero,
            OtherKind = of.Kind, OtherDir = od, OtherLevel = otherLevel, OtherLevels = otherLevels,
            Min = mesh.Bounds().Min, Max = mesh.Bounds().Max, Placed = placed,
        };
        var list = t.Matching(note);
        int rank = list?.IndexOf(edge) ?? -1;
        return rank < 0 ? null : note with { Rank = rank, Count = list!.Count };
    }

    /// <summary>
    /// The face or edge of a body this note names, or null when the note does not fit the body (its faces or edges
    /// came or went since it was taken) or another of the same sort is much nearer where the pick would now be
    /// (<paramref name="picked"/>, the point the pick was at, carried along with the body's box). Of several faces in
    /// the noted plane, the one nearest that place is taken; they are the same plane. For a note in the body's own
    /// frame, <paramref name="placed"/> is how the body has now been moved as a whole, and <paramref name="picked"/> is
    /// to be carried along with it by how it moved since the note (<see cref="Since"/>, <see cref="Moved"/>).
    /// </summary>
    public int? Find(ShapeMesh mesh, Vec3d picked, Mat4d? placed = null)
    {
        if (Placed != null && placed is { } own && !own.IsIdentity)
        {
            // In the body's own frame: the body as made (indices are kept), and the point where the pick was on it.
            mesh = Own(mesh, own);
            picked = own.Inverse().TransformPoint(picked);
        }
        var t = new Table(mesh);
        var now = mesh.Bounds();
        var at = new Vec3d(Carry(picked.X, Min.X, Max.X, now.Min.X, now.Max.X), Carry(picked.Y, Min.Y, Max.Y, now.Min.Y, now.Max.Y), Carry(picked.Z, Min.Z, Max.Z, now.Min.Z, now.Max.Z));
        int found = -1;
        if (Kind == TopoKind.Face)
        {
            var levels = t.Levels(Normal);
            if (levels.Count != Levels || Level < 0 || Level >= Levels) return null;
            double bd = double.MaxValue;
            for (int f = 0; f < mesh.Faces.Count; f++)
            {
                if (!t.Facing(f, Normal) || t.LevelOf(levels, f) != Level) continue;
                double d = Vec3d.Distance(t.Centroid[f], at);
                if (d < bd) { bd = d; found = f; }
            }
        }
        else if (Kind == TopoKind.Edge)
        {
            var list = t.Matching(this);
            if (list != null && list.Count == Count && Rank >= 0 && Rank < Count) found = list[Rank];
        }
        return found >= 0 && !Overtaken(mesh, t, found, at) ? found : null;
    }

    /// <summary>
    /// How the body has been moved as a whole since a note in its own frame was taken, given how it has been moved now;
    /// null when it has not (or the note is not in the body's own frame).
    /// </summary>
    public Mat4d? Since(Mat4d placed)
    {
        if (Placed is not { } then) return null;
        var since = then.IsIdentity ? placed : placed * then.Inverse();
        return since.ApproxEquals(Mat4d.Identity, 1e-9) ? null : since;
    }

    /// <summary>A pick carried along with a body moved by <paramref name="m"/>: its point, and its normal or direction.</summary>
    public static TopoRef Moved(TopoRef r, Mat4d m) => r with
    {
        Hint = m.TransformPoint(r.Hint),
        HintDir = r.HintDir.IsZero() ? r.HintDir : r.Kind == TopoKind.Face ? m.TransformNormal(r.HintDir) : m.TransformVector(r.HintDir).Normalized(),
    };

    /// <summary>The body in its own frame: its triangles, faces and edges moved back by <paramref name="placed"/> (indices kept).</summary>
    private static ShapeMesh Own(ShapeMesh mesh, Mat4d? placed) => placed is { } p && !p.IsIdentity ? mesh.Transformed(p.Inverse()) : mesh;

    /// <summary>A coordinate kept at its distance from the side of the box (lo..hi, now lo2..hi2) it was nearer.</summary>
    private static double Carry(double x, double lo, double hi, double lo2, double hi2) => x - lo <= hi - x ? lo2 + (x - lo) : hi2 - (hi - x);

    /// <summary>
    /// Whether another face facing within 60° of the noted one, or another edge of the same kind (straight edges along
    /// the noted direction), lies less than half as far from <paramref name="at"/> as the one found.
    /// </summary>
    private bool Overtaken(ShapeMesh mesh, Table t, int found, Vec3d at)
    {
        if (Kind == TopoKind.Face)
        {
            double mine = Vec3d.Distance(t.Centroid[found], at);
            for (int f = 0; f < mesh.Faces.Count; f++)
                if (f != found && mesh.Faces[f].Kind == SurfaceKind.Plane && Vec3d.Dot(t.Normal[f], Normal) >= 0.5 && Vec3d.Distance(t.Centroid[f], at) < 0.5 * mine) return true;
            return false;
        }
        double own = Vec3d.Distance(mesh.Edges[found].Midpoint(), at);
        for (int i = 0; i < mesh.Edges.Count; i++)
        {
            var e = mesh.Edges[i];
            if (i == found || e.IsSeam || e.Kind != Curve || (e.Kind == CurveKind.Line && !Parallel(Dir(e), Along))) continue;
            if (Vec3d.Distance(e.Midpoint(), at) < 0.5 * own) return true;
        }
        return false;
    }

    private static Vec3d Dir(MeshEdge e) => e.Kind == CurveKind.Line && !e.Direction.IsZero() ? e.Direction.Normalized()
        : e.Points.Count > 1 ? (e.Points[^1] - e.Points[0]).Normalized() : e.Direction;

    /// <summary>A direction made to point one fixed way of the two along its line (its largest component positive).</summary>
    private static Vec3d Canonical(Vec3d d)
    {
        double ax = Math.Abs(d.X), ay = Math.Abs(d.Y), az = Math.Abs(d.Z);
        double big = ax >= ay && ax >= az ? d.X : ay >= az ? d.Y : d.Z;
        return big < 0 ? d * -1 : d;
    }

    private static bool Parallel(Vec3d a, Vec3d b) => Math.Abs(Vec3d.Dot(a, b)) >= 1 - 1e-8;

    /// <summary>The body's faces' normals (or axes) and a point of each, read once from its triangles.</summary>
    private sealed class Table
    {
        private readonly ShapeMesh _m;
        public readonly Vec3d[] Normal, Point, Centroid;
        private readonly double _tol;

        public Table(ShapeMesh m)
        {
            _m = m;
            int n = m.Faces.Count;
            Normal = new Vec3d[n]; Point = new Vec3d[n]; Centroid = new Vec3d[n];
            var sum = new Vec3d[n]; var seen = new bool[n]; var area = new double[n];
            for (int t = 0; t < m.TriangleCount; t++)
            {
                int f = m.TriangleFace[t];
                if ((uint)f >= (uint)n) continue;
                var (a, b, c) = m.Triangle(t);
                var cr = Vec3d.Cross(b - a, c - a);
                sum[f] += cr;
                double ar = cr.Length * 0.5;
                Centroid[f] += (a + b + c) / 3.0 * ar; area[f] += ar;
                if (!seen[f]) { seen[f] = true; Point[f] = (a + b + c) / 3.0; }
            }
            for (int f = 0; f < n; f++)
            {
                var mf = m.Faces[f];
                // A flat face's exact normal when the kernel gave one (as the sketch plane takes it), else its triangles'.
                Normal[f] = !mf.Direction.IsZero() ? mf.Direction.Normalized() : sum[f].Normalized();
                if (!seen[f]) Point[f] = mf.Origin;
                Centroid[f] = area[f] > 0 ? Centroid[f] / area[f] : Point[f];
            }
            _tol = 1e-6 * Math.Max(1.0, m.Bounds().Diagonal);
        }

        public bool Facing(int f, Vec3d n) => _m.Faces[f].Kind == SurfaceKind.Plane && Vec3d.Dot(Normal[f], n) >= 1 - 1e-8;

        /// <summary>The distinct plane levels of the flat faces facing <paramref name="n"/>, outermost first.</summary>
        public List<double> Levels(Vec3d n)
        {
            var all = new List<double>();
            for (int f = 0; f < _m.Faces.Count; f++)
                if (Facing(f, n)) all.Add(Vec3d.Dot(Point[f], n));
            all.Sort((a, b) => b.CompareTo(a));
            var levels = new List<double>();
            foreach (var d in all)
                if (levels.Count == 0 || levels[^1] - d > _tol) levels.Add(d);
            return levels;
        }

        public int LevelOf(List<double> levels, int f)
        {
            var n = Normal[f];
            double d = Vec3d.Dot(Point[f], n);
            for (int i = 0; i < levels.Count; i++)
                if (Math.Abs(levels[i] - d) <= _tol) return i;
            return -1;
        }

        /// <summary>
        /// The edges matching a note (all but its rank), in order across the noted face; null when the body has not
        /// the noted number of levels on either side.
        /// </summary>
        public List<int>? Matching(TopoNote note)
        {
            var levels = Levels(note.Normal);
            if (levels.Count != note.Levels) return null;
            List<double>? otherLevels = null;
            if (note.OtherKind == SurfaceKind.Plane)
            {
                otherLevels = Levels(note.OtherDir);
                if (otherLevels.Count != note.OtherLevels) return null;
            }
            bool On(int f) => Facing(f, note.Normal) && LevelOf(levels, f) == note.Level;
            bool Other(int f)
            {
                var mf = _m.Faces[f];
                if (mf.Kind != note.OtherKind) return false;
                if (otherLevels != null) return Facing(f, note.OtherDir) && LevelOf(otherLevels, f) == note.OtherLevel;
                return note.OtherDir.IsZero() || Normal[f].IsZero() || Parallel(Normal[f], note.OtherDir);
            }
            var found = new List<int>();
            for (int i = 0; i < _m.Edges.Count; i++)
            {
                var e = _m.Edges[i];
                if (e.IsSeam || e.FaceA < 0 || e.FaceB < 0 || e.Kind != note.Curve) continue;
                if (e.Kind == CurveKind.Line && !Parallel(Dir(e), note.Along)) continue;
                if ((On(e.FaceA) && Other(e.FaceB)) || (On(e.FaceB) && Other(e.FaceA))) found.Add(i);
            }
            // Across the noted face: u, v in its plane; a straight edge by its offset across its line, then along it.
            var frame = Frame3d.FromNormal(Vec3d.Zero, note.Normal);
            Vec3d u = frame.XDir, v = frame.YDir;
            double[] Key(int i)
            {
                var e = _m.Edges[i];
                var mid = e.Midpoint();
                if (e.Kind == CurveKind.Line)
                {
                    var across = Vec3d.Cross(note.Normal, note.Along);
                    return new[] { Vec3d.Dot(mid, across), Vec3d.Dot(mid, note.Along) };
                }
                if (e.Kind == CurveKind.Circle)
                    return new[] { Vec3d.Dot(e.Origin, u), Vec3d.Dot(e.Origin, v), -e.Radius, Vec3d.Dot(mid, u), Vec3d.Dot(mid, v) };
                return new[] { Vec3d.Dot(mid, u), Vec3d.Dot(mid, v), Vec3d.Dot(mid, note.Normal) };
            }
            var keys = found.ToDictionary(i => i, Key);
            int Compare(int a, int b)
            {
                double[] ka = keys[a], kb = keys[b];
                for (int k = 0; k < ka.Length; k++)
                    if (Math.Abs(ka[k] - kb[k]) > _tol) return ka[k].CompareTo(kb[k]);
                return a.CompareTo(b);
            }
            found.Sort(Compare);
            return found;
        }
    }
}
