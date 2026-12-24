using TarazedCad.Core.Eval;
using TarazedCad.Core.Expressions;
using TarazedCad.Core.Rna;
using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Mathematics;

namespace TarazedCad.Core.Features;

/// <summary>
/// Shared inputs of the dome primitives: solid, or hollow with a wall of constant thickness and an open base (a radome or
/// a cover). The base lies on the placement plane, centred on the X/Y/Z position; the dome rises along the axis.
/// </summary>
public abstract class DomeFeatureBase : PrimitiveFeature, IInnerWalls, IDialogNote
{
    [Prop("Hollow", Order = 10, Description = "A shell with a constant wall and an open base, like a radome or a cover.")]
    public bool Hollow { get; set; }
    [Prop("Wall Thickness", Subtype = PropSubtype.Distance, Order = 11, ShowIf = "Hollow", Description = "Measured along the surface normal.")]
    public Expr WallThickness { get; set; } = "2 mm";

    // More domes inside the hollow one, each a body of its own on the same base plane (an igloo's layers): see
    // HollowWalls.cs for the rule.
    [Prop("Inner Walls", Order = 12, ShowIf = "Hollow", Description = InnerWallList.Help)]
    public string InnerWalls { get; set; } = "";

    [System.Text.Json.Serialization.JsonIgnore]
    public string? DialogNote => Hollow ? InnerWallList.Note(InnerWalls, Operation) : null;

    /// <summary>
    /// Puts the dome with semi-axes a, b, c and wall t into the model, with its inner walls if it has any: each the
    /// wall between two surfaces a constant distance inside the dome's own, so every gap and every thickness is the
    /// same all over. No surface may lie deeper than <paramref name="limit"/> (the tightest radius of curvature;
    /// a hemisphere's radius): beyond it the surface would fold over itself.
    /// </summary>
    protected void Apply(EvalContext ctx, Frame3d f, double a, double b, double c, double t, double limit, bool round)
    {
        var inner = Hollow ? InnerWallList.Parse(InnerWalls) : new List<InnerWall>();
        var notes = new List<string>();
        var walls = new List<Shape>();
        double depth = t;
        // Each wall's surfaces (v196): the base it stands on, its outside and inside, a depth in from the dome's own.
        var skins = new List<(double Out, double In)> { (0, t) };
        for (int i = 0; i < inner.Count; i++)
        {
            InnerWallList.Check(i + 1, inner[i], limit - depth, round ? InnerWallList.RoomInside(i + 1) : $"what is left of the {Mm(limit)} that a wall of this dome can lie inside it: the tightest radius of curvature");
            depth += inner[i].Gap;
            skins.Add((depth, depth + inner[i].Thickness));
            walls.Add(DomeGeometry.InnerWall(ctx.Kernel, f, a, b, c, depth, inner[i].Thickness));
            depth += inner[i].Thickness;
        }
        walls.Insert(0, DomeGeometry.Build(ctx.Kernel, f, a, b, c, t, notes));
        NamedSurface Skin(string name, double d) => new(name, false, p => Math.Abs(DomeGeometry.Depth(f, a, b, c, p) - d));
        InnerWallList.Apply(ctx, walls, Operation, TargetBodies, skins.Select((s, i) =>
        {
            string w = WallNames.Of(i);
            var list = new List<NamedSurface> { ToolNames.Level(w + "base", f, 0), Skin(w + "side", s.Out) };
            if (s.In > s.Out) list.Add(Skin(w + "in:side", s.In));
            return (IReadOnlyList<NamedSurface>)list;
        }).ToList());
        foreach (var n in notes) ctx.Warning(n);
    }

    /// <summary>Wall thickness in mm, 0 for a solid dome; checked against <paramref name="limit"/>.</summary>
    protected double Wall(EvalContext ctx, double limit, string limitText)
    {
        if (!Hollow) return 0;
        var t = ctx.Length(WallThickness, "Wall thickness");
        if (!(t > 0)) throw new FeatureException("Wall Thickness must be positive.");
        if (t >= limit) throw new FeatureException($"Wall Thickness must be less than {Mm(limit)} ({limitText}).");
        return t;
    }

    protected static string Mm(double v) => $"{v:0.###} mm";
}

/// <summary>Hemispherical dome (Create ▸ Dome): height = radius, optionally hollow.</summary>
[Feature("dome", "Dome", Category = "Create", Icon = "dome", Order = 63, Description = "Hemisphere on a flat base, solid or hollow with an open base.")]
public sealed class DomeFeature : DomeFeatureBase
{
    [Prop("Diameter", Subtype = PropSubtype.Distance, Description = "Diameter of the base; the dome is half as high.")]
    public Expr Diameter { get; set; } = "40 mm";

    public override void Evaluate(EvalContext ctx)
    {
        var f = Placement(ctx);
        var d = ctx.Length(Diameter, "Diameter");
        if (!(d > 0)) throw new FeatureException("Diameter must be positive.");
        var r = d / 2;
        Apply(ctx, f, r, r, r, Wall(ctx, r, "the radius"), r, round: true);
    }
}

