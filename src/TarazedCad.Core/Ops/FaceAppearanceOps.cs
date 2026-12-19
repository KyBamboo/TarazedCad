using TarazedCad.Core.Data;
using TarazedCad.Core.Eval;
using TarazedCad.Core.RenderBridge;
using TarazedCad.Core.Rna;
using TarazedCad.Geometry;
using TarazedCad.Imaging;
using TarazedCad.Mathematics;

namespace TarazedCad.Core.Ops;

// ============================== appearance on single faces ==============================

/// <summary>Shared by the face appearance and face selection operators: which faces an operator is about.</summary>
public static class FaceArgs
{
    /// <summary>
    /// The faces named in <paramref name="faces"/> ("Body1:12": a body's key or name, a colon, the face's number), or
    /// when the list is empty the selected faces. Each as body key and face number; null with <paramref name="error"/>
    /// set when a name is wrong.
    /// </summary>
    public static List<(string Body, int Face)>? Resolve(OpContext ctx, IReadOnlyList<string> faces, out string? error)
    {
        error = null;
        var s = ctx.Session;
        if (faces.Count == 0)
            return ctx.Selection.OfKind(SelKind.Face).Where(i => s.State.Body(i.Key) != null).Select(i => (i.Key, i.Index)).Distinct().ToList();
        var list = new List<(string, int)>();
        foreach (var text in faces)
        {
            int colon = text.LastIndexOf(':');
            if (colon <= 0 || !int.TryParse(text[(colon + 1)..].Trim(), out int index)) { error = $"'{text}' is not a face: write a body and a face number, as in Body1:12."; return null; }
            var key = SelectItemOp.ResolveKey(ctx, text[..colon].Trim());
            var b = s.State.Body(key);
            if (b == null) { error = $"No body '{text[..colon].Trim()}'."; return null; }
            int count = b.Mesh(s.Kernel, s.Evaluator.Tessellation).Faces.Count;
            if (index < 0 || index >= count) { error = $"{(ctx.Doc.Bodies.TryGetValue(key, out var bm) && bm.Name != null ? bm.Name : b.DefaultName)} has faces 0 to {count - 1}."; return null; }
            list.Add((key, index));
        }
        return list.Distinct().ToList();
    }

    /// <summary>A colour written as #RRGGBB (or RRGGBB), or by the name of one of the swatches ("Sheet Blue");
    /// null when the text is neither.</summary>
    public static ColorRgba? Colour(string text)
    {
        var named = FaceAppearance.Colours.FirstOrDefault(c => c.Name.Equals(text.Trim(), StringComparison.OrdinalIgnoreCase));
        var t = (named.Hex ?? text).Trim().TrimStart('#');
        if (t.Length != 6 || !t.All(Uri.IsHexDigit)) return null;
        return ColorRgba.FromHex(t);
    }

    /// <summary>What is said when a colour is not one.</summary>
    public static string NotAColour(string text) =>
        $"'{text}' is not a colour: write it as #RRGGBB, or one of {string.Join(", ", FaceAppearance.Colours.Select(c => c.Name))}.";
}

[Operator("body.face_appearance", "Set Face Appearance", Description = "Paint single faces of a body: a material from the library, a plain colour (#RRGGBB), or a material tinted by a colour. Faces as \"Body1:12\"; with none named, the selected faces.", Icon = "appearance")]
public sealed class FaceAppearanceOp : Operator
{
    [Prop("Faces")] public List<string> Faces { get; set; } = new();
    [Prop("Material", Subtype = PropSubtype.Material)] public string Material { get; set; } = "";
    [Prop("Color", Description = "A plain colour as #RRGGBB or by name (Sheet Blue, Sheet Orange, White, Red …); with a material, its tint.")] public string Color { get; set; } = "";

