using TarazedCad.Core.Data;
using TarazedCad.Core.Eval;
using TarazedCad.Core.Expressions;
using TarazedCad.Core.Rna;
using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Mathematics;

namespace TarazedCad.Core.Features;

/// <summary>Features that act on selected edges of one or more bodies.</summary>
public abstract class EdgeFeature : Feature
{
    [Prop("Edges", Subtype = PropSubtype.TopoSelection, Order = -50)] public List<BodyTopoRef> Edges { get; set; } = new();
    [Prop("Tangent Chain", Order = 40, Description = "Also include edges tangent-continuous with the selection.")] public bool TangentChain { get; set; } = true;

    public override string? MissingInput() => Edges.Count == 0 ? "Select edges." : null;

    public override bool InitFromSelection(Selection selection, EvalState state, Document doc)
    {
        Edges = selection.OfKind(SelKind.Edge).Where(s => s.Topo != null).Select(s => new BodyTopoRef(s.Key, s.Topo!.Value)).ToList();
        return Edges.Count > 0;
    }

    /// <summary>Resolved edge indices grouped by body, with tangent-chain expansion.</summary>
    protected IEnumerable<(EvalBody Body, List<int> Edges)> ResolveEdgeGroups(EvalContext ctx)
    {
        foreach (var g in Edges.GroupBy(e => e.BodyKey))
        {
            var body = ctx.Body(g.Key);
            if (body.Shape == null) throw new FeatureException($"{ctx.BodyName(body)} is a reference body and cannot be modified.");
            var idx = ctx.ResolveTopos(g.Key, g.Select(e => e.Topo));
            if (TangentChain) idx = ExpandTangentChain(ctx.MeshOf(body), idx);
            // The faces made named after the edges they replace (v194): a later pick on a round's face is found again.
            ctx.NameSources = TopoNames.Blended(Id, ctx.MeshOf(body), idx);
            yield return (body, idx);
        }
    }

    /// <summary>
    /// The body a kernel gave back for rounding or chamfering edges, refused when it has lost or gained far more
    /// than doing that to those edges can move.
    /// </summary>
    /// <remarks>
    /// OpenCascade's fillet now and then returns a body with a wall missing or a face laid across it, and passes it
    /// as valid: a round that ends exactly on the seam of a cylinder (the line where its face closes on itself) is
    /// one place it does. Such a body was shown and exported as the result. What a round takes off or puts on is a
    /// strip along each edge whose section is known: between the two tangent lines and the arc, r²(tan(φ/2) − φ/2)
    /// where φ is the angle the faces' normals make at the edge (0.21 r² on a square edge). A chamfer's is at most
    /// half the product of its two distances. Six times that is allowed, along every chosen edge and every edge
    /// that runs on from one (a kernel carries a round on along those, asked or not), each taken a size longer at
    /// either end for what happens there; rounds that are right come to a sixth of it, a lost wall to many times
    /// it. A body wrong by less passes: this catches the wreck, not every fault.
    /// <para>
    /// The Tarazed kernel's own rounds are not held to this. It checks each against the volume of its tools to a part
    /// in a hundred million before it gives it back, which this could only loosen.
    /// </para>
    /// </remarks>
    /// <param name="size">The radius, or the chamfer's first distance.</param>
    /// <param name="size2">A chamfer's second distance; null for a round.</param>
    /// <param name="make">Asks the kernel for the rounded or chamfered body.</param>
    protected static Shape Sound(EvalContext ctx, EvalBody body, List<int> edges, double size, double? size2, Func<Shape> make, string what)
    {
        // The body is measured before the kernel is asked, not after (see OcctKernel.Copied for what a kernel can do
        // to the body it is given); unless it is the Tarazed kernel's own, which is measured only if it is needed
        // (nothing alters those, and measuring one exactly is work).
        static bool Own(Shape? shape) => shape is TarazedCad.Kernel.Brep.BrepShape or TarazedCad.Kernel.Brep.HybridShape { IsNative: true };
        double before = Own(body.Shape) ? double.NaN : ctx.Kernel.MassProperties(body.Shape!).Volume;
        var made = make();
        if (Own(made)) return made;
        if (double.IsNaN(before)) before = ctx.Kernel.MassProperties(body.Shape!).Volume;
        var mesh = ctx.MeshOf(body);
        // A kernel carries a round or chamfer on along the edges that run smoothly out of the chosen ones, whether
        // the feature asked for that or not: those count too. (Within 30°, going by the mesh: the first step of
        // an arc drawn in a few straight pieces leaves it at a good few degrees to its true direction, and an
        // edge too many here only allows a little more.)
        var run = ExpandTangentChain(mesh, edges.Where(i => i >= 0 && i < mesh.Edges.Count).ToList(), 30);
        // The triangles of each face beside one of those edges, to read the face's normal near the edge from.
        var beside = new Dictionary<int, List<int>>();
        foreach (int i in run) { beside.TryAdd(mesh.Edges[i].FaceA, new()); beside.TryAdd(mesh.Edges[i].FaceB, new()); }
        for (int t = 0; t < mesh.TriangleCount; t++)
            if (beside.TryGetValue(mesh.TriangleFace[t], out var list)) list.Add(t);
        Vec3d? NormalAt(int face, Vec3d p)
        {
            if (face < 0 || !beside.TryGetValue(face, out var list)) return null;
            Vec3d? best = null; double least = double.MaxValue;
            foreach (int t in list)
            {
                var (a, b, c) = mesh.Triangle(t);
                var n = Vec3d.Cross(b - a, c - a);
                if (!(n.Length > 0)) continue;
                // (Nearest by its nearest corner, then by its middle: the triangles along an edge have corners on it.)
                double far = Math.Min(Vec3d.Distance(a, p), Math.Min(Vec3d.Distance(b, p), Vec3d.Distance(c, p))) + 1e-3 * Vec3d.Distance((a + b + c) / 3, p);
                if (far < least) { least = far; best = n.Normalized(); }
            }
            return best;
        }
        double most = 0;
        foreach (int i in run)
        {
            var e = mesh.Edges[i];
            double along = 0;
            for (int k = 1; k < e.Points.Count; k++) along += Vec3d.Distance(e.Points[k - 1], e.Points[k]);
            double section;
            if (size2 is { } second) section = 0.5 * size * second;
            else
            {
                // The widest angle between the two faces at a few places along the edge; a knife's edge, or faces
                // that could not be read, count as 25 r² (faces 4.5° apart).
                double worst = 0;
                foreach (int k in new[] { 0, e.Points.Count / 4, e.Points.Count / 2, 3 * e.Points.Count / 4, e.Points.Count - 1 })
                {
                    if (k < 0 || k >= e.Points.Count) continue;
                    var na = NormalAt(e.FaceA, e.Points[k]); var nb = NormalAt(e.FaceB, e.Points[k]);
                    if (na == null || nb == null) { worst = 25; break; }
                    double phi = Math.Acos(Math.Clamp(Vec3d.Dot(na.Value, nb.Value), -1, 1));
                    worst = Math.Max(worst, Math.Min(25, Math.Tan(phi / 2) - phi / 2));
                }
                section = worst * size * size;
            }
            most += 6 * section * (along + 2 * Math.Max(size, size2 ?? 0));
        }
        double after = ctx.Kernel.MassProperties(made).Volume;
        most += 1e-6 * Math.Abs(before);
        if (Math.Abs(after - before) <= most) return made;
        throw new FeatureException($"{what}: the result did not come out right (the body {(after < before ? "lost" : "gained")} {Math.Abs(after - before):0.#} mm³, and these edges can account for {most:0.#} at the most). The kernel made a broken body here.");
    }

    /// <summary>Adds edges that continue an edge smoothly at a shared endpoint (within ~3°, or <paramref name="within"/> degrees).</summary>
    public static List<int> ExpandTangentChain(ShapeMesh mesh, List<int> seed, double within = 3)
    {
        // Breadth-first flood over the edge polylines: every edge added is itself checked for further neighbours, so a
        // whole run of tangent edges (e.g. round a filleted rectangle) is collected. End points within 1e-4 mm count as
        // shared; the end tangents come from the first/last polyline segment.
        var set = new HashSet<int>(seed);
        var queue = new Queue<int>(seed);
        const double tol = 1e-4;
        double cosLimit = Math.Cos(MathX.Rad(within));
        static Vec3d EndTangent(List<Vec3d> p, bool atStart) =>
            atStart ? (p[1] - p[0]).Normalized() : (p[^1] - p[^2]).Normalized();
        while (queue.Count > 0)
        {
            var e = mesh.Edges[queue.Dequeue()];
            if (e.Points.Count < 2) continue;
            for (int i = 0; i < mesh.Edges.Count; i++)
            {
                if (set.Contains(i)) continue;
                var o = mesh.Edges[i];
                if (o.IsSeam || o.Points.Count < 2) continue;
                // Try all four end pairings (end/start, end/end, start/start, start/end): polylines of neighbouring
                // edges need not run the same way. ea/oa = "at the start" of edge e / edge o.
                foreach (var (ea, oa) in new[] { (false, true), (false, false), (true, true), (true, false) })
                {
                    var pe = ea ? e.Points[0] : e.Points[^1];
                    var po = oa ? o.Points[0] : o.Points[^1];
                    if (!pe.ApproxEquals(po, tol)) continue;
                    // Tangents pointing "through" the joint.
                    var te = EndTangent(e.Points, ea) * (ea ? -1 : 1);
                    var to = EndTangent(o.Points, oa) * (oa ? 1 : -1);
                    if (Vec3d.Dot(te, to) > cosLimit) { set.Add(i); queue.Enqueue(i); break; }
                }
            }
        }
        return set.ToList();
    }
}

/// <summary>Round edges with a constant radius (shortcut F).</summary>
[Feature("fillet", "Fillet", Category = "Modify", Icon = "fillet", Order = 10, Shortcut = "F", Description = "Round selected edges.")]
public sealed class FilletFeature : EdgeFeature
{
    [Prop("Radius", Subtype = PropSubtype.Distance)] public Expr Radius { get; set; } = "2 mm";

    public override void Evaluate(EvalContext ctx)
    {
        var r = ctx.Length(Radius, "Radius");
        if (r <= 0) throw new FeatureException("Fillet radius must be positive.");
        // One kernel call per body with all its edges (filleting them together lets the kernel blend corners where
        // edges meet); the result replaces the body under the same key.
        foreach (var (body, edges) in ResolveEdgeGroups(ctx))
            ctx.ReplaceBody(body, Sound(ctx, body, edges, r, null, () => ctx.Kernel.Fillet(body.Shape!, edges, r), "Fillet"));
    }
}

public enum ChamferType { EqualDistance, TwoDistances }

[Feature("chamfer", "Chamfer", Category = "Modify", Icon = "chamfer", Order = 20, Description = "Bevel selected edges.")]
public sealed class ChamferFeature : EdgeFeature
{
    [Prop("Chamfer Type")] public ChamferType Type { get; set; } = ChamferType.EqualDistance;
    [Prop("Distance", Subtype = PropSubtype.Distance)] public Expr Distance { get; set; } = "1 mm";
    [Prop("Distance 2", Subtype = PropSubtype.Distance, ShowIf = "Type=TwoDistances")] public Expr Distance2 { get; set; } = "2 mm";

