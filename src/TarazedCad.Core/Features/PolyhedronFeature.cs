using TarazedCad.Core.Eval;
using TarazedCad.Core.Expressions;
using TarazedCad.Core.Rna;
using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Mathematics;

namespace TarazedCad.Core.Features;

/// <summary>What is done to every point of a polyhedron.</summary>
public enum PolyhedronPoints
{
    /// <summary>Left as they are.</summary>
    Sharp,
    /// <summary>Cut off flat, square to the line from the centre.</summary>
    Flat,
    /// <summary>Cut off flat, and a hollow with flat sides sunk into the cut: the point going inward, in triangles.</summary>
    FlatIn,
    /// <summary>A ball seated in each point: the point becomes a dome.</summary>
    Rounded,
    /// <summary>Each point scooped out by a ball: a dimple where the point was.</summary>
    RoundedIn,
    /// <summary>The whole shape kept inside one ball about its centre, as dice are rounded.</summary>
    Tumbled,
}

/// <summary>The faces of a polyhedron: flat, each bulged out as part of a ball, or each with a round hollow.</summary>
public enum PolyhedronFaces { Flat, Domed, Dished }

/// <summary>Where a polyhedron is put: resting on one of its faces on the placement plane, or with its centre at the position.</summary>
public enum PolyhedronSits { OnFace, Centred }

/// <summary>
/// CREATE ▸ Polyhedron: a solid with 4 to 30 flat faces (the shapes of dice, and pyramids, prisms and their kin for
/// every count), with its points left sharp, cut off flat, rounded, tumbled, or going inward (round or in flat
/// triangles, to a depth), and its faces flat, domed or dished.
///
/// How it is made. The shape itself is arithmetic (Polyhedra.cs): corner points and their flat faces, sized and
/// placed. The kernel is given those faces as a closed mesh and makes an exact solid of them (its faces are the
/// planes). Flat points, and flat points going inward, are arithmetic too. Everything round is the kernel's
/// booleans with balls: a flat face against a ball is cut along a circle, exactly.
/// </summary>
[Feature("polyhedron", "Polyhedron", Category = "Create", Icon = "polyhedron", Order = 67, Description = "A solid with 4 to 30 flat faces (dice shapes, pyramids, prisms...), its points sharp, flat, rounded, or going inward (round or flat).")]
public sealed class PolyhedronFeature : PrimitiveFeature, IPropChoices, IDialogNote, IDialogRules
{
    public const string AcrossPoints = "Across Points", AcrossFlats = "Across Flats", EdgeLength = "Edge Length";

    private int _faces = 12;

    // The shape leads. In the dialog Shape is chosen first, from everything there is, and Faces then goes only
    // through the counts that shape has (see DialogSet). A script or a saved design sets the two properties below
    // as it always did, so what was written before gives the body it gave before: a count alone is that count's
    // usual shape.

    [Prop("Shape", Description = "What kind of solid. Regular Solid is the five regular ones (4, 6, 8, 12 or 20 faces); a Pyramid, Prism, Bipyramid, Trapezohedron or Antiprism has many counts; the other named solids have one.")]
    public string Shape { get; set; } = "Dodecahedron";

    [Prop("Faces", Min = Polyhedra.FewestFaces, Max = Polyhedra.MostFaces, Description = "How many faces, of the counts this shape has: changing it steps to the next count the shape has and never changes the shape.")]
    public int Faces
    {
        get => _faces;
        set
        {
            // (From a script or a saved design, which may give the count before the shape or with none: the shape
            // is kept if that count has it too, else it is the count's usual shape. The dialog goes by DialogSet.)
            if (value != _faces && Same(Shape) != Same(Polyhedra.RegularSolid) && !Polyhedra.Offered(value).Contains(Shape) && Polyhedra.Offered(value).Count > 0) Shape = Polyhedra.Offered(value)[0];
            _faces = value;
        }
    }

    /// <summary>What the dialog last had to say about a count it could not give (not saved).</summary>
    private string? _nearestSaid;

    public bool DialogLocked(string propertyName) => propertyName == nameof(Faces) && Polyhedra.CountsOf(Polyhedra.Listed(Real)).Count == 1;

    public string? DialogShown(string propertyName) => propertyName == nameof(Shape) ? Polyhedra.Listed(Real) : null;