    public override OpStatus Execute(OpContext ctx)
    {
        var s = ctx.Session;
        var faces = FaceArgs.Resolve(ctx, Faces, out var error);
        if (faces == null) return Fail(ctx, error!);
        if (faces.Count == 0) return Fail(ctx, "Select the faces to paint first (or name them, as in Body1:12).");
        if (Material.Length == 0 && Color.Length == 0) return Fail(ctx, "Give a material, a colour (#RRGGBB), or both.");
        if (Material.Length > 0 && Rendering.MaterialLibrary.All.All(m => m.Name != Material)) return Fail(ctx, $"Unknown material '{Material}'.");
        ColorRgba? colour = null;
        if (Color.Length > 0 && (colour = FaceArgs.Colour(Color)) == null) return Fail(ctx, FaceArgs.NotAColour(Color));
        foreach (var g in faces.GroupBy(f => f.Body))
        {
            var b = s.State.Body(g.Key)!;
            var mesh = b.Mesh(s.Kernel, s.Evaluator.Tessellation);
            var meta = ctx.Doc.Meta(g.Key);
            var painted = FaceAppearance.For(ctx.Doc, b, mesh);
            // Paint already on these faces goes (the new paint replaces it, it does not pile up underneath). A paint
            // that covers several faces now (the face was cut in two) goes when any of them is painted again.
            var again = g.Select(f => f.Face).ToHashSet();
            var keep = new List<FacePaint>();
            if (meta.FacePaint != null)
                for (int i = 0; i < meta.FacePaint.Count; i++)
                    if (painted == null || i >= painted.UserFaces.Count || !painted.UserFaces[i].Any(again.Contains)) keep.Add(meta.FacePaint[i]);
            foreach (var f in again.OrderBy(f => f)) keep.Add(FaceAppearance.Make(mesh, f, Material.Length > 0 ? Material : null, colour));
            // (a new list every time: the list's identity is how a changed paint is told from the same one)
            meta.FacePaint = keep;
        }
        s.Ui?.Redraw();
        return OpStatus.Finished;
    }
    public override string UndoLabel => "Face Appearance";
}

[Operator("body.clear_face_appearance", "Clear Face Appearance", Description = "Take the paint off single faces: the named or selected faces; or, with bodies named or selected, all of a body's face paint, or only the paint called by 'paint' (\"Gold\", \"#FAA84D\", \"not found\").", Icon = "appearance")]
public sealed class ClearFaceAppearanceOp : Operator
{
    [Prop("Faces")] public List<string> Faces { get; set; } = new();
    [Prop("Bodies")] public List<string> Bodies { get; set; } = new();
    [Prop("Paint", Description = "Only this paint, by its name in the Appearance section; \"not found\" = paint whose face is gone.")] public string Paint { get; set; } = "";

    public override OpStatus Execute(OpContext ctx)
    {
        var s = ctx.Session;
        int removed = 0;
        if (Bodies.Count > 0 || (Faces.Count == 0 && !ctx.Selection.OfKind(SelKind.Face).Any()))
        {
            // Whole bodies: named, else selected.
            var keys = Bodies.Count > 0 ? Bodies.Select(b => SelectItemOp.ResolveKey(ctx, b)).ToList() : ctx.Selection.OfKind(SelKind.Body).Select(i => i.Key).Distinct().ToList();
            if (keys.Count == 0) return Fail(ctx, "Select painted faces or a body first.");
            foreach (var k in keys)
            {
                var b = s.State.Body(k);
                if (!ctx.Doc.Bodies.TryGetValue(k, out var meta) || meta.FacePaint is not { Count: > 0 } list) continue;
                if (Paint.Length == 0) { removed += list.Count; meta.FacePaint = null; continue; }
                var painted = b != null ? FaceAppearance.For(ctx.Doc, b, b.Mesh(s.Kernel, s.Evaluator.Tessellation)) : null;
                bool lost = Paint.Equals("not found", StringComparison.OrdinalIgnoreCase);
                var keep = new List<FacePaint>();
                for (int i = 0; i < list.Count; i++)
                {
                    bool found = painted != null && i < painted.UserFaces.Count && painted.UserFaces[i].Length > 0;
                    bool go = lost ? !found : found && list[i].Label.Equals(Paint, StringComparison.OrdinalIgnoreCase);
                    if (go) removed++; else keep.Add(list[i]);
                }
                meta.FacePaint = keep.Count > 0 ? keep : null;
            }
        }
        else
        {
            var faces = FaceArgs.Resolve(ctx, Faces, out var error);
            if (faces == null) return Fail(ctx, error!);
            foreach (var g in faces.GroupBy(f => f.Body))
            {
                var b = s.State.Body(g.Key)!;
                if (!ctx.Doc.Bodies.TryGetValue(g.Key, out var meta) || meta.FacePaint is not { Count: > 0 } list) continue;
                var painted = FaceAppearance.For(ctx.Doc, b, b.Mesh(s.Kernel, s.Evaluator.Tessellation));
                if (painted == null) continue;
                var want = g.Select(f => f.Face).ToHashSet();
                var keep = new List<FacePaint>();
                for (int i = 0; i < list.Count; i++)
                {
                    if (i < painted.UserFaces.Count && painted.UserFaces[i].Any(want.Contains)) removed++; else keep.Add(list[i]);
                }
                meta.FacePaint = keep.Count > 0 ? keep : null;
            }
        }
        if (removed == 0) return Fail(ctx, "There is no face paint there to take off.");
        s.Ui?.Redraw();
        return OpStatus.Finished;
    }
    public override string UndoLabel => "Clear Face Appearance";
}