    public override void Evaluate(EvalContext ctx)
    {
        var d = ctx.Length(Distance, "Distance");
        // d2 null = equal distance. (`d2 <= 0` is false for null, so only a given second distance is checked.)
        double? d2 = Type == ChamferType.TwoDistances ? ctx.Length(Distance2, "Distance 2") : null;
        if (d <= 0 || d2 <= 0) throw new FeatureException("Chamfer distances must be positive.");
        foreach (var (body, edges) in ResolveEdgeGroups(ctx))
            ctx.ReplaceBody(body, Sound(ctx, body, edges, d, d2 ?? d, () => ctx.Kernel.Chamfer(body.Shape!, edges, d, d2), "Chamfer"));
    }
}

public enum ShellDirection { Inside, Outside }

/// <summary>Hollow a body, optionally removing faces (Fusion Shell).</summary>
[Feature("shell", "Shell", Category = "Modify", Icon = "shell", Order = 30, Description = "Hollow a body with a wall thickness.")]
public sealed class ShellFeature : Feature, IInnerWalls
{
    [Prop("Faces to Remove", Subtype = PropSubtype.TopoSelection)] public List<BodyTopoRef> Faces { get; set; } = new();
    [Prop("Body", Subtype = PropSubtype.BodySelection, Description = "Body to hollow when no face is removed.")] public List<string> Bodies { get; set; } = new();
    [Prop("Thickness", Subtype = PropSubtype.Distance)] public Expr Thickness { get; set; } = "2 mm";
    [Prop("Direction")] public ShellDirection Direction { get; set; } = ShellDirection.Inside;
    [Prop("Shells", Min = 1, Max = 50, ShowIf = "Direction=Inside & !InnerWalls", Description = "How many shells, one inside the other, each a body of its own with the same wall thickness (2: a shell with a second, smaller one inside it). For shells each with its own thickness and gap, leave this at 1 and add them under Inner Walls.")]
    public int Shells { get; set; } = 1;
    [Prop("Gap", Subtype = PropSubtype.Distance, ShowIf = "Direction=Inside & Shells!=1 & !InnerWalls", Description = "The space between one shell and the next one inside it.")]
    public Expr Gap { get; set; } = "0.5 mm";

    // Shells inside the first, each with its own gap and thickness (the author, Dec 2026: "once there is more than one shell
    // there needs to be separate adjustment for each inner shell with spacing"), kept and shown as the hollow
    // Cylinder's and the Dome's inner walls are (HollowWalls.cs; rows in the dialog). The other way to have inner
    // shells, Shells and Gap (all alike), is offered while there are none here, and this while Shells is 1 (v193).
    [Prop("Inner Walls", ShowIf = "Direction=Inside & Shells=1", Description = "Shells inside the first, outermost first, each a body of its own: 'gap thickness' in mm with ';' between them (the gap is the clear space to the shell outside it). Example: 1 2; 0.5 1.5")]
    public string InnerWalls { get; set; } = "";
    Expr IInnerWalls.WallThickness => Thickness;

    public override string? MissingInput() => Faces.Count == 0 && Bodies.Count == 0 ? "Select faces to remove or a body." : null;

    public override bool InitFromSelection(Selection selection, EvalState state, Document doc)
    {
        Faces = selection.OfKind(SelKind.Face).Where(s => s.Topo != null).Select(s => new BodyTopoRef(s.Key, s.Topo!.Value)).ToList();
        Bodies = selection.OfKind(SelKind.Body).Select(s => s.Key).ToList();
        return Faces.Count > 0 || Bodies.Count > 0;
    }

    public override void Evaluate(EvalContext ctx)
    {
        var t = ctx.Length(Thickness, "Thickness");
        if (t <= 0) throw new FeatureException("Thickness must be positive.");
        // The shells inside the first, as where each begins (its depth below the skin) and its wall: all alike by
        // Shells and Gap, or each its own by Inner Walls (the gap is the clear space to the shell outside it).
        var layers = new List<(double From, double Wall)>();
        bool rows = false;
        if (Direction == ShellDirection.Inside)
        {
            var inner = InnerWallList.Parse(InnerWalls);
            if (inner.Count > 0 && Shells > 1)
                throw new FeatureException($"Shells is {Shells} and Inner Walls gives {inner.Count} more: say the shells inside one way, Shells and Gap (all alike) or Inner Walls (each its own gap and thickness), and set Shells to 1 for Inner Walls.");
            if (inner.Count > 0)
            {
                rows = true;
                double end = t;
                for (int n = 1; n <= inner.Count; n++)
                {
                    var w = inner[n - 1];
                    if (w.Gap < 0) throw new FeatureException($"Gap {n} cannot be less than 0.");
                    if (!(w.Thickness > 0)) throw new FeatureException($"Thickness {n} must be more than 0.");
                    layers.Add((end + w.Gap, w.Thickness));
                    end += w.Gap + w.Thickness;
                }
            }
            else if (Shells > 1)
            {
                double gap = ctx.Length(Gap, "Gap");
                if (!(gap > 0)) throw new FeatureException("The gap between the shells must be positive.");
                for (int i = 1; i < Shells; i++) layers.Add((i * (t + gap), t));
            }
        }
        // The kernel takes a signed thickness: positive = wall grows inwards from the outer skin, negative = outwards.
        if (Direction == ShellDirection.Outside) t = -t;
        // Bodies with removed faces become open shells; a body listed with no face removed becomes a closed hollow (an
        // inner void).
        var keys = Faces.Select(f => f.BodyKey).Concat(Bodies).Distinct();
        foreach (var key in keys)
        {
            var body = ctx.Body(key);
            if (body.Shape == null) throw new FeatureException("Reference bodies cannot be shelled.");
            var faces = ctx.ResolveTopos(key, Faces.Where(f => f.BodyKey == key).Select(f => f.Topo));
            double wall = t;
            // The body's skin to a depth: all of it that lies within that distance of the faces that stay.
            Shape To(double depth) => Hollowed(ctx, body, faces, depth, () => ctx.Kernel.Shell(body.Shape, faces, depth));
            if (Direction == ShellDirection.Outside || layers.Count == 0)
            {
                // The new skin named after the faces it lies under or over (v196).
                ctx.Skins = new SkinNames(body, new[] { (Direction == ShellDirection.Outside ? "out" : "in", Math.Abs(wall)) });
                ctx.ReplaceBody(body, To(wall));
                continue;
            }

            // Shells one inside the other (an igloo in an igloo): the first is the skin to the depth of one wall; each
            // next one starts its gap deeper than the one outside it ends and is what lies between its two depths,
            // the skin to the deeper less the skin to the shallower. Every one has the faces that were removed open,
            // as the first has, and stands where it would if the others were not there. The first keeps the body's
            // name and look; the others are bodies of their own.
            var shells = new List<Shape> { To(wall) };
            for (int i = 1; i <= layers.Count; i++)
            {
                var (from, thick) = layers[i - 1];
                // How a shell is named in what is said: by its number of the count Shells asked for, or as its row.
                string which = rows ? $"inner wall {i}" : $"shell {i + 1} of {Shells}";
                Shape outer, inner;
                try { outer = To(from + thick); inner = To(from); }
                // (A kernel's broken body, caught by Hollowed, says nothing about room: that is told as what it is.)
                catch (FeatureException e) when (e.Message.Contains("did not come out right"))
                {
                    throw new FeatureException($"Shell: {which}, which would lie {from:0.###} to {from + thick:0.###} mm in, could not be made. The {(i == 1 ? "first shell" : $"first {i} shells")} can: " +
                        (rows ? $"take out inner wall {i}{(i < layers.Count ? " and those inside it" : "")}. ({e.Message})" : $"set Shells to {i}. ({e.Message})"));
                }
                catch (Exception e) when (e is KernelException or FeatureException)
                {
                    throw new FeatureException(rows
                        ? $"Shell: there is room for {i} shell{(i == 1 ? "" : "s")} with these walls and gaps, not {layers.Count + 1} (inner wall {i} would lie {from:0.###} to {from + thick:0.###} mm in: {e.Message})"
                        : $"Shell: there is room for {i} shell{(i == 1 ? "" : "s")} with this wall and gap, not {Shells} (shell {i + 1} would lie {from:0.###} to {from + thick:0.###} mm in: {e.Message})");
                }
                var between = ctx.Kernel.Boolean(BooleanOp.Subtract, outer, new[] { inner });
                // (The two skins lie on each other over the whole outside of the body, which is the hardest thing
                // to ask of a boolean. What must come out is known exactly, so it is held to it.)
                double want = ctx.Kernel.MassProperties(outer).Volume - ctx.Kernel.MassProperties(inner).Volume, got = ctx.Kernel.MassProperties(between).Volume;
                if (!(Math.Abs(got - want) <= 1e-6 * Math.Abs(want) + 1e-9) || !ctx.Kernel.IsValid(between, out _))
                    throw new FeatureException($"Shell: {(rows ? which : $"shell {i + 1}")} did not come out right ({got:0.###} mm³ where the wall between {from:0.###} and {from + thick:0.###} mm in is {want:0.###}). The kernel made a broken body here.");
                shells.Add(between);
            }
            ctx.Skins = new SkinNames(body, new[] { ("in", wall) });
            ctx.ReplaceBody(body, shells[0]);
            for (int i = 1; i < shells.Count; i++)
            {
                // A shell inside: its rim lies in the opened face's plane, its two skins at its two depths.
                var (from, thick) = layers[i - 1];
                ctx.Skins = new SkinNames(body, new[] { ($"w{i}:rim", 0.0), ($"w{i}:out", from), ($"w{i}:in", from + thick) });
                ctx.AddBody(shells[i], body.ComponentId).Placed = body.Placed;
            }
        }
    }

    /// <summary>
    /// The body a kernel gave back for hollowing inwards, refused when it is still solid where the hollow must be.
    /// </summary>
    /// <remarks>
    /// OpenCascade's shell now and then gives back a body that is hardly hollowed at all, and passes it as valid.
    /// One place it does: a post with a block run into it where the block's side ends on the post's seam (the line
    /// where a cylinder's face closes on itself), the post's top opened. With a 2 mm wall that came back as the
    /// solid body with a shallow sink in its top, 139,812 mm³ where the hollowed body is 29,158, and was shown and
    /// exported as the result.
    /// <para>
    /// The wall of a body hollowed inwards is what lies within the wall thickness of the faces that stay; whatever
    /// lies deeper is the hollow. So points in the body are tried: under the middle of triangles of every face
    /// that stays (the largest, and some spread over the face), at three depths. A point counts when it is inside
    /// the body as it was and a quarter more than one wall from every face that stays (and a hundredth of the
    /// body's size more than one wall: the flat triangles stand a little off the curved faces they are drawn
    /// for). Such a point must be outside the body that came back. If one is inside it, the shell is refused with
    /// the place.
    /// </para>
    /// <para>
    /// One kind of place is left out. Where two faces meet in an inside corner (a block against a post), a kernel
    /// may carry both moved-in faces on until they meet in a sharp edge, as OpenCascade does first and the Tarazed
    /// kernel always, and then the wall is deeper than the thickness there: in a square corner 1.41 walls
    /// measured from the corner's edge, in a narrower one more (one wall over the sine of half the corner's
    /// angle). So a point also has to be that far, and a quarter more, from every inside edge of the skin (see
    /// <see cref="Folds"/>); and two and a half walls from the tip of every cone-shaped sink, where the same
    /// holds.
    /// </para>
    /// <para>
    /// (Until v79 a point had to be two and a half walls from every face. That let through a post 101 across
    /// with a domed top and a block run into it, hollowed with a 27 mm wall by OpenCascade: the dome came out
    /// hollow and the post under it stayed solid, 37,700 mm³ that had to be hollow, and no point of the post is 67 mm
    /// from its faces.)
    /// </para>
    /// <para>
    /// A body too thin to have such a point is not tried, and a wall that is missing or too thick by less than
    /// that is not seen: this catches the wreck, not every fault. Shells outwards are not checked. The Tarazed
    /// kernel's own shells are not held to this either: it checks each before it gives it back.
    /// </para>
    /// </remarks>
    /// <param name="open">The numbers of the faces that are removed.</param>
    /// <param name="wall">The wall thickness as the kernel takes it: positive inwards.</param>
    /// <param name="make">Asks the kernel for the hollowed body.</param>
    private static Shape Hollowed(EvalContext ctx, EvalBody body, IReadOnlyList<int> open, double wall, Func<Shape> make)
    {
        static bool Own(Shape? shape) => shape is TarazedCad.Kernel.Brep.BrepShape or TarazedCad.Kernel.Brep.HybridShape { IsNative: true };
        // The body's skin is drawn before the kernel is asked, not after (see OcctKernel.Copied for what a kernel can
        // do to the body it is given); unless it is the Tarazed kernel's own, which nothing alters.
        ShapeMesh? skin = Own(body.Shape) ? null : ctx.MeshOf(body);
        var made = make();
        if (!(wall > 0) || Own(made)) return made;
        skin ??= ctx.MeshOf(body);
        if (StillSolid(skin, open, wall, ctx.Kernel.Tessellate(made, ctx.Tessellation)) is { } why) throw new FeatureException(why);
        return made;
    }