/// <summary>
/// Half-ellipsoid dome on an oval base (Create ▸ Oval Dome): x²/a² + y²/b² + z²/c² ≤ 1, z ≥ 0 with a = Length/2 along
/// the base's X, b = Width/2 along its Y and c = Height along the axis. Length = Width gives a dome of revolution.
/// </summary>
[Feature("oval_dome", "Oval Dome", Category = "Create", Icon = "oval_dome", Order = 64, Description = "Half-ellipsoid on an oval base, solid or hollow with an open base.")]
public sealed class OvalDomeFeature : DomeFeatureBase
{
    [Prop("Length", Subtype = PropSubtype.Distance, Description = "Base diameter along X.")] public Expr Length { get; set; } = "60 mm";
    [Prop("Width", Subtype = PropSubtype.Distance, Description = "Base diameter along Y.")] public Expr Width { get; set; } = "40 mm";
    [Prop("Height", Subtype = PropSubtype.Distance, Description = "Height of the top above the base.")] public Expr Height { get; set; } = "20 mm";

    public override void Evaluate(EvalContext ctx)
    {
        var f = Placement(ctx);
        double l = ctx.Length(Length, "Length"), w = ctx.Length(Width, "Width"), h = ctx.Length(Height, "Height");
        if (!(l > 0) || !(w > 0) || !(h > 0)) throw new FeatureException("Length, Width and Height must be positive.");
        double a = l / 2, b = w / 2, c = h;
        // A constant wall is only possible while it stays thinner than the tightest curvature radius of the surface;
        // beyond it the inner surface would fold over itself. For a hemisphere that is the radius.
        var t = Wall(ctx, DomeGeometry.MinCurvatureRadius(a, b, c),
            DomeGeometry.Same(a, b) && DomeGeometry.Same(b, c) ? "the radius" : "the tightest radius of curvature of this dome, at the ends of its longest axis");
        Apply(ctx, f, a, b, c, t, DomeGeometry.MinCurvatureRadius(a, b, c), round: DomeGeometry.Same(a, b) && DomeGeometry.Same(b, c));
    }
}

/// <summary>
/// Geometry of the domes: the half-ellipsoid x²/a² + y²/b² + z²/c² ≤ 1, z ≥ 0 in a base frame (origin at the centre of
/// the base, Z up), solid, or hollow with a wall of constant thickness t along the surface normal and an open base. The
/// inner surface of such a wall is the offset of the outer one, p − t·n(p): a sphere for a hemisphere, otherwise not an
/// ellipsoid.
/// </summary>
public static class DomeGeometry
{
    /// <summary>Chord tolerance of the mesh kernel's facets (its default), used for the domes it gets as meshes.</summary>
    public const double MeshChord = 0.02;

    public static bool Same(double x, double y) => Math.Abs(x - y) <= 1e-9 * Math.Max(Math.Abs(x), Math.Abs(y));

    /// <summary>
    /// For tests and probes: told, each time a hollow dome's wall or an inner wall is made, which way it was made
    /// ("shell", "OpenCascade's text", "ruled bands", "mesh", "hemisphere"). Nothing in the program listens.
    /// </summary>
    public static Action<string>? WayTaken { get; set; }

    private static Shape Way(string way, Shape s) { WayTaken?.Invoke(way); return s; }

    /// <summary>
    /// How deep a point lies under the ellipsoid with semi-axes a, b, c (negative above it): the distance to the nearest
    /// point of it, found by bisection on t where that point is (a²x/(t + a²), b²y/(t + b²), c²z/(t + c²)).
    /// </summary>
    public static double Depth(Frame3d f, double a, double b, double c, Vec3d p)
    {
        var d = p - f.Origin;
        double x = Math.Abs(Vec3d.Dot(d, f.XDir)), y = Math.Abs(Vec3d.Dot(d, f.YDir)), z = Math.Abs(Vec3d.Dot(d, f.ZDir));
        if (Same(a, b) && Same(b, c)) return a - Math.Sqrt(x * x + y * y + z * z);
        // (A point in one of the planes of symmetry is moved off it by next to nothing: the nearest point of one near the
        // middle does not lie in that plane.)
        double tiny = 1e-9 * Math.Max(a, Math.Max(b, c));
        x = Math.Max(x, tiny); y = Math.Max(y, tiny); z = Math.Max(z, tiny);
        double G(double t) { double u = a * x / (t + a * a), v = b * y / (t + b * b), w = c * z / (t + c * c); return u * u + v * v + w * w - 1; }
        double least = Math.Min(a, Math.Min(b, c));
        double lo = -least * least, hi = Math.Max(a, Math.Max(b, c)) * Math.Sqrt(x * x + y * y + z * z);
        for (int i = 0; i < 100; i++) { double m = 0.5 * (lo + hi); if (G(m) > 0) lo = m; else hi = m; }
        double s = 0.5 * (lo + hi);
        double ex = x - a * a * x / (s + a * a), ey = y - b * b * y / (s + b * b), ez = z - c * c * z / (s + c * c);
        return -Math.Sign(s) * Math.Sqrt(ex * ex + ey * ey + ez * ez);
    }