[Operator("body.color", "Set Body Colour", Description = "Give whole bodies a plain colour (#RRGGBB) in place of a material; an empty colour takes it off again.", Icon = "appearance")]
public sealed class BodyColorOp : Operator
{
    [Prop("Bodies")] public List<string> Bodies { get; set; } = new();
    [Prop("Color")] public string Color { get; set; } = "";

    public override OpStatus Execute(OpContext ctx)
    {
        var keys = Bodies.Count > 0 ? Bodies.Select(b => SelectItemOp.ResolveKey(ctx, b)).ToList() : ctx.Selection.OfKind(SelKind.Body).Select(i => i.Key).Distinct().ToList();
        if (keys.Count == 0) return Fail(ctx, "Select a body first.");
        ColorRgba? colour = null;
        if (Color.Length > 0 && (colour = FaceArgs.Colour(Color)) == null) return Fail(ctx, FaceArgs.NotAColour(Color));
        foreach (var k in keys)
        {
            if (ctx.Session.State.Body(k) == null) return Fail(ctx, $"No body '{k}'.");
            var meta = ctx.Doc.Meta(k);
            // A plain colour stands in place of a material (RenderService.MaterialFor draws it as satin paint).
            meta.Color = colour;
            if (colour != null) meta.Material = null;
        }
        ctx.Session.Ui?.Redraw();
        return OpStatus.Finished;
    }
    public override string UndoLabel => "Body Colour";
}

// ============================== picking many faces at once ==============================

/// <summary>What the two face selection helpers share: the seed faces and adding the found faces to the selection.</summary>
public abstract class SelectFacesLikeOp : Operator
{
    [Prop("Faces", Description = "The faces to start from, as \"Body1:12\"; with none named, the selected faces.")] public List<string> Faces { get; set; } = new();

    /// <summary>The faces of <paramref name="mesh"/> that go with <paramref name="seed"/> (the seed itself included).</summary>
    protected abstract IEnumerable<int> Like(ShapeMesh mesh, int seed);

    public override OpStatus Execute(OpContext ctx)
    {
        var s = ctx.Session;
        var seeds = FaceArgs.Resolve(ctx, Faces, out var error);
        if (seeds == null) return Fail(ctx, error!);
        if (seeds.Count == 0) return Fail(ctx, "Select a face first (or name one, as in Body1:12).");
        var add = new List<SelItem>();
        foreach (var g in seeds.GroupBy(f => f.Body))
        {
            var mesh = s.State.Body(g.Key)!.Mesh(s.Kernel, s.Evaluator.Tessellation);
            var all = new SortedSet<int>();
            foreach (var (_, seed) in g) foreach (var f in Like(mesh, seed)) all.Add(f);
            add.AddRange(all.Select(f => new SelItem(SelKind.Face, g.Key, f, TopoRef.Face(mesh, f))));
        }
        // The found faces join the selection (the seeds are among them; whatever else was selected stays).
        foreach (var item in add) if (!ctx.Selection.Items.Any(i => i.SameTarget(item))) ctx.Selection.Add(item);
        ctx.Report(ReportLevel.Info, $"{add.Count} face{(add.Count == 1 ? "" : "s")} selected.");
        return OpStatus.Finished;
    }
}

[Operator("select.smooth_faces", "Select Smooth Run", Description = "Add to the selection every face that joins on smoothly from the selected faces, face after face: a pipe's straights and bends, a rounded edge's whole run.", Icon = "select", Flags = OpFlags.None)]
public sealed class SelectSmoothFacesOp : SelectFacesLikeOp
{
    protected override IEnumerable<int> Like(ShapeMesh mesh, int seed) => FaceRuns.Smooth(mesh, seed);
}

[Operator("select.similar_faces", "Select Similar Faces", Description = "Add to the selection every face of the same body that is the same kind and size as a selected face: all the dimples, all the holes of one size, all the triangles of the dents.", Icon = "select", Flags = OpFlags.None)]
public sealed class SelectSimilarFacesOp : SelectFacesLikeOp
{
    protected override IEnumerable<int> Like(ShapeMesh mesh, int seed) => FaceRuns.Similar(mesh, seed);
}