    /// <summary>
    /// What is wrong with a body hollowed inwards, going by its skin before and after: null when no point that
    /// must be in the hollow is found solid, or the sentence that says where one is. (How, and what it does not
    /// see, is told at <see cref="Hollowed"/>.)
    /// </summary>
    /// <param name="skin">The body before, as triangles.</param>
    /// <param name="open">The numbers of the faces that are removed.</param>
    /// <param name="wall">The wall thickness, positive.</param>
    /// <param name="after">The body that came back, as triangles.</param>
    public static string? StillSolid(ShapeMesh skin, IReadOnlyList<int> open, double wall, ShapeMesh after)
    {
        if (!(wall > 0)) return null;
        var box = skin.Bounds();
        double size = (box.Max - box.Min).Length;
        double slack = 0.01 * size, deep = Math.Max(1.25 * wall, wall + slack);

        // The triangles of the faces that stay; the wall is measured from these.
        var opened = new HashSet<int>(open);
        var stay = new List<int>();
        for (int t = 0; t < skin.TriangleCount; t++)
            if (!opened.Contains(skin.TriangleFace[t])) stay.Add(t);
        if (stay.Count == 0 || after.TriangleCount == 0) return null;
        double Area(int t) { var (a, b, c) = skin.Triangle(t); return Vec3d.Cross(b - a, c - a).Length; }
        // Where to try: the three largest triangles of each face that stays and six more spread over it. Each try
        // looks at every triangle a few times over, so on a body of very many triangles fewer are taken, spread
        // evenly (some ten million looks).
        var tries = stay.GroupBy(t => skin.TriangleFace[t]).SelectMany(g =>
        {
            var all = g.ToList();
            return all.OrderByDescending(Area).Take(3).Concat(Enumerable.Range(0, 6).Select(i => all[(int)((2L * i + 1) * all.Count / 12)])).Distinct();
        }).ToList();
        int most = (int)Math.Max(6, 10_000_000L / (6L * 5 * (skin.TriangleCount + after.TriangleCount)));
        if (tries.Count > most) tries = Enumerable.Range(0, most).Select(i => tries[(int)((long)i * tries.Count / most)]).ToList();
        // The inside edges and tips of the skin, with how many walls deep the wall may be at each.
        var folds = Folds(skin, size);
        bool AtAFold(Vec3d p)
        {
            foreach (var (a, b, walls) in folds)
            {
                var along = b - a;
                double length2 = along.LengthSquared, u = length2 > 0 ? Math.Clamp(Vec3d.Dot(p - a, along) / length2, 0, 1) : 0;
                if (Vec3d.Distance(p, a + along * u) < Math.Max(deep, 1.25 * walls * wall + slack)) return true;
            }
            return false;
        }

        foreach (int t in tries)
        {
            var (a, b, c) = skin.Triangle(t);
            var n = Vec3d.Cross(b - a, c - a);
            if (!(n.Length > 0)) continue;
            n = n.Normalized();
            var middle = (a + b + c) / 3;
            foreach (double depth in new[] { 1.2 * deep, 0.1 * size, 0.25 * size })
            {
                if (depth < 1.2 * deep) continue;
                // To either side of the triangle: which side is the inside is not taken on trust, the point is
                // asked whether it is in the body.
                foreach (double side in new[] { -1.0, 1.0 })
                {
                    var p = middle + n * (side * depth);
                    if (!Within(skin, p) || Near(skin, stay, p, deep) || AtAFold(p) || !Within(after, p)) continue;
                    return FormattableString.Invariant($"Shell: the result did not come out right (the body is still solid at ({p.X:0.##}, {p.Y:0.##}, {p.Z:0.##}) mm, more than {deep:0.##} mm from every face that stays, where a wall of {wall:0.###} mm leaves it hollow). The kernel made a broken body here.");
                }
            }
        }
        return null;
    }

    /// <summary>
    /// The places on a body's skin where a wall made by moving the faces in may be deeper than its thickness: the
    /// edges where two faces meet in an inside corner, each with how many walls deep it may be there (one over the
    /// sine of half the angle of the corner, seen from outside), and the tips of cone-shaped sinks, taken at two
    /// walls. An edge whose kind cannot be told is taken at two walls too. (A point has to be a quarter further
    /// than that from each: see <see cref="Hollowed"/>.)
    /// </summary>
    /// <remarks>
    /// Whether an edge is an inside or an outside one is not read off the way the triangles are wound (a skin from
    /// a kernel that got it wrong is just what is being checked): a point a little way into the wedge between the
    /// two triangles is asked whether it is in the body. In the body: an outside edge, which is left out. Not in
    /// it: an inside one. That is asked for three edges of every pair of faces (first, middle, last) and holds for
    /// all the edges between that pair; if the three do not agree, all of them count as inside edges.
    /// </remarks>
    private static List<(Vec3d A, Vec3d B, double Walls)> Folds(ShapeMesh skin, double size)
    {
        const double unknown = 2;
        // Corners at the same place are one corner, whichever face's triangles they belong to.
        double grid = Math.Max(1e-7 * size, 1e-12);
        (long, long, long) At(Vec3d p) => ((long)Math.Round(p.X / grid), (long)Math.Round(p.Y / grid), (long)Math.Round(p.Z / grid));
        var sides = new Dictionary<((long, long, long), (long, long, long)), List<(int T, Vec3d A, Vec3d B, Vec3d Far)>>();
        var meeting = new Dictionary<(long, long, long), (int Count, Vec3d P)>();
        // From each corner, the directions to the corners next to it, and the shortest of those ways.
        var spokes = new Dictionary<(long, long, long), List<Vec3d>>();
        var reach = new Dictionary<(long, long, long), double>();
        for (int t = 0; t < skin.TriangleCount; t++)
        {
            var (a, b, c) = skin.Triangle(t);
            if (!(Vec3d.Cross(b - a, c - a).Length > 0)) continue;
            foreach (var (p, q, far) in new[] { (a, b, c), (b, c, a), (c, a, b) })
            {
                var (kp, kq) = (At(p), At(q));
                if (kp.Equals(kq)) continue;
                var key = kp.CompareTo(kq) < 0 ? (kp, kq) : (kq, kp);
                if (!sides.TryGetValue(key, out var list)) sides[key] = list = new();
                list.Add((t, p, q, far));
                meeting[kp] = (meeting.TryGetValue(kp, out var m) ? m.Count + 1 : 1, p);
                if (!spokes.TryGetValue(kp, out var from)) { spokes[kp] = from = new(); reach[kp] = double.MaxValue; }
                from.Add((q - p).Normalized());
                reach[kp] = Math.Min(reach[kp], (q - p).Length);
            }
        }
        var folds = new List<(Vec3d, Vec3d, double)>();
        // Tips: many triangles round one point, all leaning the same way (within 84° of the middle of their
        // directions, which a point on a smooth face or the pole of a ball is not) and not all in one plane (a flat
        // face drawn as a fan). A point a little way along the middle direction is in the body at the point of a
        // cone and outside it at the tip of a cone-shaped sink.
        foreach (var (key, (count, p)) in meeting)
        {
            if (count <= 8) continue;
            var away = spokes[key];
            var mean = away.Aggregate(Vec3d.Zero, (sum, d) => sum + d);
            if (!(mean.Length > 1e-9)) continue;
            mean = mean.Normalized();
            if (away.Any(d => Vec3d.Dot(d, mean) < 0.1)) continue;
            if (away.All(d => Math.Abs(Vec3d.Dot(d, Vec3d.Cross(away[0], away[away.Count / 3]))) < 1e-6)) continue;
            if (!Within(skin, p + mean * Math.Min(1e-3 * size, 0.2 * reach[key]))) folds.Add((p, p, unknown));
        }
        // The sharp edges, by the pair of faces they lie between: each with the way into the wedge between its
        // two triangles and the wedge's angle.
        var sharp = new Dictionary<(int, int), List<(Vec3d A, Vec3d B, Vec3d Into, double Angle, double Room)>>();
        foreach (var list in sides.Values)
        {
            var (_, a, b, _) = list[0];
            if (list.Count != 2) { folds.Add((a, b, unknown)); continue; }
            var along = (b - a).Normalized();
            Vec3d Square(Vec3d far) { var d = far - a; return d - along * Vec3d.Dot(d, along); }
            Vec3d w1 = Square(list[0].Far), w2 = Square(list[1].Far);
            double room = Math.Min(w1.Length, w2.Length);
            if (!(room > 0)) { folds.Add((a, b, unknown)); continue; }
            w1 = w1.Normalized(); w2 = w2.Normalized();
            double angle = Math.Acos(Math.Clamp(Vec3d.Dot(w1, w2), -1, 1));
            // (Nearly flat: the triangles of one curved face, or two faces running smoothly into each other. The
            // wall is no deeper there than the quarter allowed everywhere.)
            if (angle > MathX.Rad(170)) continue;
            int f1 = skin.TriangleFace[list[0].T], f2 = skin.TriangleFace[list[1].T];
            var pair = (Math.Min(f1, f2), Math.Max(f1, f2));
            if (!sharp.TryGetValue(pair, out var edges)) sharp[pair] = edges = new();
            var into = w1 + w2;
            edges.Add((a, b, into.Length > 1e-9 ? into.Normalized() : w1, angle, room));
        }
        foreach (var edges in sharp.Values)
        {
            int inside = 0, outside = 0;
            foreach (int i in new[] { 0, edges.Count / 2, edges.Count - 1 }.Distinct())
            {
                var (a, b, into, _, room) = edges[i];
                if (Within(skin, (a + b) / 2 + into * Math.Min(1e-3 * size, 0.2 * room))) outside++; else inside++;
            }
            if (inside == 0) continue;
            foreach (var (a, b, _, angle, _) in edges) folds.Add((a, b, 1 / Math.Max(Math.Sin(angle / 2), 0.05)));
        }
        return folds;
    }