    /// <summary>
    /// Smallest radius of curvature of the ellipsoid with semi-axes a, b, c: s²/p with s the shortest and p the longest
    /// semi-axis, reached at the ends of the longest axis (in the plane of the shortest). A wall of constant thickness
    /// must stay thinner than this. By Blaschke's rolling theorem a ball of that radius rolls freely inside the body, so
    /// for any thinner wall every point of the inner surface p − t·n(p) is exactly t from the outer surface.
    /// </summary>
    public static double MinCurvatureRadius(double a, double b, double c)
    {
        double s = Math.Min(a, Math.Min(b, c)), p = Math.Max(a, Math.Max(b, c));
        return s * s / p;
    }

    /// <summary>
    /// The dome in frame <paramref name="f"/>, solid (t = 0) or hollow with wall t (0 &lt; t &lt; the minimum curvature
    /// radius). Exact on a B-rep kernel except for the inner wall of an oval base, which is one smooth face within
    /// <see cref="DomeCavity.Tolerance"/> (0.1 µm) of the true offset (<see cref="DomeCavity"/>), or, if the kernel will
    /// not take that face, ruled bands within <see cref="OffsetTolerance"/>; the mesh kernel gets facets whose vertices
    /// lie exactly on both surfaces. Approximations beyond 0.1 µm are described in <paramref name="notes"/> (shown as the
    /// feature's warning).
    /// </summary>
    public static Shape Build(IGeometryKernel k, Frame3d f, double a, double b, double c, double t, List<string>? notes = null)
    {
        bool exact = (k.Capabilities & KernelCaps.ExactBrep) != 0;
        // A hemisphere is a revolved quarter disc (with a concentric inner sphere when hollow): a true sphere on every
        // kernel, so its wall is exact everywhere.
        if (Same(a, b) && Same(b, c)) return t > 0 ? Way("hemisphere", Hemisphere(k, f, a, t)) : Hemisphere(k, f, a, t);
        if (!exact && (k.Capabilities & KernelCaps.FromMesh) != 0) return t > 0 ? Way("mesh", k.FromMesh(Mesh(f, a, b, c, t))) : k.FromMesh(Mesh(f, a, b, c, t));
        if (Same(a, b))
        {
            // Dome of revolution: a revolved quarter ellipse is exact, and so is the kernel's shell of it (the inner face is
            // the offset surface itself).
            var solid = Spheroid(k, f, a, c);
            if (t <= 0) return solid;
            try { return Way("shell", k.Shell(solid, new[] { BaseFace(k, solid, f) }, t)); }
            catch (KernelException declined) { return SmoothWall(k, f, a, b, c, t, solid) ?? Banded(k, f, a, b, c, t, solid, notes, declined); }
        }
        var outer = ScaledSphere(k, f, a, b, c);
        if (t <= 0) return outer;
        // The Tarazed kernel hollows the scaled ball itself: its inner face is the offset surface as it is, so the wall
        // is the thickness everywhere to the last digit, with nothing fitted. (Taken only when it is the Tarazed
        // kernel's own work: with OpenCascade behind it, what it declines stays on the way below.)
        // (From a half ellipsoid whose pole is at the top. The one used for the solid dome has its two poles on the
        // rim of the base, which suits OpenCascade's measuring; hollowed, the inner face would have to end short of
        // them or pass beyond them, and a face cannot have a pole in its middle or lose one and stay the face it was.)
        KernelException? refused = null;
        if (k is TarazedCad.Kernel.Brep.BrepKernel or TarazedCad.Kernel.Brep.HybridKernel)
            try
            {
                var upright = ScaledSphere(k, f, a, b, c, poleUp: true);
                var hollowed = k.Shell(upright, new[] { BaseFace(k, upright, f) }, t);
                if ((k is TarazedCad.Kernel.Brep.BrepKernel || hollowed is TarazedCad.Kernel.Brep.HybridShape { IsNative: true }) && k.IsValid(hollowed, out _)) return Way("shell", hollowed);
            }
            catch (KernelException e) { refused = e; }
        // The smooth inner face first; the ruled bands only if the kernel will not take it.
        return SmoothWall(k, f, a, b, c, t, outer) ?? Banded(k, f, a, b, c, t, outer, notes, refused);
    }

    /// <summary>
    /// The wall with ruled bands inside (<see cref="CutOffsetWall"/>). Where the Tarazed kernel by itself has declined to
    /// hollow the dome and does not take the bands either, what is said is why it declined, in words.
    /// </summary>
    private static Shape Banded(IGeometryKernel k, Frame3d f, double a, double b, double c, double t, Shape outer, List<string>? notes, KernelException? declined)
    {
        int noted = notes?.Count ?? 0;
        try { return CutOffsetWall(k, f, a, b, c, t, outer, notes); }
        catch (KernelException) when (k is TarazedCad.Kernel.Brep.BrepKernel && declined != null)
        {
            // (The bands' note goes with them.)
            if (notes != null && notes.Count > noted) notes.RemoveRange(noted, notes.Count - noted);
            throw Declined(a, b, c, 0, t, declined);
        }
    }