    /// <summary>
    /// The dialog's edits. Shape: the shape picked is taken, and Faces goes to the nearest count it has. Faces: the
    /// nearest count the shape has is taken (so a drag steps through its counts and skips the others), and the shape
    /// stays. A count that was typed and could not be given is said in the note.
    /// </summary>
    public bool DialogSet(string propertyName, object? value, bool typed)
    {
        if (propertyName != nameof(Shape) && propertyName != nameof(Faces)) return false;
        string listed = propertyName == nameof(Shape) ? value as string ?? "" : Polyhedra.Listed(Real);
        var counts = Polyhedra.CountsOf(listed);
        if (counts.Count == 0) return false;
        int wanted = propertyName == nameof(Faces) ? Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture) : _faces;
        int given = Polyhedra.Nearest(counts, wanted);
        _nearestSaid = given == wanted || (propertyName == nameof(Faces) && !typed) ? null
            : counts.Count == 1 ? $"{A(listed)} has {given} faces, not {wanted}."
            : $"There is no {listed} with {wanted} faces ({Polyhedra.CountsInWords(counts)}): {given} is the nearest.";
        _faces = given;
        Shape = Polyhedra.Kept(listed, given);
        return true;
    }

    private static string A(string name) => ("AEIOU".Contains(name[0]) ? "An " : "A ") + name;

    /// <summary>The shape as one there is: "Regular Solid" (which a script may write, as the dialog lists it) is the regular solid of this count.</summary>
    private string Real => Same(Shape) == Same(Polyhedra.RegularSolid) ? Polyhedra.RegularOf(Faces) ?? Shape : Shape;

    [Prop("Size", Subtype = PropSubtype.Distance)] public Expr Size { get; set; } = "30 mm";

    [Prop("Size Is", Description = "What Size measures: across the points (the ball the shape fits in), across the flats (the ball that fits in it), or the length of an edge. Only what this shape has is offered.")]
    public string SizeIs { get; set; } = AcrossPoints;

    [Prop("Stretch", Min = 0.05, Max = 20, Step = 0.05, ShowIf = "Shape=Pyramid|Prism|Bipyramid|Trapezohedron|Antiprism", Description = "Draws the shape out along its axis: 1 is the usual proportion, 2 twice as tall.")]
    public double Stretch { get; set; } = 1;

    [Prop("Points", Description = "Sharp; Flat (cut off); Flat In (cut off, and a hollow with flat triangle sides sunk into the cut); Rounded (a ball seated in each point); Rounded In (each point scooped out by a ball); Tumbled (the whole shape kept inside a ball, as dice are).")]
    public PolyhedronPoints Points { get; set; } = PolyhedronPoints.Sharp;

    [Prop("Point Size", Subtype = PropSubtype.Distance, ShowIf = "Points!=Sharp", Description = "How far each point is brought in, along the line to the centre: the depth of the flat cut, or of the dome's top. Rounded In: how far along the point's edges the hollow reaches. Tumbled: how much comes off the furthest points.")]
    public Expr PointSize { get; set; } = "1 mm";

    // Depth, for the two inward choices. A design saved before there was a Depth has none, and must open as the
    // body it was; and in the dialog a Depth nobody typed should not stay behind when Point Size is changed. So
    // Depth "follows" Point Size (reads the same text) until another is typed, and a Depth that reads the same as
    // Point Size when the shape is worked out follows it from then on. What is saved is the two plain values below;
    // the dialog and scripts use Depth.

    /// <summary>The depth as last typed (saved; while <see cref="PointDepthFollows"/> it is kept the same as Point Size).</summary>
    public Expr PointDepth { get; set; } = "1 mm";
    /// <summary>True while no depth of its own has been typed: Depth is then Point Size (saved; a design from before has none, which is true).</summary>
    public bool PointDepthFollows { get; set; } = true;

    [System.Text.Json.Serialization.JsonIgnore]
    [Prop("Depth", Subtype = PropSubtype.Distance, ShowIf = "Points=RoundedIn|FlatIn", Description = "How deep the hollow in each point goes. Rounded In: how far in from where the point was its bottom is. Flat In: how far below the flat cut its tip is. Until one is typed it is the same as Point Size: a ball about the point, or the point pushed in as far as it stood out.")]
    public Expr Depth
    {
        get
        {
            // (The same Expr is handed out as long as its text stands: its worked-out value is kept on it.)
            if (PointDepthFollows && PointDepth.Text != PointSize.Text) PointDepth = new Expr(PointSize.Text, PointDepth.ParamName);
            return PointDepth;
        }
        set
        {
            // Typed, by a person or a script. (Whether it is Point Size's own text is looked at when the shape is
            // worked out, not here: a script may give Depth before Point Size.)
            PointDepth = value;
            PointDepthFollows = false;
        }
    }

    [Prop("Face Style", ShowIf = "Points=Sharp|Flat", Description = "Flat; Domed (each face bulged out as part of a ball); Dished (a round hollow in each face).")]
    public PolyhedronFaces FaceStyle { get; set; } = PolyhedronFaces.Flat;

    [Prop("Face Depth", Subtype = PropSubtype.Distance, ShowIf = "Points=Sharp|Flat & FaceStyle!=Flat", Description = "How far a domed face stands out at its middle, or how deep a dish is.")]
    public Expr FaceDepth { get; set; } = "1 mm";

    [Prop("Sits", Description = "On Face: resting on one of its faces, the position under its centre. Centred: its centre at the position.")]
    public PolyhedronSits Sits { get; set; } = PolyhedronSits.OnFace;

    /// <summary>
    /// A paint for the faces the Points and Face Style choices make (the cuts, the hollows, the domes and dishes), so
    /// they stand out from the flat faces: "None", a colour (by name, or #RRGGBB from a script) or a library material.
    /// </summary>
    [Prop("Points' Appearance", Description = "A colour or a material for the faces the point and face choices make (the flat cuts, the hollows, the domes and dishes). The body's own appearance stays on its flat faces. None: no paint of their own.")]
    public string PointsAppearance { get; set; } = "None";

    public IReadOnlyList<string>? ChoicesFor(string propertyName) => propertyName switch
    {
        nameof(Shape) => Polyhedra.Shapes,
        nameof(SizeIs) => Measures(),
        nameof(PointsAppearance) => PaintChoices,
        _ => null,
    };

    // None, the colours by name, then the library's materials.
    private static readonly List<string> PaintChoices = new[] { "None" }.Concat(RenderBridge.FaceAppearance.Colours.Select(c => c.Name))
        .Concat(Rendering.MaterialLibrary.All.Select(m => m.Name)).ToList();

    /// <summary>The measures this shape has: across the points always; across the flats where a ball inside touches every face; an edge's length where all edges are equal.</summary>
    private List<string> Measures()
    {
        var list = new List<string> { AcrossPoints };
        if (Unit() is { } p)
        {
            if (p.FlatsAlike) list.Add(AcrossFlats);
            if (p.EdgesAlike) list.Add(EdgeLength);
        }
        return list;
    }

    private Poly? Unit()
    {
        try { return Polyhedra.Make(Faces, Real, Polyhedra.HasAxis(Real) ? Stretch : 1); }
        catch (ArgumentException) { return null; }
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public string? DialogNote
    {
        get
        {
            if (Faces < Polyhedra.FewestFaces || Faces > Polyhedra.MostFaces) return null;
            if (!Polyhedra.Offered(Faces).Contains(Real)) return null;
            string note = $"{Polyhedra.FullName(Faces, Real)}: {Faces} faces.";
            // What Faces can be with this shape; and a count that was asked for and could not be given.
            string listed = Polyhedra.Listed(Real);
            var counts = Polyhedra.CountsOf(listed);
            if (counts.Count > 1) note += $" {A(listed)} has {Polyhedra.CountsInWords(counts)} faces.";
            if (_nearestSaid != null) note += " " + _nearestSaid;
            if (Points is PolyhedronPoints.RoundedIn or PolyhedronPoints.FlatIn && (PointDepthFollows || PointDepth.Text == PointSize.Text))
                note += $" Depth is the same as Point Size ({PointSize.Text}) until another is typed: " + (Points == PolyhedronPoints.RoundedIn ? "a ball about each point." : "each point pushed in as far as it stood out.");
            return note;
        }
    }

    private static string Same(string s) => new(s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    public override void Evaluate(EvalContext ctx)
    {
        if (Faces < Polyhedra.FewestFaces || Faces > Polyhedra.MostFaces) throw new FeatureException($"A polyhedron here has {Polyhedra.FewestFaces} to {Polyhedra.MostFaces} faces.");
        var offered = Polyhedra.Offered(Faces);
        var shape = offered.FirstOrDefault(o => Same(o) == Same(Real))
            ?? throw new FeatureException($"There is no {Shape} with {Faces} faces. With {Faces} faces there is: {string.Join(", ", offered)}.");
        double stretch = Polyhedra.HasAxis(shape) ? Stretch : 1;
        if (!(stretch >= 0.05 && stretch <= 20)) throw new FeatureException("Stretch is from 0.05 to 20 (1 is the usual proportion).");
        double size = ctx.Length(Size, "Size");
        if (!(size > 0)) throw new FeatureException("Size must be positive.");

        // The shape at no particular size, then at the size asked for.
        var unit = Polyhedra.Make(Faces, shape, stretch);
        double measure;
        if (Same(SizeIs) == Same(AcrossPoints)) measure = 2 * unit.FurthestPoint;
        else if (Same(SizeIs) == Same(AcrossFlats))
        {
            if (!unit.FlatsAlike) throw new FeatureException("This shape's faces are not all the same distance from its centre, so it has no one size across the flats. Measure it across the points.");
            measure = 2 * unit.NearestFlat;
        }
        else if (Same(SizeIs) == Same(EdgeLength) || Same(SizeIs) == "edge")
        {
            if (!unit.EdgesAlike) throw new FeatureException("This shape's edges are not all the same length. Measure it across the points.");
            measure = unit.ShortestEdge;
        }
        else throw new FeatureException($"Size Is: {AcrossPoints}, {AcrossFlats} or {EdgeLength}.");
        double scale = size / measure;

        // Placed: resting on the face that looks most downward (the position is the point under its centre), or
        // with its centre at the position; then into the placement's frame.
        var frame = Placement(ctx);
        var turn = Mat4d.Identity;
        if (Sits == PolyhedronSits.OnFace)
        {
            int down = 0; double best = double.NegativeInfinity;
            for (int i = 0; i < unit.Faces.Length; i++)
            {
                // Most downward; of several equally so, the largest; then the first.
                double score = -unit.Normals[i].Z + 1e-9 * unit.FaceMiddle(i).Area;
                if (score > best + 1e-12) { best = score; down = i; }
            }
            var n = unit.Normals[down];
            var axis = Vec3d.Cross(n, -Vec3d.UnitZ);
            double angle = Math.Atan2(axis.Length, Vec3d.Dot(n, -Vec3d.UnitZ));
            var rot = axis.Length > 1e-12 ? Mat4d.Rotate(axis.Normalized(), angle) : (n.Z > 0 ? Mat4d.Rotate(Vec3d.UnitX, Math.PI) : Mat4d.Identity);
            turn = Mat4d.Translate(0, 0, unit.FlatDistance(down) * scale) * rot;
        }
        var poly = unit.Mapped(p => p * scale).Mapped(p =>
        {
            var q = turn.TransformPoint(p);
            return frame.Origin + frame.XDir * q.X + frame.YDir * q.Y + frame.ZDir * q.Z;
        });

        var points = Points;
        var faces = points is PolyhedronPoints.Sharp or PolyhedronPoints.Flat ? FaceStyle : PolyhedronFaces.Flat;
        double pointSize = points == PolyhedronPoints.Sharp ? 0 : ctx.Length(PointSize, "Point Size");
        if (points != PolyhedronPoints.Sharp && !(pointSize > 0)) throw new FeatureException("Point Size must be positive.");
        double faceDepth = faces == PolyhedronFaces.Flat ? 0 : ctx.Length(FaceDepth, "Face Depth");
        if (faces != PolyhedronFaces.Flat && !(faceDepth > 0)) throw new FeatureException("Face Depth must be positive.");

        // Depth, for the inward choices: none of its own (it follows Point Size), or the one typed.
        double? depth = null;
        if (!PointDepthFollows && PointDepth.Text == PointSize.Text) PointDepthFollows = true;
        if (points is PolyhedronPoints.RoundedIn or PolyhedronPoints.FlatIn && !PointDepthFollows)
        {
            depth = ctx.Length(Depth, "Depth");
            if (!(depth >= 0)) throw new FeatureException("Depth cannot be negative.");
        }

        (string? Material, Imaging.ColorRgba? Color)? paint;
        try { paint = RenderBridge.FaceAppearance.Parse(PointsAppearance); }
        catch (ArgumentException e) { throw new FeatureException("Points' Appearance: " + e.Message); }

        var made = PolyhedronSolids.Make(ctx.Kernel, poly, points, pointSize, faces, faceDepth, depth);
        var bodies = ctx.ApplyOperation(made, Operation, TargetBodies);
        if (paint is { } look) PaintMadeFaces(ctx, bodies, poly, look.Material, look.Color);
    }

    /// <summary>
    /// Points' Appearance: paints, on the bodies this feature made or changed, the faces that the point and face
    /// choices made. Those are the faces that do not lie in one of the plain shape's own flat faces; on a body the
    /// shape was joined to or cut from, only such faces within the shape's own reach (the ball about its centre through
    /// its points) are taken, so the other body's faces are left alone.
    /// </summary>
    private void PaintMadeFaces(EvalContext ctx, IReadOnlyList<string> bodies, Poly poly, string? material, Imaging.ColorRgba? color)
    {
        foreach (var key in bodies)
        {
            var body = ctx.State.Body(key);
            if (body?.Shape == null) continue;
            // The shape's flat faces and its reach, in the body's own coordinates.
            var toLocal = ctx.ComponentToWorld(body.ComponentId).Inverse();
            var centre = toLocal.TransformPoint(poly.Centre);
            double reach = poly.Points.Max(p => Vec3d.Distance(p, poly.Centre));
            var planes = poly.Faces.Select((f, i) => (Point: toLocal.TransformPoint(poly.Points[f[0]]), Normal: toLocal.TransformNormal(poly.Normals[i]).Normalized())).ToList();
            var mesh = ctx.MeshOf(body);
            double tol = 1e-6 * Math.Max(1, reach);
            var paint = new List<Data.FacePaint>(body.FacePaint ?? Array.Empty<Data.FacePaint>());
            for (int f = 0; f < mesh.Faces.Count; f++)
            {
                var c = mesh.FaceCentroid(f);
                if (Operation != FeatureOperation.NewBody && Vec3d.Distance(c, centre) > reach + tol) continue;
                if (mesh.Faces[f].Kind == SurfaceKind.Plane)
                {
                    var n = mesh.FaceNormal(f);
                    // (either way round: where the shape was cut out of a body its flat faces look inward)
                    if (planes.Any(pl => Math.Abs(Vec3d.Dot(pl.Normal, n)) > 1 - 1e-9 && Math.Abs(Vec3d.Dot(c - pl.Point, pl.Normal)) <= tol)) continue;
                }
                paint.Add(RenderBridge.FaceAppearance.Make(mesh, f, material, color));
            }
            // (set before anything else sees the body; a new list, as the paint lists are never changed in place)
            if (paint.Count > 0) body.FacePaint = paint;
        }
    }
}

/// <summary>
/// The solid of a polyhedron from its faces, and the work on its points and faces, by a kernel. Apart from the
/// arithmetic of where things go, everything here is the kernel's: a solid from flat faces, balls, boxes, and
/// booleans between them.
/// </summary>
public static class PolyhedronSolids
{
    private static string Mm(double v) => v.ToString(v < 0.1 ? "0.###" : "0.##", System.Globalization.CultureInfo.InvariantCulture) + " mm";

    /// <summary>The exact solid with these flat faces: each face is handed over as a fan of triangles, which the kernel joins back into the one face they lie in.</summary>
    public static Shape Solid(IGeometryKernel kernel, Poly p)
    {
        var mesh = new ShapeMesh();
        foreach (var q in p.Points) mesh.AddVertex(q, Vec3d.Zero);
        for (int f = 0; f < p.Faces.Length; f++)
        {
            var loop = p.Faces[f];
            for (int i = 1; i + 1 < loop.Length; i++) mesh.AddTriangle(loop[0], loop[i], loop[i + 1]);
        }
        // (FromMesh takes its normals from the triangles; the ones stored are not used.)
        for (int i = 0; i < mesh.Normals.Count; i++) mesh.Normals[i] = (p.Points[i] - p.Centre).Normalized();
        return kernel.FromMesh(mesh);
    }

    /// <summary>
    /// The ball work is the Tarazed kernel's. OpenCascade on its own (the <c>--kernel occt</c> run, kept for
    /// comparing) sews the flat shape from triangles and then gets some of the balls wrong: a dished cube came out
    /// sound and with the wrong volume, an icosahedron's rounded points brought the program down. A body that looks
    /// right and is not is worse than none, so there the round choices are refused. (A mesh kernel has no exact
    /// faces to be wrong about: its balls are many-sided and everything on it is near, as always.)
    /// </summary>
    public static bool MakesTheRoundChoices(IGeometryKernel kernel) =>
        kernel is TarazedCad.Kernel.Brep.BrepKernel or TarazedCad.Kernel.Brep.HybridKernel || !kernel.Capabilities.HasFlag(KernelCaps.ExactBrep);

    /// <summary>
    /// The solid. <paramref name="depth"/> is for the two inward choices: how deep the hollow in each point goes
    /// (Rounded In: in from where the point was; Flat In: below the flat cut). None given: the same as the point
    /// size, which for Rounded In is the ball about the point itself, as it was before there was a depth.
    /// </summary>
    public static Shape Make(IGeometryKernel kernel, Poly poly, PolyhedronPoints points, double pointSize, PolyhedronFaces faces, double faceDepth, double? depth = null)
    {
        bool round = points is PolyhedronPoints.Rounded or PolyhedronPoints.RoundedIn or PolyhedronPoints.Tumbled || faces != PolyhedronFaces.Flat;
        if (points == PolyhedronPoints.Flat)
        {
            double most = Polyhedra.DeepestFlat(poly);
            poly = Polyhedra.Flattened(poly, pointSize)
                ?? throw new FeatureException($"The cut is deeper than this shape takes: at {Mm(most)} the cuts of neighbouring points meet. Point Size can be up to {Mm(most)}.");
        }
        if (points == PolyhedronPoints.FlatIn)
        {
            // All arithmetic, like Flat: the cut, and a hollow of flat triangles sunk into it. A depth of nothing
            // is the flat cut itself.
            double mostCut = Polyhedra.DeepestCutForDents(poly);
            if (pointSize > mostCut) throw new FeatureException($"The cut is deeper than this shape takes: the hollows of neighbouring points would meet at their rims. Point Size can be up to {Mm(mostCut)}.");
            double deep = depth ?? pointSize;
            if (deep > 0)
            {
                double most = Polyhedra.DeepestDent(poly, pointSize);
                poly = Polyhedra.Dented(poly, pointSize, deep)
                    ?? throw new FeatureException($"The hollows are deeper than this shape takes: they would run into each other or reach the centre. Depth can be up to {Mm(most)}.");
            }
            else poly = Polyhedra.Flattened(poly, pointSize)!;
        }
        Shape body;
        try
        {
            body = faces switch
            {
                PolyhedronFaces.Domed => Domed(kernel, poly, faceDepth),
                PolyhedronFaces.Dished => Dished(kernel, poly, faceDepth),
                _ => Solid(kernel, poly),
            };
            body = points switch
            {
                PolyhedronPoints.Rounded => Rounded(kernel, poly, body, pointSize),
                PolyhedronPoints.RoundedIn => RoundedIn(kernel, poly, body, pointSize, depth),
                PolyhedronPoints.Tumbled => Tumbled(kernel, poly, body, pointSize),
                _ => body,
            };
        }
        catch (KernelException e) { throw new FeatureException($"This polyhedron could not be made as asked ({e.Message.TrimEnd('.')}). Try another size for the points or faces."); }
        if (kernel.Solids(body).Count != 1) throw new FeatureException("This polyhedron did not come out as one solid. Try a smaller size for the points or faces.");
        if (!kernel.IsValid(body, out var problem)) throw new FeatureException($"This polyhedron did not come out sound ({problem}). Try another size for the points or faces.");
        return body;
    }

    // ---- points ----

    /// <summary>
    /// Tumbled: the shape kept inside one ball about its centre, as dice are rounded. The ball is smaller than the
    /// one through the furthest points by the size, so those points become domes; nearer points are reached only
    /// when the size is large enough.
    /// </summary>
    private static Shape Tumbled(IGeometryKernel kernel, Poly p, Shape body, double size)
    {
        double far = p.FurthestPoint, radius = far - size, near = p.NearestFlat;
        if (radius <= near * 1.02) throw new FeatureException($"That takes the whole shape: the ball would not reach past the nearest face. Point Size can be up to {Mm(far - near * 1.02)}.");
        // A ball that only just touches a face's plane or passes through a point is neither cut nor not cut: asked
        // to move a little.
        for (int i = 0; i < p.Faces.Length; i++)
            if (Math.Abs(p.FlatDistance(i) - radius) < 1e-4 * far) throw new FeatureException("At this size the ball only just touches a face. Make Point Size a little larger or smaller.");
        foreach (var q in p.Points)
            if (Math.Abs((q - p.Centre).Length - radius) < 1e-6 * far) throw new FeatureException("At this size the ball passes exactly through some points. Make Point Size a little larger or smaller.");
        return kernel.Boolean(BooleanOp.Intersect, body, new[] { kernel.Sphere(p.Centre, radius) });
    }

    /// <summary>
    /// Rounded in: a ball taken out of each point. With no depth of its own the ball is about the point itself, of
    /// the size as its radius, so each edge runs square into the dimple and the dimple is as deep as it reaches along
    /// the edges. With a depth, the size is still how far along the point's edges the dimple reaches, and the depth
    /// how far in from where the point was its bottom is: see <see cref="CupOf"/>.
    /// </summary>
    private static Shape RoundedIn(IGeometryKernel kernel, Poly p, Shape body, double radius, double? depth)
    {
        double most = 0.45 * p.ShortestEdge;
        if (radius > most) throw new FeatureException($"The dimples of neighbouring points would run into each other. Point Size can be up to {Mm(most)}.");
        // A depth the same as the size is the ball about the point: made the way it always was, so that a design
        // from before there was a depth is the same body.
        if (depth is not { } deep || Math.Abs(deep - radius) <= 1e-9 * radius)
            return kernel.Boolean(BooleanOp.Subtract, body, p.Points.Select(q => kernel.Sphere(q, radius)).ToList());
        if (Cups(p, radius, deep) is not { } cups)
        {
            throw new FeatureException(DepthRange(p, radius) is { } range
                ? $"The dimples cannot be {Mm(deep)} deep at this Point Size: a shallower one would be flat, a deeper one would close over the point or run into its neighbours. Depth can be from {Mm(range.From)} to {Mm(range.To)}."
                : "At this Point Size the dimples on this shape take no depth but Point Size's own. Make Depth the same as Point Size, or Point Size smaller.");
        }
        return kernel.Boolean(BooleanOp.Subtract, body, cups.Select(c => kernel.Sphere(c.Middle, c.Radius)).ToList());
    }

    /// <summary>The ball of a dimple that has a depth of its own.</summary>
    public sealed record Cup(Vec3d Middle, double Radius);

    /// <summary>
    /// The ball for the dimple in corner v. Its middle is on the line from the corner to the shape's centre, its
    /// lowest place the depth in from the corner along that line, and it reaches the mouth's distance along the
    /// corner's edges (along the edge it reaches furthest on). Deeper than the mouth is wide, the ball's middle is
    /// inside the shape and the dimple is a cup; shallower, its middle is out beyond the corner and the dimple is a
    /// dish. Null where there is no such ball: so shallow that it would be a flat cut (the ball would have to be
    /// larger than <paramref name="largest"/>), or so deep that the ball would no longer hold the corner well (its
    /// middle is kept within 0.45 of the depth from the corner).
    /// </summary>
    private static Cup? CupOf(Poly p, int v, double mouth, double depth, double largest)
    {
        var at = p.Points[v];
        var axis = (p.Centre - at).Normalized();
        var cos = p.Neighbours(v).Select(w => Vec3d.Dot(axis, (p.Points[w] - at).Normalized())).ToList();
        // How far along the corner's edges a ball reaches whose middle is t in from the corner (less than nothing:
        // out beyond it) and whose lowest place is the depth in. The further in its middle, the smaller the ball
        // and the less it reaches.
        double Reach(double t)
        {
            double r = depth - t, most = 0;
            foreach (double c in cos) most = Math.Max(most, t * c + Math.Sqrt(Math.Max(0, r * r - t * t * (1 - c * c))));
            return most;
        }
        double lo = depth - largest, hi = 0.45 * depth;
        if (Reach(lo) < mouth || Reach(hi) > mouth) return null;
        for (int i = 0; i < 70; i++) { double mid = (lo + hi) / 2; if (Reach(mid) > mouth) lo = mid; else hi = mid; }
        double t = (lo + hi) / 2;
        return new Cup(at + axis * t, depth - t);
    }

    /// <summary>The balls of all the dimples, or null if this depth does not go with this mouth on this shape (see <see cref="CupOf"/> and <see cref="CupsFit"/>).</summary>
    public static IReadOnlyList<Cup>? Cups(Poly p, double mouth, double depth)
    {
        if (!(depth > 0)) return null;
        var cups = new List<Cup>();
        double largest = 25 * p.FurthestPoint;
        for (int v = 0; v < p.Points.Length; v++)
        {
            if (CupOf(p, v, mouth, depth, largest) is not { } c) return null;
            cups.Add(c);
        }
        return CupsFit(p, cups, depth) ? cups : null;
    }

    private static double SegmentDistance(Vec3d q, Vec3d a, Vec3d b)
    {
        var ab = b - a; double t = Math.Clamp(Vec3d.Dot(q - a, ab) / Math.Max(1e-300, Vec3d.Dot(ab, ab)), 0, 1);
        return (q - (a + ab * t)).Length;
    }

    /// <summary>How far a place is from a face of the shape (the face as a flat piece, not its whole plane).</summary>
    private static double FaceDistance(Poly p, int face, Vec3d q)
    {
        var n = p.Normals[face]; var loop = p.Faces[face];
        double off = Vec3d.Dot(n, q - p.Points[loop[0]]);
        var foot = q - n * off;
        bool inside = true; double nearest = double.PositiveInfinity;
        for (int i = 0; i < loop.Length; i++)
        {
            Vec3d a = p.Points[loop[i]], b = p.Points[loop[(i + 1) % loop.Length]];
            if (Vec3d.Dot(Vec3d.Cross(b - a, foot - a), n) < 0) inside = false;
            nearest = Math.Min(nearest, SegmentDistance(q, a, b));
        }
        return inside ? Math.Abs(off) : nearest;
    }

    /// <summary>
    /// True if the dimples keep clear of each other and of everything but their own point. Worked out from where
    /// each ball meets the shape's skin:
    ///  - on each face of its point a ball takes a piece of the corner, bounded by an arc; that piece is within some
    ///    distance of the corner (worked out below), and the pieces of two corners of one face must not meet, nor a
    ///    piece reach an edge of the face that is not its corner's;
    ///  - a ball must not reach any face that is not one of its point's;
    ///  - then two dimples can only meet inside the shape, where their balls run into each other: tried at the
    ///    middle of where two balls overlap;
    ///  - and no dimple goes nine tenths of the way to the centre.
    /// Everything with a few hundredths to spare, so that nothing is left paper thin.
    /// </summary>
    private static bool CupsFit(Poly p, IReadOnlyList<Cup> cups, double depth)
    {
        int n = p.Points.Length;
        double size = p.FurthestPoint;
        for (int v = 0; v < n; v++) if (depth > 0.9 * (p.Points[v] - p.Centre).Length) return false;
        var onFace = new bool[n];
        for (int f = 0; f < p.Faces.Length; f++)
        {
            var loop = p.Faces[f]; var nrm = p.Normals[f]; int k = loop.Length;
            var within = new double[k];
            Array.Clear(onFace);
            for (int i = 0; i < k; i++)
            {
                int v = loop[i]; onFace[v] = true;
                var c = cups[v]; var at = p.Points[v];
                // The circle the ball makes in the face's plane: its middle w from the corner, its radius squared rho2.
                double off = Vec3d.Dot(nrm, c.Middle - at);
                double rho2 = c.Radius * c.Radius - off * off;
                if (!(rho2 > 0)) return false;
                var w = c.Middle - nrm * off - at;
                var next = (p.Points[loop[(i + 1) % k]] - at).Normalized(); var prev = (p.Points[loop[(i + k - 1) % k]] - at).Normalized();
                // How far from the corner the circle is in a direction u of the face. Furthest in the direction of
                // the circle's middle if that is inside the corner, else along one of the corner's two edges.
                double Along(Vec3d u) { double a = Vec3d.Dot(w, u); return a + Math.Sqrt(Math.Max(0, rho2 - Vec3d.Dot(w, w) + a * a)); }
                double far = Math.Max(Along(next), Along(prev));
                if (w.Length > 1e-12 * size)
                {
                    var to = w.Normalized();
                    if (Vec3d.Dot(Vec3d.Cross(next, to), nrm) >= 0 && Vec3d.Dot(Vec3d.Cross(to, prev), nrm) >= 0) far = Math.Max(far, w.Length + Math.Sqrt(rho2));
                }
                within[i] = far;
                for (int j = 0; j < k; j++)
                {
                    int a = loop[j], b = loop[(j + 1) % k];
                    if (a == v || b == v) continue;
                    if (SegmentDistance(at, p.Points[a], p.Points[b]) < 1.03 * far) return false;
                }
            }
            for (int i = 0; i < k; i++)
                for (int j = i + 1; j < k; j++)
                    if (within[i] + within[j] > 0.97 * (p.Points[loop[i]] - p.Points[loop[j]]).Length) return false;
            for (int v = 0; v < n; v++)
                if (!onFace[v] && FaceDistance(p, f, cups[v].Middle) < 1.03 * cups[v].Radius) return false;
        }
        for (int v = 0; v < n; v++)
            for (int w = v + 1; w < n; w++)
            {
                var between = cups[w].Middle - cups[v].Middle; double apart = between.Length;
                if (apart >= 1.03 * (cups[v].Radius + cups[w].Radius)) continue;
                // The middle of where the two balls overlap (or of the gap between them, if they only come close).
                var q = cups[v].Middle + between * ((apart - cups[w].Radius + cups[v].Radius) / (2 * Math.Max(apart, 1e-300)));
                bool inside = true;
                for (int f = 0; f < p.Faces.Length && inside; f++) if (Vec3d.Dot(p.Normals[f], q - p.Points[p.Faces[f][0]]) > 1e-9 * size) inside = false;
                if (inside) return false;
            }
        return true;
    }

    /// <summary>
    /// The depths the dimples take at this mouth on this shape, or null if none but the mouth's own: tried at 240
    /// depths from nothing to nine tenths of the way to the centre (or 3.3 times the mouth, which is deeper than any
    /// ball that still holds its point can go), and the ends of the run that fits (the one the mouth's own depth is
    /// in, else the longest) then found more closely.
    /// </summary>
    public static (double From, double To)? DepthRange(Poly p, double mouth)
    {
        const int steps = 240;
        double cap = Math.Min(0.9 * p.Points.Min(q => (q - p.Centre).Length), 3.3 * mouth);
        bool Fits(double d) => Cups(p, mouth, d) != null;
        var fits = new bool[steps + 2];
        for (int i = 1; i <= steps; i++) fits[i] = Fits(cap * i / steps);
        int bestFrom = -1, bestTo = -1; bool bestHasMouth = false;
        for (int i = 1; i <= steps; i++)
        {
            if (!fits[i]) continue;
            int j = i; while (fits[j + 1]) j++;
            bool hasMouth = cap * (i - 1) / steps <= mouth && mouth <= cap * (j + 1) / steps;
            if (bestFrom < 0 || (hasMouth && !bestHasMouth) || (hasMouth == bestHasMouth && j - i > bestTo - bestFrom)) { bestFrom = i; bestTo = j; bestHasMouth = hasMouth; }
            i = j;
        }
        if (bestFrom < 0) return null;
        double lo = cap * (bestFrom - 1) / steps, from = cap * bestFrom / steps;
        for (int i = 0; i < 24; i++) { double mid = (lo + from) / 2; if (Fits(mid)) from = mid; else lo = mid; }
        double to = cap * bestTo / steps, hi = cap * (bestTo + 1) / steps;
        for (int i = 0; i < 24; i++) { double mid = (to + hi) / 2; if (Fits(mid)) to = mid; else hi = mid; }
        return (from, to);
    }

    /// <summary>The ball seated in corner v: its middle and radius, the line it is on, and where it meets the corner's edges.</summary>
    private sealed record Seat(Vec3d Middle, double Radius, Vec3d Axis, double Deepest, double Limit, double Reach);

    /// <summary>
    /// The ball seated in a point so that the point is brought in by a depth. Its middle is on the line from the
    /// point to the shape's centre, and its nearest side is the depth in from the point. Its radius is nine tenths
    /// of the radius at which it would only just touch the point's widest edge: so every edge of the point runs
    /// into the ball a little short of touching (touching exactly is a cut along a line that only grazes, which a
    /// boolean cannot make cleanly). A blunt point gets a large ball, a sharp point a small one.
    /// </summary>
    private static Seat SeatOf(Poly p, int v, double depth)
    {
        var at = p.Points[v];
        var axis = (p.Centre - at).Normalized();
        var edges = p.Neighbours(v).Select(w => p.Points[w] - at).ToList();
        double widest = edges.Max(e => Math.Sqrt(Math.Max(0, 1 - Math.Pow(Vec3d.Dot(axis, e) / e.Length, 2))));
        widest = Math.Clamp(widest, 1e-6, 1 - 1e-9);
        double radius = depth / (0.9 * (1 / widest - 1));
        double out_ = depth + radius; // from the point to the ball's middle
        double deepest = 0, limit = double.PositiveInfinity, reach = 0;
        foreach (var e in edges)
        {
            double len = e.Length, cos = Vec3d.Dot(axis, e) / len, sin = Math.Sqrt(Math.Max(0, 1 - cos * cos));
            double root = Math.Sqrt(Math.Max(0, radius * radius - out_ * out_ * sin * sin));
            double enters = out_ * cos - root, leaves = out_ * cos + root; // along the edge from the point
            deepest = Math.Max(deepest, enters * cos);
            limit = Math.Min(limit, Math.Min(leaves * cos, len * cos));
            reach = Math.Max(reach, enters / len);
        }
        return new Seat(at + axis * out_, radius, axis, deepest, limit, reach);
    }

    /// <summary>The deepest Rounded takes on this shape: the dome of a point may run 0.45 of the way along any of its edges.</summary>
    public static double LargestRound(Poly p)
    {
        bool Fits(double depth)
        {
            for (int v = 0; v < p.Points.Length; v++) { var s = SeatOf(p, v, depth); if (s.Reach > 0.45 || !(s.Deepest < s.Limit * 0.98)) return false; }
            return true;
        }
        double lo = 0, hi = p.FurthestPoint;
        if (Fits(hi)) return hi;
        for (int i = 0; i < 60; i++) { double mid = (lo + hi) / 2; if (Fits(mid)) lo = mid; else hi = mid; }
        return lo;
    }

    /// <summary>
    /// Rounded: a ball seated in each point (see <see cref="SeatOf"/>); what of the point is outside the ball is
    /// taken off, so the point becomes a dome of the ball, brought in by the depth. Taken off with a tool per
    /// point: a block over the point, from a level below where the ball meets the point's edges, with the ball
    /// taken out of it. The block's floor is inside the ball wherever the shape is, so only the ball cuts the shape.
    /// </summary>
    private static Shape Rounded(IGeometryKernel kernel, Poly p, Shape body, double depth)
    {
        double most = LargestRound(p);
        if (depth > most) throw new FeatureException($"The rounding is larger than this shape takes: the domes of neighbouring points would meet. Point Size can be up to {Mm(most)}.");
        var tools = new List<Shape>();
        for (int v = 0; v < p.Points.Length; v++)
        {
            var s = SeatOf(p, v, depth);
            double level = (s.Deepest + s.Limit) / 2; // how far in from the point the block's floor is
            var up = -s.Axis;
            var floor = Frame3d.FromNormal(p.Points[v] + s.Axis * level, up);
            // The block: wider than the ball is above the floor (its whole width if its middle is above the floor,
            // else the circle it makes in the floor), and taller than the point.
            double through = Math.Sqrt(Math.Max(0, s.Radius * s.Radius - Math.Pow(depth + s.Radius - level, 2)));
            double wide = 2.5 * (level >= depth + s.Radius ? s.Radius : through), tall = 1.25 * level + 0.5 * depth;
            var corner = new Frame3d(floor.Origin - floor.XDir * (wide / 2) - floor.YDir * (wide / 2), floor.XDir, floor.YDir);
            var block = kernel.Box(corner, wide, wide, tall);
            tools.Add(kernel.Boolean(BooleanOp.Subtract, block, new[] { kernel.Sphere(s.Middle, s.Radius) }));
        }
        return kernel.Boolean(BooleanOp.Subtract, body, tools);
    }

    // ---- faces ----

    /// <summary>The ball of a face: through the face's corners furthest from its middle, standing a height out of (or, dished, sunk a depth into) the face at its middle.</summary>
    private static (Vec3d Middle, double Radius, double Rim) FaceBall(Poly p, int face, double height, bool outward, double rimShare)
    {
        var (_, mid) = p.FaceMiddle(face);
        var loop = p.Faces[face];
        double rim;
        if (outward) rim = loop.Max(v => (p.Points[v] - mid).Length);
        else
        {
            // Dished: the rim stays inside the face, a share of the way from its middle to its nearest edge.
            double nearest = double.PositiveInfinity;
            for (int i = 0; i < loop.Length; i++)
            {
                Vec3d a = p.Points[loop[i]], b = p.Points[loop[(i + 1) % loop.Length]];
                var along = (b - a).Normalized();
                nearest = Math.Min(nearest, ((mid - a) - along * Vec3d.Dot(mid - a, along)).Length);
            }
            rim = rimShare * nearest;
        }
        double radius = (rim * rim + height * height) / (2 * height);
        var n = p.Normals[face];
        return (outward ? mid - n * (radius - height) : mid + n * (radius - height), radius, rim);
    }

    /// <summary>
    /// Domed: every face bulged out as part of a ball through the face's corners. The solid is what is inside all
    /// those balls: its faces are parts of balls, its edges arcs where two balls meet, and it keeps its points.
    /// </summary>
    private static Shape Domed(IGeometryKernel kernel, Poly p, double height)
    {
        var balls = Enumerable.Range(0, p.Faces.Length).Select(f => FaceBall(p, f, height, true, 1)).ToList();
        double most = balls.Min(b => b.Rim);
        if (height > most) throw new FeatureException($"A face cannot stand out further than half a ball. Face Depth can be up to {Mm(most)}.");
        // Every ball has to hold the whole shape, or it would cut into other faces.
        if (!DomeHolds(p, height))
        {
            double lo = 0, hi = height;
            for (int i = 0; i < 50; i++) { double mid = (lo + hi) / 2; if (DomeHolds(p, mid)) lo = mid; else hi = mid; }
            throw new FeatureException($"The faces cannot be domed this much on this shape: a face's ball has to hold the whole shape, and with small faces that is a shallow dome. Face Depth can be up to {Mm(lo)}.");
        }
        var body = kernel.Sphere(balls[0].Middle, balls[0].Radius);
        for (int i = 1; i < balls.Count; i++) body = kernel.Boolean(BooleanOp.Intersect, body, new[] { kernel.Sphere(balls[i].Middle, balls[i].Radius) });
        return body;
    }

    /// <summary>True if, domed by this height, every face's ball holds every point of the shape (else it would cut into other faces).</summary>
    private static bool DomeHolds(Poly p, double height)
    {
        for (int f = 0; f < p.Faces.Length; f++)
        {
            var b = FaceBall(p, f, height, true, 1);
            if (height > b.Rim) return false;
            foreach (var q in p.Points) if ((q - b.Middle).Length > b.Radius * (1 + 1e-9)) return false;
        }
        return true;
    }

    /// <summary>The highest dome this shape takes (see <see cref="Domed"/>).</summary>
    public static double LargestDome(Poly p)
    {
        double lo = 0, hi = p.FurthestPoint;
        for (int i = 0; i < 60; i++) { double mid = (lo + hi) / 2; if (DomeHolds(p, mid)) lo = mid; else hi = mid; }
        return lo;
    }

    /// <summary>Dished: a round hollow in every face, part of a ball whose rim stays inside the face (0.8 of the way from the face's middle to its nearest edge).</summary>
    private static Shape Dished(IGeometryKernel kernel, Poly p, double depth)
    {
        var balls = Enumerable.Range(0, p.Faces.Length).Select(f => FaceBall(p, f, depth, false, 0.8)).ToList();
        double most = Math.Min(balls.Min(b => b.Rim), 0.5 * p.NearestFlat);
        if (depth > most) throw new FeatureException($"The dishes are deeper than this shape takes. Face Depth can be up to {Mm(most)}.");
        // Two dishes must not run into each other under an edge: points over each dish's bowl are tried against the others.
        for (int f = 0; f < balls.Count; f++)
        {
            var n = p.Normals[f]; var (_, mid) = p.FaceMiddle(f);
            var fr = Frame3d.FromNormal(mid, n);
            for (int ring = 1; ring <= 6; ring++)
                for (int k = 0; k < 24; k++)
                {
                    double r = balls[f].Rim * ring / 6, a = 2 * Math.PI * k / 24;
                    double sink = Math.Sqrt(balls[f].Radius * balls[f].Radius - r * r) - (balls[f].Radius - depth);
                    var q = mid + fr.XDir * (r * Math.Cos(a)) + fr.YDir * (r * Math.Sin(a)) - n * sink;
                    for (int g = 0; g < balls.Count; g++)
                    {
                        if (g == f) continue;
                        bool under = Vec3d.Dot(p.Normals[g], q - p.Points[p.Faces[g][0]]) < 0;
                        if (under && (q - balls[g].Middle).Length < balls[g].Radius + 0.05 * depth) throw new FeatureException("The dishes of neighbouring faces would run into each other. Make Face Depth smaller.");
                    }
                }
        }
        return kernel.Boolean(BooleanOp.Subtract, Solid(kernel, p), balls.Select(b => kernel.Sphere(b.Middle, b.Radius)).ToList());
    }
}