    /// <summary>
    /// Whether a point is inside a closed mesh: a line from it to far away crosses the skin an odd number of times.
    /// Two lines in different directions are tried and both must say so (a line that runs exactly along an edge
    /// between two triangles can be counted once too often or too seldom; two that do are not to be expected).
    /// </summary>
    private static bool Within(ShapeMesh mesh, Vec3d p)
    {
        foreach (var d in new[] { new Vec3d(0.5257311121, 0.7236067977, 0.4472135955), new Vec3d(-0.6381966011, 0.2628655561, 0.7236067977) })
        {
            int crossings = 0;
            for (int t = 0; t < mesh.TriangleCount; t++)
            {
                // Where the line from p along d meets the triangle's plane, and whether that is inside the triangle
                // (the usual way: the point written as a + u(b − a) + v(c − a) with u, v and u + v between 0 and 1).
                var (a, b, c) = mesh.Triangle(t);
                Vec3d e1 = b - a, e2 = c - a, h = Vec3d.Cross(d, e2);
                double det = Vec3d.Dot(e1, h);
                if (Math.Abs(det) < 1e-300) continue;
                var s = p - a;
                double u = Vec3d.Dot(s, h) / det;
                if (u < 0 || u > 1) continue;
                var q = Vec3d.Cross(s, e1);
                double v = Vec3d.Dot(d, q) / det;
                if (v < 0 || u + v > 1) continue;
                if (Vec3d.Dot(e2, q) / det > 0) crossings++;
            }
            if (crossings % 2 == 0) return false;
        }
        return true;
    }

    /// <summary>Whether any of the given triangles of a mesh comes within a distance of a point.</summary>
    private static bool Near(ShapeMesh mesh, List<int> triangles, Vec3d p, double distance)
    {
        foreach (int t in triangles)
        {
            var (a, b, c) = mesh.Triangle(t);
            if (Vec3d.Distance(Closest(p, a, b, c), p) < distance) return true;
        }
        return false;
    }

    /// <summary>The point of a triangle nearest to a point: inside it, on one of its sides or at a corner.</summary>
    private static Vec3d Closest(Vec3d p, Vec3d a, Vec3d b, Vec3d c)
    {
        // (Ericson, Real-Time Collision Detection: which of the seven regions round the triangle the point is over,
        // found from the dot products of its offsets from the corners with the two sides from a.)
        Vec3d ab = b - a, ac = c - a, ap = p - a;
        double d1 = Vec3d.Dot(ab, ap), d2 = Vec3d.Dot(ac, ap);
        if (d1 <= 0 && d2 <= 0) return a;
        var bp = p - b;
        double d3 = Vec3d.Dot(ab, bp), d4 = Vec3d.Dot(ac, bp);
        if (d3 >= 0 && d4 <= d3) return b;
        double vc = d1 * d4 - d3 * d2;
        if (vc <= 0 && d1 >= 0 && d3 <= 0) return a + ab * (d1 / (d1 - d3));
        var cp = p - c;
        double d5 = Vec3d.Dot(ab, cp), d6 = Vec3d.Dot(ac, cp);
        if (d6 >= 0 && d5 <= d6) return c;
        double vb = d5 * d2 - d1 * d6;
        if (vb <= 0 && d2 >= 0 && d6 <= 0) return a + ac * (d2 / (d2 - d6));
        double va = d3 * d6 - d5 * d4;
        if (va <= 0 && d4 - d3 >= 0 && d5 - d6 >= 0) return b + (c - b) * ((d4 - d3) / ((d4 - d3) + (d5 - d6)));
        double sum = va + vb + vc;
        if (!(Math.Abs(sum) > 0)) return a;
        return a + ab * (vb / sum) + ac * (vc / sum);
    }
}

/// <summary>Tilt faces relative to a pull direction (moulding draft).</summary>
[Feature("draft", "Draft", Category = "Modify", Icon = "draft", Order = 40)]
public sealed class DraftFeature : Feature
{
    [Prop("Pull Direction Plane", Subtype = PropSubtype.PlaneSelection)] public PlaneRef PullPlane { get; set; } = PlaneRef.XY;
    [Prop("Faces", Subtype = PropSubtype.TopoSelection)] public List<BodyTopoRef> Faces { get; set; } = new();
    [Prop("Angle", Subtype = PropSubtype.Angle)] public Expr Angle { get; set; } = "3 deg";
    [Prop("Flip Pull Direction")] public bool Flip { get; set; }

    public override string? MissingInput() => Faces.Count == 0 ? "Select faces to draft." : null;

    public override bool InitFromSelection(Selection selection, EvalState state, Document doc)
    {
        Faces = selection.OfKind(SelKind.Face).Where(s => s.Topo != null).Select(s => new BodyTopoRef(s.Key, s.Topo!.Value)).ToList();
        return Faces.Count > 0;
    }

    public override void Evaluate(EvalContext ctx)
    {
        var plane = ctx.ResolvePlane(PullPlane);
        var pull = Flip ? -plane.ZDir : plane.ZDir;
        foreach (var g in Faces.GroupBy(f => f.BodyKey))
        {
            var body = ctx.Body(g.Key);
            if (body.Shape == null) throw new FeatureException("Reference bodies cannot be drafted.");
            var faces = ctx.ResolveTopos(g.Key, g.Select(f => f.Topo));
            // The pull direction and neutral plane (where the faces keep their size) are world-space; the kernel works
            // in the body's component coordinates.
            var w = ctx.ComponentToWorld(body.ComponentId).Inverse();
            var localPlane = new Plane3d(w.TransformPoint(plane.Origin), w.TransformVector(plane.ZDir));
            ctx.ReplaceBody(body, ctx.Kernel.Draft(body.Shape, faces, w.TransformVector(pull), localPlane, ctx.Angle(Angle)));
        }
    }
}

/// <summary>Push or pull a face (positive = add material, negative = remove), shortcut Q.</summary>
[Feature("press_pull", "Press Pull", Category = "Modify", Icon = "presspull", Order = 5, Shortcut = "Q", Description = "Push or pull a face: planar faces are extruded or cut, curved faces are offset.")]
public sealed class PressPullFeature : Feature
{
    [Prop("Face", Subtype = PropSubtype.TopoSelection)] public List<BodyTopoRef> Faces { get; set; } = new();
    [Prop("Distance", Subtype = PropSubtype.Distance)] public Expr Distance { get; set; } = "5 mm";

    public override string? MissingInput() => Faces.Count == 0 ? "Select a face." : null;

    public override bool InitFromSelection(Selection selection, EvalState state, Document doc)
    {
        Faces = selection.OfKind(SelKind.Face).Where(s => s.Topo != null).Select(s => new BodyTopoRef(s.Key, s.Topo!.Value)).ToList();
        return Faces.Count > 0;
    }

    /// <summary>
    /// A planar face is extruded (joined) or cut by its own outline, on either kernel. A curved face (a cylinder, a
    /// round, a sphere...) is moved along its normals as with Offset Face, which needs an exact kernel.
    /// </summary>
    public override void Evaluate(EvalContext ctx)
    {
        var d = ctx.Length(Distance, "Distance");
        if (Math.Abs(d) < 1e-9) return;
        foreach (var f in Faces)
        {
            var (body, mesh, idx) = ctx.ResolveTopo(f.BodyKey, f.Topo);
            if (body.Shape == null) throw new FeatureException("Reference bodies cannot be modified.");
            if (mesh.Faces[idx].Kind != SurfaceKind.Plane)
            {
                OffsetFaceFeature.Apply(ctx, new[] { f }, d);
                continue;
            }
            // The face's own outline, extruded along the face plane's normal: outwards and joined when d > 0, inwards
            // and cut when d < 0 (Extrude needs start < end, hence the two argument orders).
            var profile = ctx.Kernel.FaceProfile(body.Shape, idx);
            var w = ctx.ComponentToWorld(body.ComponentId);
            if (!w.IsIdentity) profile = new PlanarProfile(profile.Plane.Transformed(w), profile.Regions);
            var tool = d > 0 ? ctx.Kernel.Extrude(profile, 0, d) : ctx.Kernel.Extrude(profile, d, 0);
            ctx.ApplyOperation(tool, d > 0 ? FeatureOperation.Join : FeatureOperation.Cut, new[] { body.Key });
        }
    }
}

/// <summary>
/// Moves faces of a solid along their normals (Fusion's Offset Face): a positive distance grows the body, a negative one
/// shrinks it, and the faces around the moved ones extend or trim to meet them, so sloped or curved neighbours follow.
/// Works on curved faces (a hole's or a shaft's radius changes); faces tangent to a selected face move with it. Needs
/// an exact kernel.
/// </summary>
[Feature("offset_face", "Offset Face", Category = "Modify", Icon = "offset_face", Order = 6, Description = "Move faces along their normals; the faces around them follow.")]
public sealed class OffsetFaceFeature : Feature
{
    [Prop("Faces", Subtype = PropSubtype.TopoSelection)] public List<BodyTopoRef> Faces { get; set; } = new();
    [Prop("Distance", Subtype = PropSubtype.Distance, Description = "Along the face normals: positive grows the body, negative shrinks it. The rounds beside a flat face go with it and keep their radius.")]
    public Expr Distance { get; set; } = "1 mm";

    public override string? MissingInput() => Faces.Count == 0 ? "Select the faces to offset." : null;

    public override bool InitFromSelection(Selection selection, EvalState state, Document doc)
    {
        Faces = selection.OfKind(SelKind.Face).Where(s => s.Topo != null).Select(s => new BodyTopoRef(s.Key, s.Topo!.Value)).ToList();
        return Faces.Count > 0;
    }

    public override void Evaluate(EvalContext ctx)
    {
        var d = ctx.Length(Distance, "Distance");
        if (Math.Abs(d) < 1e-9) return;
        Apply(ctx, Faces, d);
    }

    /// <summary>Offsets the referenced faces by <paramref name="distance"/>, body by body.</summary>
    internal static void Apply(EvalContext ctx, IEnumerable<BodyTopoRef> faces, double distance)
    {
        if ((ctx.Kernel.Capabilities & KernelCaps.Offset) == 0)
            throw new FeatureException($"Offset Face needs the Tarazed kernel (the {ctx.Kernel.Name} cannot move faces exactly).");
        foreach (var group in faces.GroupBy(f => f.BodyKey))
        {
            var body = ctx.Body(group.Key);
            if (body.Shape == null) throw new FeatureException("Reference bodies cannot be modified.");
            var idx = ctx.ResolveTopos(group.Key, group.Select(f => f.Topo));
            ctx.ReplaceBody(body, ctx.Kernel.OffsetFaces(body.Shape, idx, distance));
        }
    }
}

/// <summary>Boolean between bodies (Fusion Combine).</summary>
[Feature("combine", "Combine", Category = "Modify", Icon = "combine", Order = 50, Description = "Join, cut or intersect bodies.")]
public sealed class CombineFeature : Feature
{
    [Prop("Target Body", Subtype = PropSubtype.BodySelection, Single = true)] public List<string> Target { get; set; } = new();
    [Prop("Tool Bodies", Subtype = PropSubtype.BodySelection)] public List<string> Tools { get; set; } = new();
    [Prop("Operation")] public BooleanOp Operation { get; set; } = BooleanOp.Union;
    [Prop("Keep Tools")] public bool KeepTools { get; set; }

    // ---- following a pattern (v165) ----
    //
    // Tools is a list of body keys, written down when the combine is made. A pattern or mirror makes its copies as
    // bodies, and how many it makes can change afterwards (its count is a parameter, a configuration sets another
    // count). With the keys alone, a count raised from 4 to 8 cut four holes and left four drills lying in the design,
    // without a word; a count lowered made the combine fail on the keys that were gone.
    //
    // So: when the tools picked include EVERY copy a pattern (or mirror) makes at that moment, the combine writes down
    // that pattern's id and from then on takes every copy the pattern makes NOW, whatever their number. When only
    // some of the copies were picked, nothing is written down and the list is used as picked, as before.
    //
    // A design from before v165 has neither property stored: Follow is false, and it computes exactly as it did.
    private bool _follow;
    // Whether Follow was set from outside (a script's argument) and not by the rule: then the rule leaves it alone
    // when the combine is made.
    private bool _followSaid;
    // Target and Tools as they were when the rule last looked, to tell a list changed by hand from one left alone.
    private string? _toolsSeen;