    /// <summary>
    /// Why the Tarazed kernel by itself has not made a wall from depth <paramref name="d"/> to d + t. Where it reaches
    /// close to the tightest radius of curvature that is the reason, said in words: the kernel moves a curved face in
    /// only while a tenth of its bend is left (OffsetSurface.Folds in the kernel), and the fitted inner face (taken
    /// there since v192) did not come out either. Otherwise it is the kernel's own refusal.
    /// </summary>
    private static Exception Declined(double a, double b, double c, double d, double t, KernelException declined)
    {
        double limit = MinCurvatureRadius(a, b, c);
        if (d + t <= 0.85 * limit) return declined;
        string what = d > 0 ? $"an inner wall reaching {Mm(d + t)} in" : $"a wall of {Mm(t)}";
        return new FeatureException($"The Tarazed kernel cannot make {what} yet: that is too close to the tightest radius of curvature of this dome ({Mm(limit)}). "
            + $"It moves a curved face in only while more than a tenth of its bend is left, and the inner face fitted in its place did not come out here.");
    }

    private static string Mm(double v) => $"{v:0.###} mm";

    /// <summary>
    /// An inner wall of a hollow dome: the wall between the surfaces <paramref name="d"/> and d + t inside the dome's own
    /// (both measured along the normal, so the space between two walls is the same everywhere, as each wall's thickness
    /// is). A hemisphere's is a smaller hemisphere shell. An oval dome's is not a smaller oval dome: the space inside the
    /// wall d thick is taken, and hollowed in its turn, so that both its faces are the offset surfaces themselves (the
    /// Tarazed kernel; OpenCascade for a dome of revolution); where a kernel does not hollow such a body (OpenCascade by
    /// itself on an oval base), the two fitted hollows (<see cref="DomeCavity"/>, each within 0.1 µm) are taken one from
    /// the other; the mesh kernel gets facets whose corners lie on both surfaces.
    /// </summary>
    public static Shape InnerWall(IGeometryKernel k, Frame3d f, double a, double b, double c, double d, double t)
    {
        if (Same(a, b) && Same(b, c)) return Way("hemisphere", Hemisphere(k, f, a - d, t));
        bool exact = (k.Capabilities & KernelCaps.ExactBrep) != 0;
        if (!exact && (k.Capabilities & KernelCaps.FromMesh) != 0) return Way("mesh", k.FromMesh(Mesh(f, a, b, c, t, d)));
        KernelException? declined = null;
        try
        {
            var whole = Same(a, b) ? Spheroid(k, f, a, c) : ScaledSphere(k, f, a, b, c, poleUp: true);
            var space = k.Boolean(BooleanOp.Subtract, whole, new[] { k.Shell(whole, new[] { BaseFace(k, whole, f) }, d) });
            var wall = k.Shell(space, new[] { BaseFace(k, space, f) }, t);
            if (k.IsValid(wall, out _) && k.Solids(wall).Count == 1) return Way("shell", wall);
        }
        catch (KernelException e) { declined = e; }
        // The second way: the two fitted hollows, one taken from the other (OpenCascade's text where the kernel reads it;
        // the Tarazed kernel by itself takes them as its own spline faces).
        if (TakesFittedFaces(k) && DomeCavity.Fit(a, b, c, d) is { } outside && DomeCavity.Fit(a, b, c, d + t) is { } inside)
            try
            {
                Shape Hollow(DomeCavity.Surface fit) => k.Transform(Cavity(k, fit), f.ToMatrix());
                var wall = k.Boolean(BooleanOp.Subtract, Hollow(outside), new[] { Hollow(inside) });
                if (k.IsValid(wall, out _) && k.Solids(wall).Count == 1) return Way(FittedWay(k), wall);
            }
            catch (KernelException) { }
        if (k is TarazedCad.Kernel.Brep.BrepKernel && declined != null && Declined(a, b, c, d, t, declined) is FeatureException said) throw said;
        throw new FeatureException("This kernel cannot make an inner wall of an oval dome.");
    }

    /// <summary>
    /// Whether the kernel can be handed a shape in OpenCascade's BRep text: OpenCascade, and the Tarazed kernel with
    /// OpenCascade behind it (which passes such text on). The Tarazed kernel by itself reads only its own files.
    /// </summary>
    private static bool ReadsOpenCascadeText(IGeometryKernel k) => (k.Capabilities & KernelCaps.Serialize) != 0 && k is not TarazedCad.Kernel.Brep.BrepKernel;

    /// <summary>
    /// Whether the kernel takes the fitted hollow (<see cref="DomeCavity"/>): in OpenCascade's text, or, the Tarazed
    /// kernel by itself, as its own spline face (BrepKernel.CappedSpline, since v192).
    /// </summary>
    private static bool TakesFittedFaces(IGeometryKernel k) => ReadsOpenCascadeText(k) || k is TarazedCad.Kernel.Brep.BrepKernel;

    /// <summary>The fitted hollow as the kernel takes it: OpenCascade's text, or the Tarazed kernel's own spline face.</summary>
    private static Shape Cavity(IGeometryKernel k, DomeCavity.Surface fit) => k is TarazedCad.Kernel.Brep.BrepKernel own
        ? own.CappedSpline(fit.Poles, fit.U, fit.V)
        : k.Deserialize(System.Text.Encoding.ASCII.GetBytes(DomeCavity.Brep(fit)));

    /// <summary>What the second way is called where a wall was made by it (the dome tests and the probe ask).</summary>
    private static string FittedWay(IGeometryKernel k) => k is TarazedCad.Kernel.Brep.BrepKernel ? "the Tarazed kernel's fitted face" : "OpenCascade's text";

