using System.Globalization;
using TarazedCad.Core.Assemble;
using TarazedCad.Core.Eval;
using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace TarazedCad.Core.Features;

/// <summary>What a row of a Move's Align list lines up.</summary>
public enum AlignKind
{
    /// <summary>A flat face of the moving body lies against a flat face that stays (or flush with it: Flip).</summary>
    FaceToFace,
    /// <summary>The axis of a hole, round face, round edge or straight edge lines up with another's.</summary>
    HoleToHole,
    /// <summary>A point of the moving body (a corner, a centre) goes onto a point that stays.</summary>
    PointToPoint,
}

/// <summary>Where on a straight edge a point is taken: its middle or one of its ends.</summary>
public enum AlignAt { Middle, Start, End }

/// <summary>
/// One pick of an Align row: a face or an edge of a body. Picked in the view it is kept like any other reference to
/// a face or an edge (<see cref="Topo"/>: its number and where it was, found again when the model changes). Written
/// by a script it is kept as the words that find it (<see cref="Spec"/>: "+Z", "hole near 10,10,0") and looked for
/// again every time the model is worked out.
/// </summary>
public sealed class AlignPick
{
    /// <summary>The body's key (a pick in the view) or its name (a script).</summary>
    public string Body { get; set; } = "";
    public TopoRef? Topo { get; set; }
    public string? Spec { get; set; }
    public AlignAt At { get; set; }
}

/// <summary>One row of a Move's Align list: two picks, the first on the bodies being moved, the second on what stays.</summary>
public sealed class MoveAlign
{
    public AlignKind Kind { get; set; }
    public AlignPick? Moving { get; set; }
    public AlignPick? Fixed { get; set; }
    /// <summary>Face to Face: flush (facing the same way) instead of against. Hole to Hole: the other way round on the axis.</summary>
    public bool Flip { get; set; }
    /// <summary>Face to Face: the gap between the two faces (mm), measured out from the face that stays.</summary>
    public double Offset { get; set; }

    public static string Label(AlignKind k) => k switch { AlignKind.FaceToFace => "Face to Face", AlignKind.HoleToHole => "Hole to Hole", _ => "Point to Point" };
}

/// <summary>How a row came out the last time the Move was worked out.</summary>
/// <param name="Met">The row holds.</param>
/// <param name="Lost">A pick of the row can no longer be found (the feature fails, as with any lost reference).</param>
public sealed record AlignRowState(bool Met, string? Message = null, bool Lost = false);

/// <summary>
/// What the bodies of a Move can still do once its Align rows hold: the directions they can slide in (none, one, two
/// spanning a plane, or all three) and whether they can turn (not at all, about one axis, or freely).
/// </summary>
public sealed record MoveFreedom(IReadOnlyList<Vec3d> Slide, int Turns, Vec3d TurnAxis)
{
    public static readonly MoveFreedom All = new(new[] { Vec3d.UnitX, Vec3d.UnitY, Vec3d.UnitZ }, 3, Vec3d.UnitZ);
    public bool IsAll => Slide.Count == 3 && Turns == 3;
}

/// <summary>A Move as last worked out: for the handles in the view and the rows of the dialog.</summary>
/// <param name="Transform">The whole move (world).</param>
/// <param name="Rows">The move the Align rows alone give, from where the bodies were (the typed and dragged values are added after it).</param>
/// <param name="Pivot">The origin the handles sit at and the angles turn about, before the move (world).</param>
public sealed record MoveSolved(Mat4d Transform, Mat4d Rows, Vec3d Pivot, IReadOnlyList<AlignRowState> States, MoveFreedom Freedom);

/// <summary>The shape a pick stands for in a row: a plane, a line or a point (world coordinates).</summary>
public enum AlignShape { Plane, Axis, Point }
public readonly record struct AlignElem(AlignShape Shape, Vec3d Point, Vec3d Dir);

/// <summary>A row with both picks found: what the solver works from.</summary>
public sealed record AlignRow(AlignShape Mode, AlignElem Moving, AlignElem Fixed, bool Flip, double Offset);