    [Prop("Follow the pattern", ShowIf = "Followed",
        Description = "The tools are every copy the pattern makes, however many that is now. Off: only the bodies in the list.")]
    public bool Follow { get => _follow; set { _follow = value; _followSaid = true; } }

    /// <summary>Ids of the pattern and mirror features all of whose copies are tools, separated by commas; empty when
    /// there is none. Written by <see cref="OnInputs"/>, never by hand.</summary>
    [Prop("Followed Patterns", Hidden = true)] public string Followed { get; set; } = "";

    private IEnumerable<string> FollowedIds() => Followed.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>Whether a body key names a body that feature made: "&lt;id&gt;.&lt;n&gt;" for a copy, and
    /// "&lt;source key&gt;/&lt;id&gt;.&lt;n&gt;" for a lump of a pattern that joins its copies to the source without
    /// their touching it.</summary>
    private static bool MadeBy(string key, string featureId) => key.Split('/').Any(seg => seg.StartsWith(featureId + ".", StringComparison.Ordinal));

    /// <summary>The key of the body a stored entry means: the entry is a key or, from a script, a body's name.</summary>
    private static string? KeyOf(Document doc, EvalState state, string entry) =>
        state.Body(entry)?.Key ?? state.Bodies.FirstOrDefault(b =>
            string.Equals(doc.Bodies.TryGetValue(b.Key, out var m) && m.Name != null ? m.Name : b.DefaultName, entry, StringComparison.OrdinalIgnoreCase))?.Key;

    /// <summary>The pattern and mirror features every copy of which is among the tools (the target may be one of the
    /// copies), in timeline order.</summary>
    private List<string> PatternsWhollyPicked(Document doc, EvalState before)
    {
        var target = Target.Count > 0 ? KeyOf(doc, before, Target[0]) : null;
        var tools = Tools.Select(t => KeyOf(doc, before, t)).Where(k => k != null && k != target).ToHashSet();
        var list = new List<string>();
        foreach (var f in doc.Features.OfType<BodyCopyFeature>())
        {
            var made = before.Bodies.Where(b => b.CreatedBy == f.Id).Select(b => b.Key).ToList();
            if (made.Count > 0 && made.All(k => k == target || tools.Contains(k)) && made.Any(tools.Contains)) list.Add(f.Id);
        }
        return list;
    }

    /// <summary>Applies the rule above: when the combine is made, when its dialog opens on an existing one, and after
    /// each change of its inputs.</summary>
    public override bool OnInputs(Document doc, EvalState before, InputsEvent what)
    {
        string Seen() => string.Join("\n", Target) + "\n|\n" + string.Join("\n", Tools);
        bool changed = false;
        if (what == InputsEvent.Opened)
        {
            // An existing combine opened for editing. If it follows a pattern, its list is brought up to what the
            // pattern makes now, so that what the dialog highlights is what is cut, and taking one copy out of the
            // list by hand is seen as that (not every copy any more: the rule below then stops following).
            if (_follow)
                foreach (var id in FollowedIds())
                {
                    var target = Target.Count > 0 ? KeyOf(doc, before, Target[0]) : null;
                    var made = before.Bodies.Where(b => b.CreatedBy == id && b.Key != target).Select(b => b.Key).ToList();
                    int gone = Tools.RemoveAll(t => MadeBy(t, id) && before.Body(t) == null);
                    var more = made.Where(k => !Tools.Any(t => KeyOf(doc, before, t) == k)).ToList();
                    Tools.AddRange(more);
                    changed |= gone > 0 || more.Count > 0;
                }
        }
        else if (what == InputsEvent.Made || Seen() != _toolsSeen)
        {
            // A new combine, or its target or tools were changed by hand: the rule decides. (A script that said
            // follow=... for a new combine keeps what it said.)
            var followed = string.Join(",", PatternsWhollyPicked(doc, before));
            bool follow = what == InputsEvent.Made && _followSaid ? _follow : followed.Length > 0;
            changed = followed != Followed || follow != _follow;
            Followed = followed; _follow = follow;
        }
        _toolsSeen = Seen();
        return changed;
    }

    public override string? MissingInput() => Target.Count == 0 ? "Select the target body." : Tools.Count == 0 ? "Select tool bodies." : null;

    public override bool InitFromSelection(Selection selection, EvalState state, Document doc)
    {
        var bodies = selection.OfKind(SelKind.Body).Select(s => s.Key).ToList();
        if (bodies.Count == 0) return false;
        Target = new() { bodies[0] };
        Tools = bodies.Skip(1).ToList();
        return true;
    }

    public override void Evaluate(EvalContext ctx)
    {
        var target = ctx.Body(Target[0]);
        if (target.Shape == null) throw new FeatureException("The target is a reference body.");
        List<EvalBody> toolBodies;
        var followed = _follow ? FollowedIds().ToList() : new List<string>();
        if (followed.Count == 0) toolBodies = Tools.Where(t => t != target.Key).Select(ctx.Body).ToList();
        else
        {
            // Following: the listed bodies, without the copies the pattern no longer makes (its count went down, it is
            // suppressed), and with every copy it makes now. A body missing for any other reason is still an error.
            toolBodies = new List<EvalBody>();
            foreach (var t in Tools)
            {
                if (followed.Any(id => MadeBy(t, id)) && ctx.State.Body(t) == null) continue;
                var b = ctx.Body(t);
                if (b.Key != target.Key && !toolBodies.Contains(b)) toolBodies.Add(b);
            }
            foreach (var id in followed)
                foreach (var b in ctx.State.Bodies.Where(b => b.CreatedBy == id && b.Key != target.Key))
                    if (!toolBodies.Contains(b)) toolBodies.Add(b);
            if (toolBodies.Count == 0)
            {
                ctx.Warning("Nothing was combined: the pattern this follows makes no body now.");
                return;
            }
        }
        if (toolBodies.Any(t => t.Shape == null)) throw new FeatureException("A tool is a reference body.");
        // Tools from other components are moved into the target's component coordinates: tool local → world → target
        // local.
        var targetWorld = ctx.ComponentToWorld(target.ComponentId);
        var tools = toolBodies.Select(t =>
        {
            var m = targetWorld.Inverse() * ctx.ComponentToWorld(t.ComponentId);
            return m.IsIdentity ? t.Shape! : ctx.Kernel.Transform(t.Shape!, m);
        }).ToList();
        var result = ctx.Kernel.Boolean(Operation, target.Shape, tools);
        if (!KeepTools) foreach (var t in toolBodies) ctx.RemoveBody(t.Key);
        ctx.With(target, toolBodies, () => ctx.StoreResult(target, result));
    }
}

public enum SplitToolKind
{
    [System.ComponentModel.DataAnnotations.Display(Name = "Sketch Line")] SketchLine,
    Plane,
}

/// <summary>
/// Split bodies into separate bodies (Fusion Split Body). The splitting tool is a sketch line — lines, arcs or splines in
/// one chain, extended straight through the bodies along the sketch's normal and past their ends; a closed chain (a
/// circle, a rectangle) cuts out what is inside it — or a plane.
/// </summary>
[Feature("split_body", "Split Body", Category = "Modify", Icon = "split", Order = 60)]
public sealed class SplitBodyFeature : Feature
{
    // _toolSet records whether Tool was assigned. Newer files store Tool, and it is read before Plane (declaration
    // order), so a stored Tool wins; an older file has only Plane, whose setter then switches the tool to Plane.
    private SplitToolKind _tool = SplitToolKind.SketchLine;
    private bool _toolSet;
    private PlaneRef _plane = PlaneRef.XY;

    [Prop("Bodies", Subtype = PropSubtype.BodySelection)] public List<string> Bodies { get; set; } = new();
    [Prop("Splitting Tool")] public SplitToolKind Tool { get => _tool; set { _tool = value; _toolSet = true; } }
    [Prop("Splitting Line", Subtype = PropSubtype.PathSelection, ShowIf = "Tool=SketchLine",
        Description = "Sketch lines, arcs or splines in one chain: extended through the bodies along the sketch's normal. A closed chain cuts out what is inside it.")]
    public PathRef Line { get; set; } = new();
    /// <summary>The splitting plane. Designs from before the sketch-line tool only stored a plane: setting it without a tool means Plane.</summary>
    [Prop("Splitting Plane", Subtype = PropSubtype.PlaneSelection, ShowIf = "Tool=Plane")]
    public PlaneRef Plane { get => _plane; set { _plane = value; if (!_toolSet) _tool = SplitToolKind.Plane; } }

    public override string? MissingInput() =>
        Bodies.Count == 0 ? "Select bodies to split." : Tool == SplitToolKind.SketchLine && (Line.SketchId == null || Line.CurveIds.Count == 0) ? "Select the sketch line to split with." : null;

    public override bool InitFromSelection(Selection selection, EvalState state, Document doc)
    {
        Bodies = selection.OfKind(SelKind.Body).Select(s => s.Key).ToList();
        var curves = selection.OfKind(SelKind.SketchCurve).ToList();
        if (curves.Count > 0) { Line = new PathRef { SketchId = curves[0].Key, CurveIds = curves.Where(c => c.Key == curves[0].Key).Select(c => c.Index).ToList() }; Tool = SplitToolKind.SketchLine; }
        return Bodies.Count > 0;
    }

    public override void OnCreated(Document doc)
    {
        base.OnCreated(doc);
        // Like Fusion, the sketch used to split is hidden afterwards.
        if (Tool == SplitToolKind.SketchLine && Line.SketchId != null) doc.HiddenItems.Add(Line.SketchId);
    }

    public override void Evaluate(EvalContext ctx)
    {
        List<Curve2d>? curves = null;
        Frame3d frame = Frame3d.XY;
        if (Tool == SplitToolKind.SketchLine)
        {
            if (Line.SketchId == null || Line.CurveIds.Count == 0) throw new FeatureException("Select the sketch line to split with.");
            var sk = ctx.Sketch(Line.SketchId);
            curves = Line.CurveIds.Where(sk.Model.IsCurve).Select(id => sk.Model.ToCurve2d(id)).ToList();
            if (curves.Count == 0) throw new FeatureException("The splitting line was deleted from its sketch.");
            frame = sk.Frame;
        }
        else frame = ctx.ResolvePlane(Plane);
        foreach (var key in Bodies)
        {
            var body = ctx.Body(key);
            if (body.Shape == null) throw new FeatureException("Reference bodies cannot be split.");
            // The sketch frame or plane is world-space; bring it into this body's component coordinates.
            var w = ctx.ComponentToWorld(body.ComponentId).Inverse();
            var local = w.IsIdentity ? frame : frame.Transformed(w);
            var pieces = curves == null ? SplitByPlane(ctx.Kernel, body.Shape, local.Plane) : SplitByCurves(ctx.Kernel, body.Shape, local, curves);
            if (pieces.Count < 2) { ctx.Warning($"The splitting {(curves == null ? "plane" : "line")} does not cut {ctx.BodyName(body)}."); continue; }
            // The first piece keeps the body's key (and so its name and appearance); the others are new bodies, placed as
            // it was (a face picked on one is noted in the frame of the body they were cut from).
            ctx.StoreResult(body, pieces[0]);
            foreach (var lump in pieces.Skip(1)) ctx.AddBody(lump, body.ComponentId).Placed = body.Placed;
        }
    }