    /// <summary>
    /// Hollows an exact dome by cutting out a cavity whose top is one smooth face fitted to the true offset surface
    /// within <see cref="DomeCavity.Tolerance"/> (see <see cref="DomeCavity"/>): in OpenCascade's BRep text, or the
    /// Tarazed kernel's own spline face where it works alone. Null when the kernel takes neither, the fit cannot reach
    /// the tolerance, or the kernel finds the cavity or the cut invalid.
    /// </summary>
    private static Shape? SmoothWall(IGeometryKernel k, Frame3d f, double a, double b, double c, double t, Shape outer)
    {
        if (!TakesFittedFaces(k)) return null;
        var fit = DomeCavity.Fit(a, b, c, t);
        if (fit == null) return null;
        try
        {
            var cavity = Cavity(k, fit);
            if (!k.IsValid(cavity, out _)) return null;
            var r = k.Boolean(BooleanOp.Subtract, outer, new[] { k.Transform(cavity, f.ToMatrix()) });
            return k.IsValid(r, out _) && (k is not TarazedCad.Kernel.Brep.BrepKernel || k.Solids(r).Count == 1) ? Way(FittedWay(k), r) : null;
        }
        catch (KernelException) { return null; }
    }

    // ------------------------------------------------------------------ exact routes

    private static Shape Hemisphere(IGeometryKernel k, Frame3d f, double r, double t)
    {
        // Profile in the plane through the axis: x radial (along the base's X), y up the axis.
        var pf = new Frame3d(f.Origin, f.XDir, f.ZDir);
        var loop = t <= 0
            ? new Loop2d(new LineSeg2d(Vec2d.Zero, new Vec2d(r, 0)), new ArcSeg2d(Vec2d.Zero, r, 0, Math.PI / 2), new LineSeg2d(new Vec2d(0, r), Vec2d.Zero))
            : new Loop2d(new LineSeg2d(new Vec2d(r - t, 0), new Vec2d(r, 0)), new ArcSeg2d(Vec2d.Zero, r, 0, Math.PI / 2),
                new LineSeg2d(new Vec2d(0, r), new Vec2d(0, r - t)), new ArcSeg2d(Vec2d.Zero, r - t, Math.PI / 2, -Math.PI / 2));
        return k.Revolve(new PlanarProfile(pf, new Region2d(loop).Normalized()), new Axis3d(f.Origin, f.ZDir), MathX.TwoPi);
    }

    private static Shape Spheroid(IGeometryKernel k, Frame3d f, double a, double c)
    {
        var pf = new Frame3d(f.Origin, f.XDir, f.ZDir);
        // Quarter ellipse from (a, 0) to (0, c), its major axis whichever of the two is longer (start/sweep are the
        // ellipse's parametric angles).
        Curve2d arc = a >= c ? new EllipseSeg2d(Vec2d.Zero, a, c, 0, 0, Math.PI / 2) : new EllipseSeg2d(Vec2d.Zero, c, a, Math.PI / 2, -Math.PI / 2, Math.PI / 2);
        var loop = new Loop2d(new LineSeg2d(Vec2d.Zero, new Vec2d(a, 0)), arc, new LineSeg2d(new Vec2d(0, c), Vec2d.Zero));
        return k.Revolve(new PlanarProfile(pf, new Region2d(loop).Normalized()), new Axis3d(f.Origin, f.ZDir), MathX.TwoPi);
    }

    /// <summary>
    /// Oval base: a sphere scaled by (a, b, c), which is exact (an affine map of the sphere's rational B-spline), cut by
    /// the base plane, which keeps the base a true plane. The sphere's poles are put on the base's X axis first: then the
    /// dome face is one clean rectangle of the sphere's parameters, which the kernel's volume integration handles much
    /// better than a face around a pole (6e-5 against 2e-3 relative error, measured).
    /// </summary>
    private static Shape ScaledSphere(IGeometryKernel k, Frame3d f, double a, double b, double c, bool poleUp = false)
    {
        // A sphere of the largest semi-axis only ever shrinks, so the kernel's tolerances do not grow with the scale.
        double r = Math.Max(a, Math.Max(b, c));
        var m = f.ToMatrix() * Mat4d.Scale(new Vec3d(a / r, b / r, c / r)) * (poleUp ? Mat4d.Identity : Mat4d.Rotate(Vec3d.UnitY, Math.PI / 2));
        var full = k.Transform(k.Sphere(Vec3d.Zero, r), m);
        return k.Split(full, f.Plane).Positive ?? throw new KernelException("Oval dome: cutting the ellipsoid at its base failed.");
    }

    /// <summary>Index of the solid's planar face on the base plane (facing down).</summary>
    private static int BaseFace(IGeometryKernel k, Shape s, Frame3d f)
    {
        var m = k.Tessellate(s, TessellationOptions.Coarse);
        for (int i = 0; i < m.Faces.Count; i++)
            if (m.Faces[i].Kind == SurfaceKind.Plane && Vec3d.Dot(m.FaceNormal(i), f.ZDir) < -0.999
                && Math.Abs(Vec3d.Dot(m.FaceCentroid(i) - f.Origin, f.ZDir)) < 1e-6 * Math.Max(1, m.Bounds().Diagonal))
                return i;
        throw new KernelException("Oval dome: the base face was not found.");
    }