/// <summary>Finds the plane, line or point a pick of an Align row stands for on the model as it is now.</summary>
public static class AlignGeometry
{
    /// <summary>The body a pick names: by key, else by name.</summary>
    public static EvalBody? BodyOf(EvalContext ctx, AlignPick pick) =>
        ctx.State.Body(pick.Body) ?? ctx.State.Bodies.FirstOrDefault(b => string.Equals(ctx.BodyName(b), pick.Body, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The pick as a plane, a line or a point in world coordinates, as the row's kind reads it. Throws
    /// <see cref="FeatureException"/> when the face or edge is gone; <paramref name="problem"/> says why a pick that
    /// was found does not suit the row.
    /// </summary>
    public static AlignElem? Resolve(EvalContext ctx, AlignPick pick, AlignKind kind, out string? problem)
    {
        problem = null;
        var body = BodyOf(ctx, pick) ?? throw new FeatureException($"the body '{pick.Body}' is no longer there. Pick again.");
        if (body.Shape == null) { problem = "a reference body has no faces to line up"; return null; }
        var mesh = ctx.MeshOf(body);
        var world = ctx.ComponentToWorld(body.ComponentId);
        bool isFace; int idx;
        if (pick.Topo is { } topo)
        {
            (_, _, idx) = ctx.ResolveTopo(body.Key, topo);
            isFace = topo.Kind == TopoKind.Face;
        }
        else (isFace, idx) = FindBySpec(mesh, world, pick.Spec ?? "", ctx.BodyName(body));
        AlignElem? local = isFace ? OfFace(mesh, idx, kind, ref problem) : OfEdge(mesh, idx, kind, pick.At, ref problem);
        if (local is not { } e) return null;
        return new AlignElem(e.Shape, world.TransformPoint(e.Point), world.TransformVector(e.Dir).Normalized());
    }

    private static AlignElem? OfFace(ShapeMesh mesh, int idx, AlignKind kind, ref string? problem)
    {
        var f = mesh.Faces[idx];
        bool round = f.Kind is SurfaceKind.Cylinder or SurfaceKind.Cone or SurfaceKind.Revolution or SurfaceKind.Torus;
        if (kind == AlignKind.PointToPoint)
        {
            if (f.Kind == SurfaceKind.Sphere) return new AlignElem(AlignShape.Point, f.Origin, Vec3d.UnitZ);
            if (round) return new AlignElem(AlignShape.Point, AxisMiddle(mesh, idx), Vec3d.UnitZ);
            return new AlignElem(AlignShape.Point, mesh.FaceCentroid(idx), Vec3d.UnitZ);
        }
        if (round) return new AlignElem(AlignShape.Axis, AxisMiddle(mesh, idx), JointGeometry.Canon(f.Direction));
        if (f.Kind == SurfaceKind.Plane && kind == AlignKind.FaceToFace)
        {
            // The kernel's exact normal when it gave one, else the one averaged from the face's triangles.
            var n = f.Direction.IsZero() ? mesh.FaceNormal(idx) : f.Direction.Normalized();
            return new AlignElem(AlignShape.Plane, mesh.FaceCentroid(idx), n);
        }
        problem = kind == AlignKind.FaceToFace ? "pick a flat face (or two round ones)" : "pick a hole, round edge or straight edge";
        return null;
    }

    private static AlignElem? OfEdge(ShapeMesh mesh, int idx, AlignKind kind, AlignAt at, ref string? problem)
    {
        var e = mesh.Edges[idx];
        if (kind == AlignKind.FaceToFace) { problem = "pick a face, not an edge"; return null; }
        if (e.Kind is CurveKind.Circle or CurveKind.Ellipse)
            return kind == AlignKind.PointToPoint ? new AlignElem(AlignShape.Point, e.Origin, Vec3d.UnitZ) : new AlignElem(AlignShape.Axis, e.Origin, JointGeometry.Canon(e.Direction));
        if (e.Points.Count < 2) { problem = "that edge has no length"; return null; }
        Vec3d a = e.Points[0], b = e.Points[^1];
        if (kind == AlignKind.PointToPoint)
        {
            // The ends in the order of the edge's canonical direction, so Start and End do not hang on which way the
            // kernel happens to run it (the same rule as a joint origin's).
            var dir = (b - a).Normalized();
            if (!dir.IsZero() && Vec3d.Dot(JointGeometry.Canon(dir), dir) < 0) (a, b) = (b, a);
            var p = at switch { AlignAt.Start => a, AlignAt.End => b, _ => e.Kind == CurveKind.Line ? (a + b) * 0.5 : e.Midpoint() };
            return new AlignElem(AlignShape.Point, p, Vec3d.UnitZ);
        }
        if (e.Kind != CurveKind.Line) { problem = "pick a hole, round edge or straight edge"; return null; }
        return new AlignElem(AlignShape.Axis, (a + b) * 0.5, JointGeometry.Canon(b - a));
    }

    /// <summary>The point of a round face's axis at the middle of the face's length along it.</summary>
    private static Vec3d AxisMiddle(ShapeMesh mesh, int face)
    {
        var f = mesh.Faces[face];
        var dir = f.Direction.Normalized();
        double lo = double.MaxValue, hi = double.MinValue;
        for (int t = 0; t < mesh.TriangleCount; t++)
        {
            if (mesh.TriangleFace[t] != face) continue;
            for (int k = 0; k < 3; k++)
            {
                var s = Vec3d.Dot(mesh.Positions[mesh.Indices[3 * t + k]] - f.Origin, dir);
                lo = Math.Min(lo, s); hi = Math.Max(hi, s);
            }
        }
        return lo > hi ? f.Origin : f.Origin + dir * ((lo + hi) / 2);
    }

    // ---------------- picks written as words (scripts) ----------------

    /// <summary>
    /// The face or edge of a body a script's words name: <c>+Z</c> (the outermost flat face facing that way, the largest
    /// of several level ones) · <c>hole</c> (the body's one round face; of several the smallest) · <c>circle</c> (a round
    /// edge) · <c>edge</c> (a straight edge) · <c>face</c> (any face); each may end in <c>near x,y,z</c> (mm, where
    /// the body is before the move): of those that fit, the one nearest that point.
    /// </summary>
    private static (bool IsFace, int Index) FindBySpec(ShapeMesh mesh, Mat4d world, string spec, string bodyName)
    {
        var words = spec.Replace(',', ' ').Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        if (words.Count == 0) throw new FeatureException($"nothing is named on {bodyName} (+Z, hole, circle, edge or face, with 'near x,y,z').");
        Vec3d? near = null;
        int at = words.FindIndex(w => w.Equals("near", StringComparison.OrdinalIgnoreCase));
        if (at >= 0)
        {
            if (words.Count < at + 4) throw new FeatureException("'near' needs x, y and z (mm).");
            // (Given in world coordinates; the mesh is in the body's component's.)
            var w = new Vec3d(Num(words[at + 1]), Num(words[at + 2]), Num(words[at + 3]));
            near = world.Inverse().TransformPoint(w);
            words.RemoveRange(at, 4);
        }
        var what = words.Count > 0 ? words[0].ToLowerInvariant() : "face";
        if (what is "circle" or "edge")
        {
            int best = -1; double score = double.MaxValue;
            for (int i = 0; i < mesh.Edges.Count; i++)
            {
                var e = mesh.Edges[i];
                if (e.IsSeam || e.Points.Count < 2) continue;
                // "circle": round edges. "edge": the straight ones; with a point given, any edge (a pick made in the
                // view is written as "edge near" its middle, whatever the edge is).
                bool round = e.Kind is CurveKind.Circle or CurveKind.Ellipse;
                if (what == "circle" ? !round : near == null && e.Kind != CurveKind.Line) continue;
                // Nearest the point by its middle (a circle by its centre); without a point, the smallest circle or longest edge.
                double s = near is { } p ? Vec3d.Distance(what == "circle" ? e.Origin : e.Midpoint(), p) : what == "circle" ? e.Radius : -e.Length();
                if (s < score - 1e-9) { score = s; best = i; }
            }
            if (best < 0) throw new FeatureException($"{bodyName} has no {(what == "circle" ? "round" : "straight")} edge.");
            return (false, best);
        }
        Vec3d? facing = null;
        if (what is not ("hole" or "cylinder" or "face"))
        {
            try { facing = JointGeometry.Dir(words[0]); }
            catch (ArgumentException) { throw new FeatureException($"'{spec}' names nothing on {bodyName}: +X, -Y, +Z, hole, circle, edge or face, with 'near x,y,z'."); }
        }
        int pick = -1; double bestScore = double.MaxValue;
        for (int i = 0; i < mesh.Faces.Count; i++)
        {
            var f = mesh.Faces[i];
            bool ok = facing is { } d ? f.Kind == SurfaceKind.Plane && Vec3d.Dot(world.TransformVector(mesh.FaceNormal(i)).Normalized(), d) > 0.999
                : what == "face" || f.Kind is SurfaceKind.Cylinder or SurfaceKind.Cone;
            if (!ok) continue;
            double s;
            if (near is { } p) s = mesh.DistanceToFace(i, p);
            // No point given: the outermost flat face that way (the largest of those at one level); the smallest hole.
            else if (facing is { } dd) s = -Vec3d.Dot(world.TransformPoint(mesh.FaceCentroid(i)), dd) - 1e-9 * mesh.FaceArea(i);
            else s = what == "face" ? i : f.Radius;
            if (s < bestScore - 1e-12) { bestScore = s; pick = i; }
        }
        if (pick < 0) throw new FeatureException($"{bodyName} has no face that '{spec}' names.");
        return (true, pick);
    }

    private static double Num(string s) =>
        double.TryParse(s.Replace("mm", "", StringComparison.OrdinalIgnoreCase), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : throw new FeatureException($"'{s}' is not a number (mm).");

    /// <summary>
    /// Reads a script's Align text into rows: rows apart by ';', each <c>face A to B [flip] [offset n]</c>,
    /// <c>hole A to B [flip]</c> or <c>point A to B</c>, where A (on a body being moved) and B (on one that stays) are
    /// <c>Body: what</c> (see <see cref="FindBySpec"/>; an edge may end in <c>start</c> or <c>end</c> for a point).
    /// </summary>
    public static List<MoveAlign> ParseRows(string text)
    {
        var rows = new List<MoveAlign>();
        foreach (var part in text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var space = part.IndexOf(' ');
            if (space < 0) throw new ArgumentException($"Align '{part}': say what lines up, e.g. 'face Bracket: -Z to Plate: +Z'.");
            var kind = part[..space].ToLowerInvariant() switch
            {
                "face" => AlignKind.FaceToFace,
                "hole" or "axis" => AlignKind.HoleToHole,
                "point" => AlignKind.PointToPoint,
                var k => throw new ArgumentException($"Align '{k}' is not face, hole or point."),
            };
            var rest = " " + part[(space + 1)..] + " ";
            var row = new MoveAlign { Kind = kind };
            int flip = rest.IndexOf(" flip ", StringComparison.OrdinalIgnoreCase);
            if (flip >= 0) { row.Flip = true; rest = rest.Remove(flip, 5); }
            int off = rest.IndexOf(" offset ", StringComparison.OrdinalIgnoreCase);
            if (off >= 0)
            {
                var tail = rest[(off + 8)..].Trim();
                var word = tail.Split(' ')[0];
                row.Offset = Rna.Rna.ParseNumberWithUnit(tail.StartsWith(word + " mm", StringComparison.OrdinalIgnoreCase) ? word + " mm" : word, Util.UnitKind.Length);
                rest = rest[..off] + " ";
            }
            int to = rest.IndexOf(" to ", StringComparison.OrdinalIgnoreCase);
            if (to < 0) throw new ArgumentException($"Align '{part}': two picks with 'to' between them, e.g. 'hole Bracket: hole to Plate: hole near 40,20,0'.");
            row.Moving = ParsePick(rest[..to]); row.Fixed = ParsePick(rest[(to + 4)..]);
            rows.Add(row);
        }
        return rows;
    }

    private static AlignPick ParsePick(string text)
    {
        var colon = text.IndexOf(':');
        if (colon < 0) throw new ArgumentException($"Align pick '{text.Trim()}': name the body, a colon, then what on it ('Plate: +Z').");
        var what = " " + text[(colon + 1)..].Trim() + " ";
        var at = AlignAt.Middle;
        foreach (var (word, value) in new[] { (" start ", AlignAt.Start), (" end ", AlignAt.End), (" middle ", AlignAt.Middle) })
        {
            int i = what.IndexOf(word, StringComparison.OrdinalIgnoreCase);
            if (i >= 0) { at = value; what = what.Remove(i, word.Length - 1); }
        }
        return new AlignPick { Body = text[..colon].Trim(), Spec = what.Trim(), At = at };
    }

    /// <summary>The rows as a script would write them (a pick made in the view by the point it was picked at).</summary>
    public static string FormatRows(IReadOnlyList<MoveAlign> rows, Func<string, string> bodyName)
    {
        static string N(double v) => Math.Round(v, 4).ToString("0.####", CultureInfo.InvariantCulture);
        string Pick(AlignPick? p)
        {
            if (p == null) return "?: face";
            var what = p.Spec ?? (p.Topo is { } t ? $"{(t.Kind == TopoKind.Face ? "face" : "edge")} near {N(t.Hint.X)},{N(t.Hint.Y)},{N(t.Hint.Z)}" : "face");
            return $"{bodyName(p.Body)}: {what}" + (p.At == AlignAt.Middle ? "" : " " + p.At.ToString().ToLowerInvariant());
        }
        return string.Join("; ", rows.Select(r =>
            $"{r.Kind switch { AlignKind.FaceToFace => "face", AlignKind.HoleToHole => "hole", _ => "point" }} {Pick(r.Moving)} to {Pick(r.Fixed)}"
            + (r.Flip ? " flip" : "") + (r.Kind == AlignKind.FaceToFace && Math.Abs(r.Offset) > 1e-12 ? $" offset {N(r.Offset)}" : "")));
    }
}

/// <summary>A rigid move kept as a turn and a shift (x → Q·x + T), so that many small steps never leave it skewed.</summary>
public readonly record struct Rigid(Quatd Q, Vec3d T)
{
    public static readonly Rigid Identity = new(Quatd.Identity, Vec3d.Zero);
    public Vec3d Point(Vec3d p) => Q.Rotate(p) + T;
    public Vec3d Dir(Vec3d d) => Q.Rotate(d);
    public static Rigid Shift(Vec3d v) => new(Quatd.Identity, v);
    /// <summary>A turn about a point.</summary>
    public static Rigid About(Vec3d c, Quatd q) => new(q, c - q.Rotate(c));
    /// <summary>a then-applied-after b: (a * b)(x) = a(b(x)).</summary>
    public static Rigid operator *(Rigid a, Rigid b) => new((a.Q * b.Q).Normalized(), a.Q.Rotate(b.T) + a.T);
    public Mat4d ToMatrix() => Mat4d.Translate(T) * Q.ToMatrix();
    /// <summary>How far apart two moves are for a body of size <paramref name="size"/>: the turn between them (radians) plus the shift over the size.</summary>
    public static double Distance(Rigid a, Rigid b, Vec3d at, double size)
    {
        var d = (a.Q * b.Q.Conjugate).Normalized();
        var angle = 2 * Math.Atan2(Math.Sqrt(d.X * d.X + d.Y * d.Y + d.Z * d.Z), Math.Abs(d.W));
        return angle + Vec3d.Distance(a.Point(at), b.Point(at)) / size;
    }
}

/// <summary>
/// Works out where the rows of an Align list put the bodies of a Move. The rows are taken in order: each is met with
/// the smallest move that keeps every row before it, so each takes away the freedom it fixes and the next works in
/// what is left (face to face; then hole to hole within that plane; then a second hole, which can only turn about the
/// first). A row that cannot be met that way is left unmet and says so; the bodies are then where the rows before it
/// put them, never somewhere that only looks right.
/// </summary>
/// <remarks>
/// A row is a few equations on the move: a direction that must come to point a given way, and a point that must come
/// to lie on a plane, on a line or on a point. They are solved by Newton steps on the six numbers of a small move (a
/// turn about each axis through the row's own point, a shift along each axis). Each step is the smallest one, in those
/// six numbers, that keeps the earlier rows' equations and brings this row's as near zero as it can; which is what
/// makes the first row a turn about its own point by the least angle and a shift straight on to the plane. Lengths are
/// divided by the size of the bodies, so a radian of turn and a body's length of shift weigh the same. The same thing
/// as a joint between two components does in one go for its one pair of origins (JointGeometry, SolvedJoint); here
/// there are several pairs, each fixing less than everything, and no motion left to drive afterwards.
/// </remarks>
public static class AlignSolver
{
    private const double Met = 1e-9;

    private sealed class Eq
    {
        public readonly List<double[]> J = new();
        public readonly List<double> R = new();
    }

    /// <summary>
    /// The solution: <paramref name="rows"/> in order (null = a row that is not complete or does not suit, with its
    /// word in <paramref name="notes"/>), then the typed and dragged values (<paramref name="free"/>, given the move
    /// the rows alone made), then the rows once more, to take out of those values whatever the rows do not allow.
    /// </summary>
    public static (Rigid Rows, Rigid Final, AlignRowState[] States, MoveFreedom Freedom) Solve(
        IReadOnlyList<AlignRow?> rows, IReadOnlyList<string?> notes, Func<Rigid, Rigid> free, Vec3d pivot, double size)
    {
        size = Math.Max(size, 1e-6);
        var states = new AlignRowState[rows.Count];
        var signs = new double[rows.Count];
        var met = new List<int>();
        var x = Rigid.Identity;
        for (int k = 0; k < rows.Count; k++)
        {
            if (rows[k] is not { } row) { states[k] = new AlignRowState(false, notes[k]); continue; }
            // Which way round two axes line up: the nearer way from where the earlier rows have put the body; Flip the other.
            signs[k] = row.Mode == AlignShape.Axis ? (Vec3d.Dot(x.Dir(row.Moving.Dir), row.Fixed.Dir) >= 0 ? 1 : -1) * (row.Flip ? -1 : 1) : row.Flip ? 1 : -1;
            if (TrySolve(rows, signs, met, k, ref x, size)) { met.Add(k); states[k] = new AlignRowState(true); }
            else states[k] = new AlignRowState(false, met.Count == 0 ? "This row cannot be met." : "Cannot be met with the rows above it.");
        }
        var onlyRows = x;
        // The values on top, then the rows again from there. (They can always be met again: the rows' own move does.
        // Should the steps from the new place not find it, the rows' own move stands and the values are left out.)
        var withValues = free(onlyRows);
        var y = withValues;
        bool ok = true;
        var again = new List<int>();
        foreach (var k in met)
        {
            if (!TrySolve(rows, signs, again, k, ref y, size)) { ok = false; break; }
            again.Add(k);
        }
        var final = ok ? y : onlyRows;
        return (onlyRows, final, states, Freedom(rows, signs, met, final, final.Point(pivot), size));
    }

    private static bool TrySolve(IReadOnlyList<AlignRow?> rows, double[] signs, List<int> earlier, int k, ref Rigid x, double size)
    {
        var row = rows[k]!;
        var start = x;
        // A direction that points exactly the wrong way has no nearest way round: a small turn first, about the first
        // of X, Y, Z the earlier rows leave free and that is not along it.
        if (row.Mode != AlignShape.Point)
        {
            var d = x.Dir(row.Moving.Dir);
            if (Vec3d.Dot(d, row.Fixed.Dir * signs[k]) < -1 + 1e-9)
            {
                var c0 = x.Point(row.Moving.Point);
                var held = new Eq();
                foreach (var e in earlier) Add(held, rows[e]!, signs[e], x, c0, size);
                var (_, n0) = Decompose(held.J, 6, out var basis);
                foreach (var axis in new[] { Vec3d.UnitX, Vec3d.UnitY, Vec3d.UnitZ })
                {
                    // The free small move whose turn is nearest this axis.
                    var twist = new double[6];
                    for (int j = 0; j < n0; j++)
                    {
                        var dot = basis[j][0] * axis.X + basis[j][1] * axis.Y + basis[j][2] * axis.Z;
                        for (int i = 0; i < 6; i++) twist[i] += dot * basis[j][i];
                    }
                    var w = new Vec3d(twist[0], twist[1], twist[2]);
                    if (w.Length < 0.5 || Vec3d.Cross(w.Normalized(), d).Length < 0.1) continue;
                    var scale = 0.2 / w.Length;
                    x = Step(x, c0, twist.Select(v => v * scale).ToArray(), size);
                    break;
                }
            }
        }
        for (int iter = 0; iter < 80; iter++)
        {
            var c = x.Point(row.Moving.Point);
            var held = new Eq(); var mine = new Eq();
            foreach (var e in earlier) Add(held, rows[e]!, signs[e], x, c, size);
            Add(mine, row, signs[k], x, c, size);
            // Back on to the earlier rows (they drift by rounding only), then this row within what they leave free.
            var (heldInv, free, basis) = Pseudo(held.J, 6);
            var step = new double[6];
            for (int i = 0; i < held.R.Count; i++)
                for (int j = 0; j < 6; j++) step[j] -= heldInv[j][i] * held.R[i];
            if (free > 0)
            {
                // B = J_mine · N, and the residual left after the step so far.
                var b = mine.J.Select(jr => Enumerable.Range(0, free).Select(n => Dot6(jr, basis[n])).ToArray()).ToList();
                var left = mine.R.Select((r, i) => r + Dot6(mine.J[i], step)).ToArray();
                var (bInv, _, _) = Pseudo(b, free);
                for (int n = 0; n < free; n++)
                {
                    double z = 0;
                    for (int i = 0; i < left.Length; i++) z -= bInv[n][i] * left[i];
                    for (int j = 0; j < 6; j++) step[j] += z * basis[n][j];
                }
            }
            // No more than a radian (or a body's length) at a step.
            var big = Math.Max(Math.Sqrt(step[0] * step[0] + step[1] * step[1] + step[2] * step[2]), Math.Sqrt(step[3] * step[3] + step[4] * step[4] + step[5] * step[5]));
            if (big > 1) for (int j = 0; j < 6; j++) step[j] /= big;
            x = Step(x, c, step, size);
            if (big < 1e-15) break;
        }
        // Met only when this row and every earlier one hold where the steps ended.
        var at = x.Point(row.Moving.Point);
        var all = new Eq();
        foreach (var e in earlier) Add(all, rows[e]!, signs[e], x, at, size);
        Add(all, row, signs[k], x, at, size);
        if (all.R.All(r => Math.Abs(r) < Met)) return true;
        x = start;
        return false;
    }

    /// <summary>The small move of six numbers (a turn vector about <paramref name="c"/>, a shift in body sizes) put on top of <paramref name="x"/>.</summary>
    private static Rigid Step(Rigid x, Vec3d c, double[] s, double size)
    {
        var w = new Vec3d(s[0], s[1], s[2]);
        var turn = w.Length > 1e-300 ? Rigid.About(c, Quatd.FromAxisAngle(w, w.Length)) : Rigid.Identity;
        return Rigid.Shift(new Vec3d(s[3], s[4], s[5]) * size) * turn * x;
    }

    /// <summary>A row's equations at the move <paramref name="x"/>: how far each is from holding, and how each changes with a small move about <paramref name="c"/>.</summary>
    private static void Add(Eq eq, AlignRow row, double sign, Rigid x, Vec3d c, double size)
    {
        var p = x.Point(row.Moving.Point);
        void OnTo(Vec3d e, Vec3d target)
        {
            // e·(p − target), with p → p + w × (p − c) + v: the turn's part is w·((p − c) × e).
            var arm = Vec3d.Cross(p - c, e) / size;
            eq.J.Add(new[] { arm.X, arm.Y, arm.Z, e.X, e.Y, e.Z });
            eq.R.Add(Vec3d.Dot(e, p - target) / size);
        }
        if (row.Mode != AlignShape.Point)
        {
            // The direction d must come to g; d → d + w × d.
            var d = x.Dir(row.Moving.Dir); var g = row.Fixed.Dir * sign;
            eq.J.Add(new[] { 0, d.Z, -d.Y, 0, 0, 0 }); eq.R.Add(d.X - g.X);
            eq.J.Add(new[] { -d.Z, 0, d.X, 0, 0, 0 }); eq.R.Add(d.Y - g.Y);
            eq.J.Add(new[] { d.Y, -d.X, 0, 0, 0, 0 }); eq.R.Add(d.Z - g.Z);
        }
        switch (row.Mode)
        {
            case AlignShape.Plane:
                // On to the plane that stays, pushed out along its normal by the offset.
                OnTo(row.Fixed.Dir, row.Fixed.Point + row.Fixed.Dir * row.Offset);
                break;
            case AlignShape.Axis:
                {
                    // On to the line: nothing left across it, in two directions.
                    var u = row.Fixed.Dir.AnyPerpendicular().Normalized();
                    var v = Vec3d.Cross(row.Fixed.Dir, u).Normalized();
                    OnTo(u, row.Fixed.Point); OnTo(v, row.Fixed.Point);
                    break;
                }
            default:
                OnTo(Vec3d.UnitX, row.Fixed.Point); OnTo(Vec3d.UnitY, row.Fixed.Point); OnTo(Vec3d.UnitZ, row.Fixed.Point);
                break;
        }
    }

    /// <summary>What the met rows leave free at the solution, read at the handles' centre.</summary>
    private static MoveFreedom Freedom(IReadOnlyList<AlignRow?> rows, double[] signs, List<int> met, Rigid x, Vec3d centre, double size)
    {
        if (met.Count == 0) return MoveFreedom.All;
        var eq = new Eq();
        foreach (var k in met) Add(eq, rows[k]!, signs[k], x, centre, size);
        var (_, free) = Decompose(eq.J, 6, out var basis);
        if (free == 0) return new MoveFreedom(Array.Empty<Vec3d>(), 0, Vec3d.UnitZ);
        // The turning parts of the free small moves: their rank says how the body can turn; the free moves with no
        // turn in them are the slides.
        var turns = Enumerable.Range(0, 3).Select(r => Enumerable.Range(0, free).Select(n => basis[n][r]).ToArray()).ToList();
        var (_, still, combos) = Pseudo(turns, free);
        int rank = free - still;
        var slide = new List<Vec3d>();
        for (int i = 0; i < still; i++)
        {
            var v = Vec3d.Zero;
            for (int n = 0; n < free; n++) v += new Vec3d(basis[n][3], basis[n][4], basis[n][5]) * combos[i][n];
            foreach (var s in slide) v -= s * Vec3d.Dot(v, s);
            if (v.Length > 1e-7) slide.Add(Tidy(v.Normalized()));
        }
        if (slide.Count == 3) slide = new List<Vec3d> { Vec3d.UnitX, Vec3d.UnitY, Vec3d.UnitZ };
        if (slide.Count == 2)
        {
            // A plane: by the world axes that lie in it where there are any (the handles then keep their colours).
            var n = Vec3d.Cross(slide[0], slide[1]).Normalized();
            var inPlane = new[] { Vec3d.UnitX, Vec3d.UnitY, Vec3d.UnitZ }.Where(e => Math.Abs(Vec3d.Dot(e, n)) < 1e-9).ToList();
            if (inPlane.Count >= 2) slide = new List<Vec3d> { inPlane[0], inPlane[1] };
            else if (inPlane.Count == 1) slide = new List<Vec3d> { inPlane[0], Tidy(Vec3d.Cross(n, inPlane[0]).Normalized()) };
        }
        var axis = Vec3d.UnitZ;
        if (rank == 1)
        {
            // The one turn: the free move with the most turn in it.
            var best = basis.Take(free).Select(b => new Vec3d(b[0], b[1], b[2])).OrderByDescending(w => w.Length).First();
            axis = Tidy(best.Normalized());
        }
        return new MoveFreedom(slide, rank == 2 ? 0 : rank, axis);
    }

    /// <summary>A unit direction with rounding dust taken out and, where it is along a world axis, exactly that axis the positive way.</summary>
    private static Vec3d Tidy(Vec3d d)
    {
        d = new Vec3d(Math.Abs(d.X) < 1e-9 ? 0 : d.X, Math.Abs(d.Y) < 1e-9 ? 0 : d.Y, Math.Abs(d.Z) < 1e-9 ? 0 : d.Z).Normalized();
        return JointGeometry.Canon(d);
    }

    private static double Dot6(double[] a, double[] b)
    {
        double s = 0;
        for (int i = 0; i < a.Length && i < b.Length; i++) s += a[i] * b[i];
        return s;
    }

    /// <summary>
    /// For the rows <paramref name="a"/> (each of <paramref name="n"/> numbers): the least-squares inverse (n rows of
    /// as many numbers as <paramref name="a"/> has rows), how many directions the rows leave free, and those directions.
    /// </summary>
    private static (double[][] Inverse, int Free, double[][] Basis) Pseudo(List<double[]> a, int n)
    {
        var (values, free) = Decompose(a, n, out var basis, out var vectors);
        var inv = new double[n][];
        for (int j = 0; j < n; j++) inv[j] = new double[a.Count];
        // A⁺ = Σ v (vᵀAᵀ) / λ over the directions the rows do fix.
        for (int e = 0; e < n; e++)
        {
            if (values[e] <= Threshold(values)) continue;
            var v = vectors[e];
            for (int i = 0; i < a.Count; i++)
            {
                var proj = Dot6(a[i], v) / values[e];
                for (int j = 0; j < n; j++) inv[j][i] += v[j] * proj;
            }
        }
        return (inv, free, basis);
    }

    private static double Threshold(double[] values) => 1e-11 * Math.Max(1, values.Length == 0 ? 0 : values.Max());

    private static (double[] Values, int Free) Decompose(List<double[]> a, int n, out double[][] basis) => Decompose(a, n, out basis, out _);

    /// <summary>The eigenvalues and vectors of AᵀA (cyclic Jacobi; n is at most six), and the vectors AᵀA sends to nothing.</summary>
    private static (double[] Values, int Free) Decompose(List<double[]> a, int n, out double[][] basis, out double[][] vectors)
    {
        var m = new double[n, n];
        foreach (var row in a)
            for (int i = 0; i < n; i++)
                for (int j = 0; j < n; j++) m[i, j] += row[i] * row[j];
        var v = new double[n, n];
        for (int i = 0; i < n; i++) v[i, i] = 1;
        for (int sweep = 0; sweep < 60; sweep++)
        {
            double off = 0;
            for (int i = 0; i < n; i++) for (int j = i + 1; j < n; j++) off += m[i, j] * m[i, j];
            if (off < 1e-300) break;
            for (int p = 0; p < n; p++)
                for (int q = p + 1; q < n; q++)
                {
                    if (Math.Abs(m[p, q]) < 1e-300) continue;
                    var theta = (m[q, q] - m[p, p]) / (2 * m[p, q]);
                    var t = Math.Sign(theta == 0 ? 1 : theta) / (Math.Abs(theta) + Math.Sqrt(theta * theta + 1));
                    var cs = 1 / Math.Sqrt(t * t + 1); var sn = t * cs;
                    for (int k = 0; k < n; k++)
                    {
                        var kp = m[k, p]; var kq = m[k, q];
                        m[k, p] = cs * kp - sn * kq; m[k, q] = sn * kp + cs * kq;
                    }
                    for (int k = 0; k < n; k++)
                    {
                        var pk = m[p, k]; var qk = m[q, k];
                        m[p, k] = cs * pk - sn * qk; m[q, k] = sn * pk + cs * qk;
                    }
                    for (int k = 0; k < n; k++)
                    {
                        var kp = v[k, p]; var kq = v[k, q];
                        v[k, p] = cs * kp - sn * kq; v[k, q] = sn * kp + cs * kq;
                    }
                }
        }
        var values = new double[n];
        var vecs = new double[n][];
        for (int e = 0; e < n; e++)
        {
            values[e] = m[e, e];
            vecs[e] = new double[n];
            for (int k = 0; k < n; k++) vecs[e][k] = v[k, e];
        }
        var thr = Threshold(values);
        vectors = vecs;
        basis = Enumerable.Range(0, n).Where(e => values[e] <= thr).Select(e => vecs[e]).ToArray();
        return (values, basis.Length);
    }
}