    // The positive (normal) side first, so it keeps the body; the negative side may fall apart into several solids. A
    // plane that misses the body leaves one side null: no split.
    private static List<Shape> SplitByPlane(IGeometryKernel kernel, Shape shape, Plane3d plane)
    {
        var (pos, neg) = kernel.Split(shape, plane);
        if (pos == null || neg == null) return new List<Shape>();
        return new List<Shape> { pos }.Concat(kernel.Solids(neg)).ToList();
    }

    /// <summary>
    /// Splits by sketch curves in <paramref name="frame"/> (the shape's own coordinates). One straight line (or collinear
    /// lines) is the plane through it square to the sketch; anything else becomes a tool solid — the region inside a
    /// closed chain, or on one side of an open chain extended past the body — and the pieces are the shape minus the tool
    /// (first: it keeps the body) and the shape within it.
    /// </summary>
    public static List<Shape> SplitByCurves(IGeometryKernel kernel, Shape shape, Frame3d frame, IReadOnlyList<Curve2d> curves)
    {
        if (curves.All(c => c is LineSeg2d) && Collinear(curves.Cast<LineSeg2d>().ToList()) is { } line)
        {
            // The plane contains the line and the sketch normal; its normal is the in-sketch perpendicular Z × dir.
            var dir = frame.VectorAt(line.B - line.A);
            var normal = Vec3d.Cross(frame.ZDir, dir).Normalized();
            return SplitByPlane(kernel, shape, new Plane3d(frame.PointAt(line.A), normal));
        }
        var chain = Chain(curves) ?? throw new FeatureException("The splitting line must be one connected chain of sketch curves.");
        // Extent of the body in the sketch's terms.
        // The 8 bounding-box corners in sketch (u, v, depth) coordinates give the 2D area to cover and the depth range
        // the tool must span along the sketch normal.
        var box = kernel.Bounds(shape);
        var area = Box2d.Empty; double zMin = double.MaxValue, zMax = double.MinValue;
        foreach (var corner in Corners(box))
        {
            var l = frame.ToLocal3(corner);
            area.Add(new Vec2d(l.X, l.Y)); zMin = Math.Min(zMin, l.Z); zMax = Math.Max(zMax, l.Z);
        }
        foreach (var c in chain) area.Add(c.Bounds());
        // Extension length (mm): well past anything in the area, so the extended ends and the closing side lie outside
        // the body.
        double big = 4 * (area.Max - area.Min).Length + 10;
        Loop2d loop;
        if (chain[0].Start.ApproxEquals(chain[^1].End, 1e-6)) loop = new Loop2d(chain);
        else
        {
            // Past both ends along their tangents, then closed round one side, far outside the body.
            var s0 = chain[0].Start; var e0 = chain[^1].End;
            var s1 = s0 - chain[0].TangentAt(0) * big;
            var e1 = e0 + chain[^1].TangentAt(1) * big;
            // Close the loop with a large rectangle on the left of the extended chord s1 → e1 (d rotated +90°).
            var d = (e1 - s1).Normalized();
            var side = new Vec2d(-d.Y, d.X) * (4 * big);
            var segs = new List<Curve2d> { new LineSeg2d(s1, s0) };
            segs.AddRange(chain);
            segs.Add(new LineSeg2d(e0, e1));
            segs.Add(new LineSeg2d(e1, e1 + side));
            segs.Add(new LineSeg2d(e1 + side, s1 + side));
            segs.Add(new LineSeg2d(s1 + side, s1));
            loop = new Loop2d(segs);
            // A chain that curls round so its extensions or the closing rectangle cross it gives no valid region.
            // Polygonised with a chord tolerance scaled to the loop size (at least 1 µm).
            if (SelfIntersects(loop.ToPolygon(Math.Max(1e-3, big * 1e-5))))
                throw new FeatureException("The splitting line folds back on itself: use a closed profile, a straighter line, or a plane.");
        }
        var region = new Region2d(loop).Normalized();
        // Prism through the whole body depth (1 mm extra each side); the body minus it and the body within it are the
        // two sides of the split.
        var tool = kernel.Extrude(new PlanarProfile(frame, region), zMin - 1, zMax + 1);
        var outside = kernel.Solids(kernel.Boolean(BooleanOp.Subtract, shape, new[] { tool }));
        var inside = kernel.Solids(kernel.Boolean(BooleanOp.Intersect, shape, new[] { tool }));
        if (outside.Count == 0 || inside.Count == 0) return new List<Shape>();
        return outside.Concat(inside).ToList();
    }

    private static IEnumerable<Vec3d> Corners(Box3d b)
    {
        for (int i = 0; i < 8; i++)
            yield return new Vec3d((i & 1) == 0 ? b.Min.X : b.Max.X, (i & 2) == 0 ? b.Min.Y : b.Max.Y, (i & 4) == 0 ? b.Min.Z : b.Max.Z);
    }

    /// <summary>The single line covering collinear segments, or null when they are not collinear.</summary>
    private static LineSeg2d? Collinear(List<LineSeg2d> lines)
    {
        // Every end point within 1e-6 mm of the first line (d is a unit vector, so the cross product is the
        // perpendicular distance); the result spans the extreme end points along d.
        var a = lines[0].A; var d = (lines[0].B - a).Normalized();
        if (lines.Any(l => Math.Abs(Vec2d.Cross(d, l.A - a)) > 1e-6 || Math.Abs(Vec2d.Cross(d, l.B - a)) > 1e-6)) return null;
        var ts = lines.SelectMany(l => new[] { Vec2d.Dot(l.A - a, d), Vec2d.Dot(l.B - a, d) }).ToList();
        return new LineSeg2d(a + d * ts.Min(), a + d * ts.Max());
    }

    /// <summary>Orders curves end to end (reversing as needed); null if they don't form one chain.</summary>
    private static List<Curve2d>? Chain(IReadOnlyList<Curve2d> curves)
    {
        const double tol = 1e-6;
        var left = curves.ToList();
        var chain = new List<Curve2d> { left[0] };
        left.RemoveAt(0);
        while (left.Count > 0)
        {
            int i = left.FindIndex(c => c.Start.ApproxEquals(chain[^1].End, tol) || c.End.ApproxEquals(chain[^1].End, tol));
            if (i >= 0) { var c = left[i]; left.RemoveAt(i); chain.Add(c.Start.ApproxEquals(chain[^1].End, tol) ? c : c.Reversed()); continue; }
            i = left.FindIndex(c => c.End.ApproxEquals(chain[0].Start, tol) || c.Start.ApproxEquals(chain[0].Start, tol));
            if (i >= 0) { var c = left[i]; left.RemoveAt(i); chain.Insert(0, c.End.ApproxEquals(chain[0].Start, tol) ? c : c.Reversed()); continue; }
            return null;
        }
        return chain;
    }

    // Brute-force check of every pair of non-adjacent edges of the closed polygon. Two segments properly cross when the
    // end points of each lie strictly on opposite sides of the other (orientation signs differ); touching does not
    // count.
    private static bool SelfIntersects(List<Vec2d> poly)
    {
        int n = poly.Count;
        static double Orient(Vec2d a, Vec2d b, Vec2d c) => Vec2d.Cross(b - a, c - a);
        for (int i = 0; i < n; i++)
        {
            var a = poly[i]; var b = poly[(i + 1) % n];
            for (int j = i + 2; j < n; j++)
            {
                if (i == 0 && j == n - 1) continue; // neighbours through the closing segment
                var c = poly[j]; var d = poly[(j + 1) % n];
                double o1 = Orient(a, b, c), o2 = Orient(a, b, d), o3 = Orient(c, d, a), o4 = Orient(c, d, b);
                if (o1 * o2 < 0 && o3 * o4 < 0) return true;
            }
        }
        return false;
    }
}

public enum MoveType { FreeMove, Rotate }

/// <summary>
/// Move bodies, optionally as a copy (Fusion Move/Copy, shortcut M). One free movement: the handles in the view slide
/// and turn the bodies, and what they do is kept as X/Y/Z distances and X/Y/Z angles about the move's origin (X first,
/// then Y, then Z, each about the world axis through the origin: Blender's XYZ Euler); the numbers can be typed too.
/// The origin is the centre of the bodies until it is put somewhere else (<see cref="Pivot"/>). An Align list lines
/// the bodies up with what stays (<see cref="Align"/>): face to face, hole to hole, point to point.
/// </summary>
/// <remarks>
/// Designs from before the free movement was the only one may hold a move of the other kind, an angle about a picked
/// axis (<see cref="MoveType.Rotate"/>). It is read and worked out as it always was, and its dialog shows its axis and
/// angle; it cannot be made new from the dialog (a script may still ask for it by name).
/// </remarks>
[Feature("move", "Move/Copy", Category = "Modify", Icon = "move", Order = 70, Shortcut = "M")]
public sealed class MoveFeature : Feature, IDialogNote
{
    // Same compatibility scheme as SplitBodyFeature: Type is read before Angle, so a stored Type wins, and only files
    // without one (made before Free Move) let a non-zero Angle switch the type to Rotate.
    private MoveType _type = MoveType.FreeMove;
    private bool _typeSet;
    private Expr _angle = "0 deg";

    [Prop("Bodies", Subtype = PropSubtype.BodySelection)] public List<string> Bodies { get; set; } = new();
    /// <summary>Not offered any more (every move is a free one); kept for the designs and scripts that hold a Rotate.</summary>
    [Prop("Move Type", Hidden = true, Description = "FreeMove (every new move) or Rotate (an older design's angle about an axis).")]
    public MoveType Type { get => _type; set { _type = value; _typeSet = true; } }
    [Prop("X Distance", Subtype = PropSubtype.Distance)] public Expr Dx { get; set; } = "0 mm";
    [Prop("Y Distance", Subtype = PropSubtype.Distance)] public Expr Dy { get; set; } = "0 mm";
    [Prop("Z Distance", Subtype = PropSubtype.Distance)] public Expr Dz { get; set; } = "0 mm";
    [Prop("X Angle", Subtype = PropSubtype.Angle, ShowIf = "Type=FreeMove", Description = "Turn about X through the move's origin (applied first, then Y, then Z).")]
    public Expr Rx { get; set; } = "0 deg";
    [Prop("Y Angle", Subtype = PropSubtype.Angle, ShowIf = "Type=FreeMove", Description = "Turn about Y through the move's origin, after the X angle.")]
    public Expr Ry { get; set; } = "0 deg";
    [Prop("Z Angle", Subtype = PropSubtype.Angle, ShowIf = "Type=FreeMove", Description = "Turn about Z through the move's origin, after the X and Y angles.")]
    public Expr Rz { get; set; } = "0 deg";
    [Prop("Rotation Axis", Subtype = PropSubtype.AxisSelection, ShowIf = "Type=Rotate")] public AxisRef Axis { get; set; } = AxisRef.Z;
    /// <summary>Angle about <see cref="Axis"/>. A non-zero angle given without a move type (files and scripts from before
    /// Free Move) selects Rotate.</summary>
    [Prop("Angle", Subtype = PropSubtype.Angle, ShowIf = "Type=Rotate")]
    public Expr Angle { get => _angle; set { _angle = value; if (!_typeSet && !IsZeroAngle(value.Text)) _type = MoveType.Rotate; } }
    [Prop("Create Copy")] public bool Copy { get; set; }
    /// <summary>The move's origin: the world point (mm, before the move) the handles sit at and the angles turn about;
    /// null = the centre of the bodies' bounding box. The handles keep it at the centre they show while nothing has
    /// been turned, unless it was put somewhere (<see cref="OriginSet"/>).</summary>
    public Vec3d? Pivot { get; set; }
    /// <summary>True once the origin was put somewhere by hand (dragged, snapped or given by a script): it then stays
    /// there, whatever the bodies' centre does.</summary>
    public bool OriginSet { get; set; }
    /// <summary>The origin for a script: "x, y, z" in mm (where the bodies are before the move), or "" for the bodies' centre.</summary>
    [Prop("Origin", Hidden = true, Description = "The point the angles turn about: 'x, y, z' (mm, before the move); empty = the centre of the bodies.")]
    [System.Text.Json.Serialization.JsonIgnore]
    public string Origin
    {
        get => OriginSet && Pivot is { } p ? FormattableString.Invariant($"{p.X:0.######}, {p.Y:0.######}, {p.Z:0.######}") : "";
        set
        {
            if (string.IsNullOrWhiteSpace(value)) { OriginSet = false; Pivot = null; return; }
            var c = value.Trim('(', ')', ' ').Split(',', StringSplitOptions.TrimEntries).Select(x => Rna.Rna.ParseNumberWithUnit(x, Util.UnitKind.Length)).ToArray();
            if (c.Length != 3) throw new ArgumentException("Origin takes three coordinates: x, y, z.");
            Pivot = new Vec3d(c[0], c[1], c[2]); OriginSet = true;
        }
    }