    /// <summary>
    /// How far the inner wall of an oval dome on an exact kernel may stray from the true offset (mm): 0.5 % of the wall,
    /// at least 5 µm and at most 20 µm. The rulings lie inside the true cavity, so the wall is never thinner by more
    /// than a quarter of this (the sections' splines) and never thicker by more than all of it.
    /// </summary>
    public static double OffsetTolerance(double t) => Math.Clamp(5e-3 * t, 0.005, 0.02);

    /// <summary>
    /// The fallback when <see cref="SmoothWall"/> fails. Hollows an exact dome whose kernel cannot offset its surface (an
    /// oval base: the scaled sphere's B-spline is only C0 at its knots, which the kernel's shell and offset refuse) by
    /// cutting the cavity out of it. The cavity is a ruled
    /// loft through horizontal sections of the exact offset surface p − t·n(p), each a closed C2 spline through points on
    /// it: sections are added until the straight rulings between them stay within <see cref="OffsetTolerance"/> of the
    /// true surface (checked at their middles, along the normal), and points until each spline does. The cavity stops
    /// half that tolerance below the inner top, where a tiny flat closes it. A smooth loft would need far fewer sections
    /// (each ruled band is a face of its own), but the kernel's smooth loft crashed or ran out of memory on some of these
    /// section sets; the ruled one did not.
    /// </summary>
    private static Shape CutOffsetWall(IGeometryKernel k, Frame3d f, double a, double b, double c, double t, Shape outer, List<string>? notes)
    {
        double tol = OffsetTolerance(t);
        double top = Offset(a, b, c, t, Math.PI / 2, 0).Z; // c - t
        for (int n = 32; ; n += n / 2)
        {
            if (TrySections(a, b, c, t, n, top, tol, out var heights, out var rings))
            {
                // One more section a wall thickness below the base (a straight continuation of the base section) lets the
                // cut open the base cleanly instead of meeting it in a plane.
                heights.Insert(0, -t);
                rings.Insert(0, rings[0]);
                var sections = heights.Select((h, i) => new PlanarProfile(new Frame3d(f.Origin + f.ZDir * h, f.XDir, f.YDir),
                    new Region2d(new Loop2d(PeriodicSpline(rings[i]))).Normalized())).ToList();
                var cavity = k.Loft(sections, new LoftOptions { Ruled = true });
                notes?.Add($"The inner wall is made of {heights.Count - 2} ruled bands, within {tol:0.###} mm of a constant wall: this kernel cannot offset the surface of an oval dome.");
                return Way("ruled bands", k.Boolean(BooleanOp.Subtract, outer, new[] { cavity }));
            }
            if (n >= 128) throw new FeatureException("This wall is too thick for the curvature of this oval dome to be built exactly; make it thinner.");
        }
    }

    /// <summary>
    /// Heights and points (n per section, at the outer surface's longitudes 2πi/n) of the cavity's sections from the base
    /// to just below the top. False when n points do not follow a section within tol/4 or the sections cannot be found.
    /// </summary>
    private static bool TrySections(double a, double b, double c, double t, int n, double top, double tol, out List<double> heights, out List<List<Vec2d>> rings)
    {
        heights = new List<double>(); rings = new List<List<Vec2d>>();
        // Sections at even steps of latitude along the X meridian (they crowd towards the top as the surface flattens).
        double H(double th) => Offset(a, b, c, t, th, 0).Z;
        if (LatitudeAt(a, b, c, t, top - tol / 2, 0) is not { } thTop) return false;
        var cache = new Dictionary<double, (List<Vec2d> Pts, List<Vec2d> Slope)?>();
        // The section at height h: its points, and at each the horizontal part of the surface normal, which turns a
        // horizontal miss into a distance from the surface (small where the surface is nearly flat, nothing along it).
        (List<Vec2d> Pts, List<Vec2d> Slope)? Section(double h)
        {
            if (cache.TryGetValue(h, out var got)) return got;
            var pts = new List<Vec2d>(n); var slope = new List<Vec2d>(n);
            for (int i = 0; i < n && pts.Count == i; i++)
            {
                double ph = MathX.TwoPi * i / n;
                if (LatitudeAt(a, b, c, t, h, ph) is not { } th) break;
                var q = Offset(a, b, c, t, th, ph);
                var nn = Normal(a, b, c, th, ph);
                pts.Add(new Vec2d(q.X, q.Y)); slope.Add(new Vec2d(nn.X, nn.Y));
            }
            (List<Vec2d>, List<Vec2d>)? r = pts.Count == n ? (pts, slope) : null;
            // The section of a convex body is convex: the points must turn left all the way round, once.
            if (r != null)
                for (int i = 0; i < n; i++)
                    if (Vec2d.Cross(pts[(i + 1) % n] - pts[i], pts[(i + 2) % n] - pts[(i + 1) % n]) <= 0) { r = null; break; }
            cache[h] = r;
            return r;
        }
        // Worst miss of the rulings between sections at these latitudes: the rulings' midpoints lie at the middle height,
        // so they are compared with the true section there, along the normal. NaN if a section cannot be found.
        double Worst(List<double> ths)
        {
            double worst = 0;
            for (int j = 0; j + 1 < ths.Count; j++)
            {
                double h0 = H(ths[j]), h1 = H(ths[j + 1]);
                if (Section(h0) is not { } s0 || Section(h1) is not { } s1 || Section((h0 + h1) / 2) is not { } sm) return double.NaN;
                for (int i = 0; i < n; i++) worst = Math.Max(worst, Math.Abs(Vec2d.Dot((s0.Pts[i] + s1.Pts[i]) / 2 - sm.Pts[i], sm.Slope[i])));
            }
            return worst;
        }
        List<double> Split(int count) => Enumerable.Range(0, count + 1).Select(j => thTop * j / count).ToList();
        // A ruling misses by about (step)² × curvature / 8, so the step count follows from a trial with 12, then grows
        // until the check passes. Fewer bands mean fewer faces (each band is one) and a faster cut.
        double w12 = Worst(Split(12));
        if (double.IsNaN(w12)) return false;
        int steps = Math.Max(12, (int)Math.Ceiling(12 * Math.Sqrt(w12 / tol)));
        List<double> ths;
        for (ths = Split(steps); ; ths = Split(steps = (int)Math.Ceiling(steps * 1.15)))
        {
            double w = Worst(ths);
            if (double.IsNaN(w) || steps > 400) return false;
            if (w <= tol) break;
        }
        // Each spline between its points: compare with the true section halfway between two of them.
        foreach (var th in ths)
        {
            double h = H(th);
            var r = Section(h)!.Value.Pts;
            var sp = PeriodicSpline(r);
            for (int i = 0; i < n; i++)
            {
                double ph = MathX.TwoPi * (i + 0.5) / n;
                if (LatitudeAt(a, b, c, t, h, ph) is not { } tm) return false;
                var q = Offset(a, b, c, t, tm, ph);
                var nn = Normal(a, b, c, tm, ph);
                if (Math.Abs(Vec2d.Dot(sp.PointAt((i + 0.5) / n) - new Vec2d(q.X, q.Y), new Vec2d(nn.X, nn.Y))) > tol / 4) return false;
            }
            heights.Add(h); rings.Add(r);
        }
        return true;
    }