/// <summary>Faces that go together on a tessellation: smooth runs and faces alike.</summary>
public static class FaceRuns
{
    /// <summary>
    /// The faces reached from <paramref name="seed"/> by going from face to face across edges where the two faces
    /// meet smoothly (their surfaces have the same normal along the edge, within about two degrees).
    /// </summary>
    public static List<int> Smooth(ShapeMesh mesh, int seed)
    {
        // The corners of each face's triangles with their normals: a face's normal at a point of one of its edges is
        // the normal of its nearest corner (the edge's points are corners of the tessellation).
        var corners = new List<int>[mesh.Faces.Count];
        for (int f = 0; f < corners.Length; f++) corners[f] = new List<int>();
        for (int t = 0; t < mesh.TriangleCount && t < mesh.TriangleFace.Count; t++)
        {
            int f = mesh.TriangleFace[t];
            if (f < 0 || f >= corners.Length) continue;
            for (int k = 0; k < 3; k++) corners[f].Add(mesh.Indices[3 * t + k]);
        }
        Vec3d? NormalAt(int face, Vec3d p)
        {
            int best = -1; double bd = double.MaxValue;
            foreach (var i in corners[face])
            {
                double d = (mesh.Positions[i] - p).LengthSquared;
                if (d < bd) { bd = d; best = i; }
            }
            return best >= 0 && mesh.Normals.Count > best ? mesh.Normals[best] : null;
        }
        double size = Math.Max(1e-9, mesh.Bounds().Diagonal);
        bool SmoothEdge(MeshEdge e)
        {
            if (e.IsSeam || e.FaceA < 0 || e.FaceB < 0 || e.FaceA == e.FaceB || e.Points.Count < 2) return false;
            // Three points along the edge (a quarter, a half, three quarters of the way by point count; for a
            // two-point edge its two ends): smooth when the normals agree at each. A corner farther from the point than
            // a hundredth of the body's size is not on the edge: then nothing is said for that point.
            var at = e.Points.Count >= 5 ? new[] { e.Points[e.Points.Count / 4], e.Points[e.Points.Count / 2], e.Points[3 * e.Points.Count / 4] }
                : e.Points.Count >= 3 ? new[] { e.Points[e.Points.Count / 2] } : new[] { e.Points[0], e.Points[^1] };
            int said = 0;
            foreach (var p in at)
            {
                var na = NormalAt(e.FaceA, p); var nb = NormalAt(e.FaceB, p);
                if (na == null || nb == null) continue;
                if (Vec3d.Dot(na.Value.Normalized(), nb.Value.Normalized()) < 0.9994) return false;
                said++;
            }
            return said > 0;
        }
        var next = new Dictionary<int, List<int>>();
        foreach (var e in mesh.Edges)
        {
            if (!SmoothEdge(e)) continue;
            (next.TryGetValue(e.FaceA, out var a) ? a : next[e.FaceA] = new List<int>()).Add(e.FaceB);
            (next.TryGetValue(e.FaceB, out var b) ? b : next[e.FaceB] = new List<int>()).Add(e.FaceA);
        }
        var seen = new HashSet<int> { seed };
        var queue = new Queue<int>();
        queue.Enqueue(seed);
        while (queue.Count > 0)
            foreach (var n in next.GetValueOrDefault(queue.Dequeue()) ?? new List<int>())
                if (seen.Add(n)) queue.Enqueue(n);
        return seen.OrderBy(f => f).ToList();
    }

    /// <summary>
    /// The faces like <paramref name="seed"/>: the same kind of surface, the same radius where the kind has one, and
    /// the same area and the same length round the edge, each within one part in a hundred (two tessellations of
    /// equal round faces differ a little). The number of edges is not compared: where a ball's or a cylinder's seam
    /// happens to meet an edge, that edge is in two pieces.
    /// </summary>
    public static List<int> Similar(ShapeMesh mesh, int seed)
    {
        int n = mesh.Faces.Count;
        var area = new double[n];
        for (int t = 0; t < mesh.TriangleCount && t < mesh.TriangleFace.Count; t++)
        {
            int f = mesh.TriangleFace[t];
            if (f < 0 || f >= n) continue;
            var (a, b, c) = mesh.Triangle(t);
            area[f] += 0.5 * Vec3d.Cross(b - a, c - a).Length;
        }
        var round = new double[n];
        foreach (var e in mesh.Edges)
        {
            if (e.IsSeam) continue;
            double len = e.Length();
            if (e.FaceA >= 0 && e.FaceA < n) round[e.FaceA] += len;
            if (e.FaceB >= 0 && e.FaceB < n && e.FaceB != e.FaceA) round[e.FaceB] += len;
        }
        var s = mesh.Faces[seed];
        var list = new List<int>();
        for (int f = 0; f < n; f++)
        {
            var x = mesh.Faces[f];
            if (x.Kind != s.Kind) continue;
            if (Math.Abs(area[f] - area[seed]) > 0.01 * Math.Max(area[seed], 1e-12)) continue;
            if (Math.Abs(round[f] - round[seed]) > 0.01 * Math.Max(round[seed], 1e-12)) continue;
            bool hasRadius = s.Kind is SurfaceKind.Cylinder or SurfaceKind.Sphere or SurfaceKind.Torus;
            if (hasRadius && Math.Abs(x.Radius - s.Radius) > 1e-6 * Math.Max(1, Math.Abs(s.Radius))) continue;
            list.Add(f);
        }
        return list;
    }
}