    /// <summary>The Align list: what of the moving bodies lines up with what of the ones that stay. Taken in order.</summary>
    public List<MoveAlign> AlignRows { get; set; } = new();
    /// <summary>The Align list for a script, as words: rows apart by ';', each "face A to B [flip] [offset n]", "hole A
    /// to B [flip]" or "point A to B", a pick being "Body: +Z", "Body: hole near x,y,z", "Body: circle near x,y,z" or
    /// "Body: edge near x,y,z [start|end]". Reading it gives the rows back the same way.</summary>
    [Prop("Align", Hidden = true, Description = "Rows apart by ';': 'face A to B [flip] [offset n]', 'hole A to B [flip]', 'point A to B'; a pick is 'Body: +Z', 'Body: hole near x,y,z', 'Body: circle near x,y,z' or 'Body: edge near x,y,z [start|end]'.")]
    [System.Text.Json.Serialization.JsonIgnore]
    public string Align
    {
        get => AlignGeometry.FormatRows(AlignRows, k => k);
        set => AlignRows = AlignGeometry.ParseRows(value ?? "");
    }

    /// <summary>The move as last worked out (its rows' states, what is left free, where the handles sit); null before the first time.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public MoveSolved? Solved { get; private set; }

    /// <summary>A word under the inputs: what an older Rotate move is, and which rows of the Align list do not hold.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string? DialogNote
    {
        get
        {
            if (Type == MoveType.Rotate) return "An older move: a turn about an axis, then the distances. It stays as it was made.";
            return null;
        }
    }

    // True for literal zero angles such as "0", "-0.0 deg", ".0", "0°" or "0 rad"; any expression counts as non-zero.
    private static bool IsZeroAngle(string text) =>
        System.Text.RegularExpressions.Regex.IsMatch(text, @"^\s*[-+]?(0+\.?0*|\.0+)\s*(deg|°|rad)?\s*$");

    public override string? MissingInput() => Bodies.Count == 0 ? "Select bodies to move." : null;

    public override bool InitFromSelection(Selection selection, EvalState state, Document doc)
    {
        Bodies = selection.OfKind(SelKind.Body).Select(s => s.Key).ToList();
        return Bodies.Count > 0;
    }

    /// <summary>Free Move rotation for X/Y/Z angles (radians): X, then Y, then Z, each about the world axis (R = Rz·Ry·Rx).</summary>
    public static Quatd FreeRotation(double x, double y, double z) =>
        Quatd.FromAxisAngle(Vec3d.UnitZ, z) * Quatd.FromAxisAngle(Vec3d.UnitY, y) * Quatd.FromAxisAngle(Vec3d.UnitX, x);

    /// <summary>
    /// X/Y/Z angles (radians) of rotation <paramref name="q"/> (inverse of <see cref="FreeRotation"/>), choosing of the two
    /// solutions and their whole turns the one nearest the previous angles, so values change smoothly while a handle ring is
    /// dragged (and keep e.g. 270° rather than jumping to −90°). At ±90° about Y only X+Z or X−Z is defined; X is kept.
    /// </summary>
    public static (double X, double Y, double Z) FreeAngles(Quatd q, double x0, double y0, double z0)
    {
        var ex = q.Rotate(Vec3d.UnitX); var ey = q.Rotate(Vec3d.UnitY); var ez = q.Rotate(Vec3d.UnitZ);
        // Matrix columns: ex = (m00, m10, m20), ey = (m01, m11, m21), ez = (m02, m12, m22).
        // Standard Z·Y·X Euler extraction: m20 = -sin y, m00 = cos y cos z, m10 = cos y sin z, m21 = cos y sin x, m22 =
        // cos y cos x. cy = |cos y|; near zero (gimbal lock, y = ±90°) X and Z turn about the same axis.
        var cy = Math.Sqrt(ex.X * ex.X + ex.Y * ex.Y);
        double y = Math.Atan2(-ex.Z, cy), x, z;
        if (cy > 1e-9)
        {
            x = Math.Atan2(ey.Z, ez.Z);
            z = Math.Atan2(ex.Y, ex.X);
        }
        else
        {
            x = x0;
            z = -ex.Z < 0 ? Math.Atan2(-ey.X, ey.Y) - x : x - Math.Atan2(ey.X, ey.Y);
            return (x, Near(y, y0), Near(z, z0));
        }
        // (x + π, π − y, z + π) is the other angle triple giving the same rotation; pick whichever is closer.
        var a = (Near(x, x0), Near(y, y0), Near(z, z0));
        var b = (Near(x + Math.PI, x0), Near(Math.PI - y, y0), Near(z + Math.PI, z0));
        double Cost((double X, double Y, double Z) v) => Math.Abs(v.X - x0) + Math.Abs(v.Y - y0) + Math.Abs(v.Z - z0);
        return Cost(b) < Cost(a) - 1e-9 ? b : a;
    }

    /// <summary><paramref name="a"/> plus whole turns, nearest <paramref name="to"/>.</summary>
    private static double Near(double a, double to) => a + 2 * Math.PI * Math.Round((to - a) / (2 * Math.PI));

    /// <summary>Centre of the bodies' bounding box (world) before this move.</summary>
    public Vec3d DefaultPivot(EvalContext ctx) => BodiesBox(ctx) is { IsEmpty: false } box ? box.Center : Vec3d.Zero;

    private Box3d BodiesBox(EvalContext ctx)
    {
        var box = Box3d.Empty;
        foreach (var key in Bodies)
        {
            var body = ctx.Body(key);
            if (body.Shape == null) continue;
            box.Add(ctx.Kernel.Bounds(body.Shape).Transformed(ctx.ComponentToWorld(body.ComponentId)));
        }
        return box;
    }

    /// <summary>
    /// The move as one world-space matrix (points are multiplied on the right, so the rightmost factor acts first).
    /// An older Rotate: turn about the axis, then translate. Otherwise: shift the origin to zero, turn, shift back,
    /// then translate; and with an Align list, the rows first, then that on top, then the rows again (see
    /// <see cref="AlignSolver"/>).
    /// </summary>
    public Mat4d WorldTransform(EvalContext ctx)
    {
        var t = Mat4d.Translate(ctx.Length(Dx), ctx.Length(Dy), ctx.Length(Dz));
        if (Type == MoveType.Rotate)
        {
            var a = ctx.ResolveAxis(Axis);
            var ang = ctx.Angle(Angle);
            var whole = Math.Abs(ang) > 1e-12 ? t * Mat4d.RotateAbout(a.Origin, a.Direction, ang) : t;
            Solved = new MoveSolved(whole, Mat4d.Identity, Pivot ?? Vec3d.Zero, Array.Empty<AlignRowState>(), new MoveFreedom(MoveFreedom.All.Slide, 0, Vec3d.UnitZ));
            return whole;
        }
        double x = ctx.Angle(Rx), y = ctx.Angle(Ry), z = ctx.Angle(Rz);
        bool turned = !(Math.Abs(x) < 1e-12 && Math.Abs(y) < 1e-12 && Math.Abs(z) < 1e-12);
        if (AlignRows.Count == 0)
        {
            // (Exactly as before there were rows: nothing made before may come out differently.)
            if (!turned)
            {
                Solved = new MoveSolved(t, Mat4d.Identity, Pivot ?? Vec3d.Zero, Array.Empty<AlignRowState>(), MoveFreedom.All);
                return t;
            }
            var p = Pivot ?? DefaultPivot(ctx);
            var m = t * Mat4d.Translate(p) * FreeRotation(x, y, z).ToMatrix() * Mat4d.Translate(-p);
            Solved = new MoveSolved(m, Mat4d.Identity, p, Array.Empty<AlignRowState>(), MoveFreedom.All);
            return m;
        }
        return Aligned(ctx, new Vec3d(ctx.Length(Dx), ctx.Length(Dy), ctx.Length(Dz)), FreeRotation(x, y, z));
    }

    /// <summary>The move with an Align list.</summary>
    private Mat4d Aligned(EvalContext ctx, Vec3d shift, Quatd turn)
    {
        var rows = new AlignRow?[AlignRows.Count];
        var notes = new string?[AlignRows.Count];
        string? lost = null; var lostAt = new HashSet<int>();
        for (int i = 0; i < AlignRows.Count; i++)
        {
            var a = AlignRows[i];
            if (a.Moving == null || a.Fixed == null) { notes[i] = a.Moving == null ? "Pick on the body being moved." : "Pick on a body that stays."; continue; }
            try
            {
                // The first pick must be on a body this move moves, the second on one it leaves.
                bool movingMoves = AlignGeometry.BodyOf(ctx, a.Moving) is { } mb && Bodies.Contains(mb.Key);
                bool fixedMoves = AlignGeometry.BodyOf(ctx, a.Fixed) is { } fb && Bodies.Contains(fb.Key);
                var me = AlignGeometry.Resolve(ctx, a.Moving, a.Kind, out var problem1);
                var fe = AlignGeometry.Resolve(ctx, a.Fixed, a.Kind, out var problem2);
                if (!movingMoves) { notes[i] = "Its first pick is not on a body being moved."; continue; }
                if (fixedMoves) { notes[i] = "Its second pick is on a moving body."; continue; }
                if (me is not { } m1 || fe is not { } f1) { notes[i] = Sentence(problem1 ?? problem2 ?? "that pick does not suit"); continue; }
                if (m1.Shape != f1.Shape) { notes[i] = a.Kind == AlignKind.FaceToFace ? "Pick two flat faces, or two round ones." : "The two picks are not of a kind."; continue; }
                rows[i] = new AlignRow(m1.Shape, m1, f1, a.Flip, a.Kind == AlignKind.FaceToFace && m1.Shape == AlignShape.Plane ? a.Offset : 0);
            }
            catch (FeatureException ex)
            {
                // A pick that is gone: the row is marked, and the feature fails below like any feature with a lost reference.
                notes[i] = "A pick of this row is lost: pick again."; lostAt.Add(i);
                lost ??= $"Align {i + 1} ({MoveAlign.Label(a.Kind)}): {ex.Message}";
            }
        }
        var box = BodiesBox(ctx);
        var pivot = Pivot ?? (box.IsEmpty ? Vec3d.Zero : box.Center);
        var (onlyRows, final, states, freedom) = AlignSolver.Solve(rows, notes,
            s => Rigid.Shift(shift) * Rigid.About(s.Point(pivot), turn) * s, pivot, box.IsEmpty ? 1 : Math.Max(1, box.Diagonal));
        for (int i = 0; i < states.Length; i++)
        {
            if (lostAt.Contains(i)) states[i] = states[i] with { Lost = true };
            else if (!states[i].Met) ctx.Warning($"Align {i + 1} ({MoveAlign.Label(AlignRows[i].Kind)}) does not hold: {states[i].Message}");
        }
        var whole = final.ToMatrix();
        Solved = new MoveSolved(whole, onlyRows.ToMatrix(), pivot, states, freedom);
        if (lost != null) throw new FeatureException(lost);
        return whole;
    }