    /// <summary>Point of the ellipsoid at parametric latitude th and longitude ph, in the base frame.</summary>
    private static Vec3d Outer(double a, double b, double c, double th, double ph) =>
        new(a * Math.Cos(th) * Math.Cos(ph), b * Math.Cos(th) * Math.Sin(ph), c * Math.Sin(th));

    /// <summary>Outward unit normal of the ellipsoid there (the gradient of x²/a² + y²/b² + z²/c²).</summary>
    private static Vec3d Normal(double a, double b, double c, double th, double ph) =>
        new Vec3d(Math.Cos(th) * Math.Cos(ph) / a, Math.Cos(th) * Math.Sin(ph) / b, Math.Sin(th) / c).Normalized();

    /// <summary>The inner wall surface: the outer point moved t along the inward normal.</summary>
    public static Vec3d Offset(double a, double b, double c, double t, double th, double ph) =>
        Outer(a, b, c, th, ph) - Normal(a, b, c, th, ph) * t;

    /// <summary>
    /// Latitude at which the inner surface along longitude ph reaches height h, by bisection; null when the height does
    /// not rise steadily along that meridian (then a bisection could land on the wrong one of several crossings).
    /// </summary>
    private static double? LatitudeAt(double a, double b, double c, double t, double h, double ph)
    {
        double lo = -Math.PI / 2, hi = Math.PI / 2;
        for (int i = 0; i < 64; i++)
        {
            double m = (lo + hi) / 2;
            if (Offset(a, b, c, t, m, ph).Z < h) lo = m; else hi = m;
        }
        double th = (lo + hi) / 2, d = 1e-4;
        double z0 = Offset(a, b, c, t, Math.Max(-Math.PI / 2, th - d), ph).Z, z1 = Offset(a, b, c, t, Math.Min(Math.PI / 2, th + d), ph).Z;
        return z1 > z0 ? th : null;
    }

    /// <summary>
    /// Closed C2 cubic spline through the points (uniform parameters), written as a clamped B-spline: the periodic
    /// interpolant's control points solve (D[i-1] + 4 D[i] + D[i+1]) / 6 = Q[i]; inserting the knot 0 twice (Boehm)
    /// gives the clamped start (D[-1] + 4 D[0] + D[1]) / 6, (2 D[0] + D[1]) / 3, and the same at the end.
    /// </summary>
    internal static SplineSeg2d PeriodicSpline(IReadOnlyList<Vec2d> q)
    {
        int n = q.Count;
        var d = q.ToArray();
        // Gauss–Seidel: the system is diagonally dominant (4 against 1 + 1), so each sweep at least halves the error.
        for (int it = 0; it < 80; it++)
            for (int i = 0; i < n; i++) d[i] = (q[i] * 6 - d[(i + n - 1) % n] - d[(i + 1) % n]) / 4;
        Vec2d P(int j) => d[((j - 1) % n + n) % n];
        var cps = new List<Vec2d>(n + 3) { (P(0) + P(1) * 4 + P(2)) / 6, (P(1) * 2 + P(2)) / 3 };
        for (int j = 2; j <= n; j++) cps.Add(P(j));
        cps.Add((P(n) + P(n + 1) * 2) / 3);
        cps.Add((P(n) + P(n + 1) * 4 + P(n + 2)) / 6);
        return new SplineSeg2d(cps, 3);
    }

    // ------------------------------------------------------------------ mesh kernel

    /// <summary>
    /// The dome as a closed triangle mesh in frame f: a latitude/longitude grid on the ellipsoid (parametric angles, which
    /// crowd where the surface bends most), the same grid moved t along the inward normal for the inner face, and the
    /// base disc or ring. Steps are those of a sphere of the longest semi-axis at <see cref="MeshChord"/> and at most 5°,
    /// so the facets stay within the chord tolerance (an affine image of a sphere's facets strays at most the largest
    /// scale factor times as far).
    /// </summary>
    public static ShapeMesh Mesh(Frame3d f, double a, double b, double c, double t, double d = 0)
    {
        // (d > 0: an inner wall. Its outside is the surface d inside the dome's, its inside the one d + t inside.)
        double rMax = Math.Max(a, Math.Max(b, c));
        int nLon = Math.Max(72, Curve2d.ArcSegments(rMax, MathX.TwoPi, MeshChord, 12, 720));
        nLon = (nLon + 3) / 4 * 4; // the same facets in all four quadrants
        int nLat = Math.Max(18, Curve2d.ArcSegments(rMax, Math.PI / 2, MeshChord, 4, 180));
        bool hollow = t > 0;
        ShapeMesh m = new();
        Vec3d W(Vec3d p) => f.Origin + f.XDir * p.X + f.YDir * p.Y + f.ZDir * p.Z;
        Vec3d Wv(Vec3d v) => (f.XDir * v.X + f.YDir * v.Y + f.ZDir * v.Z).Normalized();
        m.Faces.Add(new MeshFace { Kind = SurfaceKind.Other });                                               // 0 outer
        m.Faces.Add(new MeshFace { Kind = SurfaceKind.Plane, Origin = f.Origin, Direction = -f.ZDir });        // 1 base
        if (hollow) m.Faces.Add(new MeshFace { Kind = SurfaceKind.Other });                                   // 2 inner

        // Rings bottom (latitude 0) to just below the top, then the top vertex; vertices are not shared between faces.
        int[,] Grid(bool inner)
        {
            var ids = new int[nLat, nLon];
            for (int j = 0; j < nLat; j++)
            {
                double th = Math.PI / 2 * j / nLat;
                for (int i = 0; i < nLon; i++)
                {
                    double ph = MathX.TwoPi * i / nLon;
                    var n = Normal(a, b, c, th, ph);
                    var p = inner ? Offset(a, b, c, d + t, th, ph) : d > 0 ? Offset(a, b, c, d, th, ph) : Outer(a, b, c, th, ph);
                    ids[j, i] = m.AddVertex(W(p), inner ? -Wv(n) : Wv(n));
                }
            }
            return ids;
        }
        void Surface(int face, bool inner)
        {
            var g = Grid(inner);
            int apex = m.AddVertex(W(new Vec3d(0, 0, inner ? c - d - t : c - d)), inner ? -f.ZDir : f.ZDir);
            // Outward normal = ∂/∂longitude × ∂/∂latitude, so (j,i) → (j,i+1) → (j+1,i+1) faces out; the inner face (seen
            // from the cavity) is wound the other way.
            void Tri(int p, int q, int r) { if (inner) m.AddTriangle(p, r, q, face); else m.AddTriangle(p, q, r, face); }
            for (int j = 0; j < nLat; j++)
                for (int i = 0; i < nLon; i++)
                {
                    int i1 = (i + 1) % nLon;
                    if (j + 1 < nLat) { Tri(g[j, i], g[j, i1], g[j + 1, i1]); Tri(g[j, i], g[j + 1, i1], g[j + 1, i]); }
                    else Tri(g[j, i], g[j, i1], apex);
                }
        }
        Surface(0, false);
        // Base: the outer and inner bottom rings again, with the base's own (downward) normals.
        var outerRing = new int[nLon]; var innerRing = new int[nLon];
        for (int i = 0; i < nLon; i++)
        {
            double ph = MathX.TwoPi * i / nLon;
            outerRing[i] = m.AddVertex(W(d > 0 ? Offset(a, b, c, d, 0, ph) : Outer(a, b, c, 0, ph)), -f.ZDir);
            if (hollow) innerRing[i] = m.AddVertex(W(Offset(a, b, c, d + t, 0, ph)), -f.ZDir);
        }
        if (!hollow)
        {
            int centre = m.AddVertex(f.Origin, -f.ZDir);
            for (int i = 0; i < nLon; i++) m.AddTriangle(centre, outerRing[(i + 1) % nLon], outerRing[i], 1);
        }
        else
        {
            for (int i = 0; i < nLon; i++)
            {
                int i1 = (i + 1) % nLon;
                m.AddTriangle(outerRing[i], innerRing[i], innerRing[i1], 1);
                m.AddTriangle(outerRing[i], innerRing[i1], outerRing[i1], 1);
            }
            Surface(2, true);
        }
        return m;
    }
}