    private static string Sentence(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..] + (s.EndsWith('.') ? "" : ".");

    public override void Evaluate(EvalContext ctx)
    {
        var m = WorldTransform(ctx);
        foreach (var key in Bodies)
        {
            var body = ctx.Body(key);
            if (body.Shape == null) throw new FeatureException("Reference bodies cannot be moved; move their component instead.");
            // Same move expressed in the body's component coordinates: local → world (w), move (m), back (w⁻¹).
            var w = ctx.ComponentToWorld(body.ComponentId);
            var local = w.Inverse() * m * w;
            var moved = ctx.Kernel.Transform(body.Shape, local);
            if (Copy) ctx.AddBodyCopy(body, moved, local); else ctx.ReplaceBodyMoved(body, moved, local);
        }
    }
}

public enum ScaleType { Uniform, NonUniform }

/// <summary>Scale bodies about a point: by one factor, or by a factor of its own along each of X, Y and Z (Fusion Scale).</summary>
[Feature("scale", "Scale", Category = "Modify", Icon = "scale", Order = 80)]
public sealed class ScaleFeature : Feature
{
    [Prop("Bodies", Subtype = PropSubtype.BodySelection)] public List<string> Bodies { get; set; } = new();
    [Prop("Point")] public Vec3d Point { get; set; }
    [Prop("Scale Type")] public ScaleType Type { get; set; } = ScaleType.Uniform;
    [Prop("Scale Factor", Min = 1e-6, ShowIf = "Type=Uniform")] public Expr Factor { get; set; } = "1";
    [Prop("X Scale", Min = 1e-6, ShowIf = "Type=NonUniform", Description = "Factor along the design's X axis.")] public Expr FactorX { get; set; } = "1";
    [Prop("Y Scale", Min = 1e-6, ShowIf = "Type=NonUniform", Description = "Factor along the design's Y axis.")] public Expr FactorY { get; set; } = "1";
    [Prop("Z Scale", Min = 1e-6, ShowIf = "Type=NonUniform", Description = "Factor along the design's Z axis.")] public Expr FactorZ { get; set; } = "1";

    public override string? MissingInput() => Bodies.Count == 0 ? "Select bodies to scale." : null;

    public override bool InitFromSelection(Selection selection, EvalState state, Document doc)
    {
        Bodies = selection.OfKind(SelKind.Body).Select(s => s.Key).ToList();
        return Bodies.Count > 0;
    }

    public override void Evaluate(EvalContext ctx)
    {
        // One factor, or one for each axis of the design (world X, Y, Z). With unequal factors nothing round stays
        // round: a hole becomes an ellipse, a ball an ellipsoid. The faces and edges stay the same ones.
        Vec3d by;
        if (Type == ScaleType.Uniform)
        {
            var s = ctx.Number(Factor, "Scale factor");
            if (s <= 0) throw new FeatureException("Scale factor must be positive.");
            by = new Vec3d(s, s, s);
        }
        else
        {
            by = new Vec3d(ctx.Number(FactorX, "X scale"), ctx.Number(FactorY, "Y scale"), ctx.Number(FactorZ, "Z scale"));
            if (by.X <= 0 || by.Y <= 0 || by.Z <= 0) throw new FeatureException("Scale factors must be positive.");
        }
        // About Point (world, mm), which stays fixed.
        var m = Mat4d.Translate(Point) * Mat4d.Scale(by) * Mat4d.Translate(-Point);
        foreach (var key in Bodies)
        {
            var body = ctx.Body(key);
            if (body.Shape == null) throw new FeatureException("Reference bodies cannot be scaled.");
            var w = ctx.ComponentToWorld(body.ComponentId);
            var local = w.Inverse() * m * w;
            ctx.ReplaceBodyMoved(body, ctx.Kernel.Transform(body.Shape, local), local);
        }
    }
}

/// <summary>Remove bodies from the design at this point in the timeline.</summary>
[Feature("remove", "Remove", Category = "Modify", Icon = "remove", Order = 90)]
public sealed class RemoveFeature : Feature
{
    [Prop("Bodies", Subtype = PropSubtype.BodySelection)] public List<string> Bodies { get; set; } = new();
    public override string? MissingInput() => Bodies.Count == 0 ? "Select bodies to remove." : null;
    public override bool InitFromSelection(Selection selection, EvalState state, Document doc)
    {
        Bodies = selection.OfKind(SelKind.Body).Select(s => s.Key).ToList();
        return Bodies.Count > 0;
    }
    public override void Evaluate(EvalContext ctx)
    {
        // ctx.Body throws for a body that does not exist here, so a stale selection shows as an error.
        foreach (var key in Bodies) { ctx.Body(key); ctx.RemoveBody(key); }
    }
}

public enum PatternOperation { NewBody, Join }

/// <summary>Base for body copy features (mirror, patterns).</summary>
public abstract class BodyCopyFeature : Feature
{
    [Prop("Bodies", Subtype = PropSubtype.BodySelection, Order = -50)] public List<string> Bodies { get; set; } = new();
    [Prop("Operation", Order = 50)] public PatternOperation Operation { get; set; } = PatternOperation.NewBody;

    public override string? MissingInput() => Bodies.Count == 0 ? "Select bodies." : null;

    public override bool InitFromSelection(Selection selection, EvalState state, Document doc)
    {
        Bodies = selection.OfKind(SelKind.Body).Select(s => s.Key).ToList();
        return Bodies.Count > 0;
    }

    /// <summary>Places transformed copies (world transforms) of each source body.</summary>
    protected void PlaceCopies(EvalContext ctx, IReadOnlyList<Mat4d> worldTransforms)
    {
        foreach (var key in Bodies)
        {
            var body = ctx.Body(key);
            if (body.Shape == null) throw new FeatureException("Reference bodies cannot be copied.");
            var w = ctx.ComponentToWorld(body.ComponentId);
            var locals = worldTransforms.Select(m => w.Inverse() * m * w).ToList();
            var copies = locals.Select(l => ctx.Kernel.Transform(body.Shape, l)).ToList();
            if (copies.Count == 0) continue;
            // Join unions the copies into the source body; New Body adds each copy as its own body, keeping the
            // source's imported colours and appearance.
            if (Operation == PatternOperation.Join)
                ctx.StoreResult(body, ctx.Kernel.Boolean(BooleanOp.Union, body.Shape, copies));
            else
                for (int i = 0; i < copies.Count; i++) ctx.AddBodyCopy(body, copies[i], locals[i]);
        }
    }
}

[Feature("mirror", "Mirror", Category = "Create", Icon = "mirror", Order = 70, Description = "Mirror bodies about a plane.")]
public sealed class MirrorFeature : BodyCopyFeature
{
    [Prop("Mirror Plane", Subtype = PropSubtype.PlaneSelection)] public PlaneRef Plane { get; set; } = PlaneRef.YZ;

    public override void Evaluate(EvalContext ctx)
    {
        var p = ctx.ResolvePlane(Plane);
        // Reflection through the plane (point p.Origin, normal p.ZDir); the original stays, one mirrored copy is added.
        PlaceCopies(ctx, new[] { Mat4d.Mirror(p.Origin, p.ZDir) });
    }
}

[Feature("rectangular_pattern", "Rectangular Pattern", Category = "Create", Icon = "pattern_rect", Order = 80)]
public sealed class RectangularPatternFeature : BodyCopyFeature
{
    [Prop("Direction 1", Subtype = PropSubtype.AxisSelection)] public AxisRef Direction1 { get; set; } = AxisRef.X;
    [Prop("Quantity 1", Subtype = PropSubtype.Count)] public Expr Count1 { get; set; } = "3";
    [Prop("Spacing 1", Subtype = PropSubtype.Distance)] public Expr Spacing1 { get; set; } = "20 mm";
    [Prop("Use Direction 2")] public bool UseDirection2 { get; set; }
    [Prop("Direction 2", Subtype = PropSubtype.AxisSelection, ShowIf = "UseDirection2")] public AxisRef Direction2 { get; set; } = AxisRef.Y;
    [Prop("Quantity 2", Subtype = PropSubtype.Count, ShowIf = "UseDirection2")] public Expr Count2 { get; set; } = "2";
    [Prop("Spacing 2", Subtype = PropSubtype.Distance, ShowIf = "UseDirection2")] public Expr Spacing2 { get; set; } = "20 mm";
    [Prop("Symmetric")] public bool Symmetric { get; set; }

    public override void Evaluate(EvalContext ctx)
    {
        var d1 = ctx.ResolveAxis(Direction1).Direction; int n1 = ctx.Count(Count1); var s1 = ctx.Length(Spacing1);
        var d2 = UseDirection2 ? ctx.ResolveAxis(Direction2).Direction : Vec3d.Zero;
        int n2 = UseDirection2 ? ctx.Count(Count2) : 1; var s2 = UseDirection2 ? ctx.Length(Spacing2) : 0;
        // Symmetric (Fusion): the quantity applies on both sides of the original.
        int lo1 = Symmetric ? -(n1 - 1) : 0, lo2 = Symmetric && UseDirection2 ? -(n2 - 1) : 0;
        // Grid of translations i·s1 along d1 plus j·s2 along d2 (only the direction of each axis is used); (0, 0) is
        // the original itself and is skipped.
        var list = new List<Mat4d>();
        for (int i = lo1; i < n1; i++)
            for (int j = lo2; j < n2; j++)
            {
                if (i == 0 && j == 0) continue;
                list.Add(Mat4d.Translate(d1 * (i * s1) + d2 * (j * s2)));
            }
        PlaceCopies(ctx, list);
    }
}

[Feature("circular_pattern", "Circular Pattern", Category = "Create", Icon = "pattern_circ", Order = 81)]
public sealed class CircularPatternFeature : BodyCopyFeature
{
    [Prop("Axis", Subtype = PropSubtype.AxisSelection)] public AxisRef Axis { get; set; } = AxisRef.Z;
    [Prop("Quantity", Subtype = PropSubtype.Count)] public Expr Count { get; set; } = "6";
    [Prop("Total Angle", Subtype = PropSubtype.Angle)] public Expr TotalAngle { get; set; } = "360 deg";

    public override void Evaluate(EvalContext ctx)
    {
        var a = ctx.ResolveAxis(Axis);
        var n = ctx.Count(Count);
        var total = ctx.Angle(TotalAngle);
        // A full circle spaces n instances evenly (n gaps, the last does not land on the original); a partial angle
        // puts the first and last instances at its two ends (n - 1 gaps).
        var full = Math.Abs(Math.Abs(total) - MathX.TwoPi) < 1e-9;
        var step = full ? total / n : (n > 1 ? total / (n - 1) : 0);
        var list = new List<Mat4d>();
        for (int i = 1; i < n; i++) list.Add(Mat4d.RotateAbout(a.Origin, a.Direction, step * i));
        PlaceCopies(ctx, list);
    }
}
