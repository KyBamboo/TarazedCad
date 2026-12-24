using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace TarazedCad.Kernel.Brep;

/// <summary>
/// TarazedCad's own exact geometry kernel, written in C#: solids are true planes, cylinders, cones, spheres, tori,
/// swept and free-form surfaces joined along true lines, circles and splines (a "B-rep", boundary representation),
/// not triangles.
/// </summary>
/// <remarks>
/// <para>
/// Replacing OpenCascade in stages. What is here: the shape model (<see cref="BrepShape"/> and the classes in
/// Topology.cs), the primitives, extrude and revolve, moving and scaling by any matrix, the display mesh, exact
/// volume/area/centroid/inertia, bounds, a validity check, saving/loading, writing STEP files, splitting by a plane,
/// join/cut/intersect, fillets and chamfers on straight and circular edges, shell, draft and offset where the
/// body keeps its make-up, sweep along lines and arcs, and loft between outlines with the same number of sides.
/// What is not here yet throws a <see cref="KernelException"/> saying so (each file in Ops/ lists what it does
/// not cover), as does reading STEP.
/// </para>
/// <para>
/// Where things are: Geometry/ has the curve and surface formulas; Topology/ how faces, edges and vertices connect;
/// Ops/ the constructions, the split, the booleans and the blends; Query/ the mesh, the integrals and the bounds;
/// Exchange/ the file formats.
/// </para>
/// </remarks>
public sealed class BrepKernel : IGeometryKernel, ICylinderWrapKernel
{
    public string Name => "Tarazed B-rep kernel";

    public KernelCaps Capabilities =>
        KernelCaps.Primitives | KernelCaps.Extrude | KernelCaps.ExtrudeTaper | KernelCaps.FromMesh | KernelCaps.Revolve | KernelCaps.ExactBrep | KernelCaps.Serialize | KernelCaps.FaceProfile | KernelCaps.StepExport | KernelCaps.Split | KernelCaps.Booleans | KernelCaps.FilletStraight | KernelCaps.ChamferStraight | KernelCaps.Shell | KernelCaps.Draft | KernelCaps.Offset | KernelCaps.Loft;

    private BrepShape S(Shape s) => s as BrepShape ?? throw new KernelException(s == null ? "Shape is null." : "The shape belongs to a different geometry kernel.");
    private BrepShape New(IEnumerable<Solid> solids) => new(this, solids);
    private KernelException NotYet(string what) => new($"The {Name} cannot {what} yet.");

    // ---- primitives ----
    public Shape Box(Frame3d frame, double sx, double sy, double sz) => New(new[] { Primitives.Box(frame, sx, sy, sz) });
    public Shape Cylinder(Frame3d frame, double radius, double height) => New(new[] { Primitives.Cylinder(frame, radius, height) });
    public Shape Cone(Frame3d frame, double r1, double r2, double height) => New(new[] { Primitives.Cone(frame, r1, r2, height) });
    public Shape Sphere(Vec3d center, double radius) => New(new[] { Primitives.Sphere(center, radius) });
    public Shape Torus(Frame3d frame, double majorRadius, double minorRadius) => New(new[] { Primitives.Torus(frame, majorRadius, minorRadius) });

    /// <summary>
    /// A solid bounded by one smooth bicubic B-spline face and a flat one: the spline face closes round on itself
    /// along u (its first and last rows of control points the same) and comes to a point at the end of v (its last
    /// row of control points that one point); its edge at the start of v lies in a plane, and the flat face fills it.
    /// The hollow of an oval dome's wall, fitted to the true offset of its outside (DomeCavity in the dome feature),
    /// is such a solid: handed over as the kernel's own surface, it is taken out of the dome where moving the curved
    /// face in is refused (within a tenth of its bend). Knots are full knot vectors, both clamped.
    /// </summary>
    public Shape CappedSpline(Vec3d[,] poles, double[] uKnots, double[] vKnots)
    {
        int mu = poles.GetLength(0), mv = poles.GetLength(1);
        if (mu < 4 || mv < 4 || uKnots.Length != mu + 4 || vKnots.Length != mv + 4) throw new KernelException("A capped spline needs a bicubic net, four rows at least each way.");
        var surface = new BSplineSurface(3, 3, uKnots, vKnots, poles);
        if (!surface.UClosed) throw new KernelException("A capped spline closes round on itself along u.");
        var box = Box3d.Empty;
        foreach (var p in poles) box.Add(p);
        double size = Math.Max(1e-9, box.Diagonal);
        var tip = poles[0, mv - 1];
        for (int i = 0; i < mu; i++)
            if (Vec3d.Distance(poles[i, mv - 1], tip) > 1e-12 * size) throw new KernelException("A capped spline comes to one point at the end of v.");
        var row = Enumerable.Range(0, mu).Select(i => poles[i, 0]).ToArray();
        var column = Enumerable.Range(0, mv).Select(j => poles[0, j]).ToArray();
        double u0 = uKnots[0], u1 = uKnots[^1], v0 = vKnots[0], v1 = vKnots[^1];
        // The base edge (v at its start, closed, along u) and the seam (u at its start, from the base up to the point):
        // a clamped surface's first row and first column of control points are those curves' own.
        var foot = new Vertex(row[0]);
        var top = new Vertex(tip);
        var rim = new Edge(new BSpline3(3, uKnots, row), u0, u1, foot, foot);
        var seam = new Edge(new BSpline3(3, vKnots, column), v0, v1, foot, top);
        // Its natural side faces out of the solid: along u round the axis, along v up to the point, the normal out.
        var wall = Make.Rect(surface, true, u0, u1, v0, v1, rim, seam, null, seam, topPoint: top);
        // The flat face: the plane of the rim, facing away from the point.
        var middle = row.Take(mu - 1).Aggregate(Vec3d.Zero, (acc, x) => acc + x) * (1.0 / (mu - 1));
        var normal = Vec3d.Zero;
        for (int i = 0; i + 1 < mu; i++) normal += Vec3d.Cross(row[i] - middle, row[i + 1] - middle);
        if (!(normal.Length > 0)) throw new KernelException("A capped spline's base edge does not enclose a flat face.");
        if (Vec3d.Dot(normal, tip - middle) > 0) normal = -normal;
        normal = normal.Normalized();
        if (row.Any(x => Math.Abs(Vec3d.Dot(x - middle, normal)) > 1e-9 * size)) throw new KernelException("A capped spline's base edge is not flat.");
        var plane = Make.Plane(middle, normal, row[0] - middle);
        var floor = Make.Planar(plane, true, new[] { new[] { (rim, true) } });
        var made = New(new[] { new Solid(new[] { wall, floor }) });
        if (Problem(made) is { } problem) throw new KernelException("A capped spline did not come out sound: " + problem);
        return made;
    }

    // ---- sketch-based features ----
    public Shape Extrude(PlanarProfile profile, double start, double end, double taperAngle = 0)
    {
        if (!(Math.Abs(taperAngle) > 1e-12)) return New(Sweeps.Extrude(profile, start, end));
        // Tapered: the outline drawn in (or let out) as it rises (see Taper.cs). Checked before it is given out.
        BrepShape made;
        try { made = New(Taper.Extrude(profile, start, end, taperAngle)); }
        catch (Exception e) when (e is not KernelException) { throw new KernelException($"The {Name} could not taper this extrude ({e.Message})", e); }
        if (Problem(made) is { } problem) throw new KernelException($"The {Name}'s tapered extrude did not come out right ({problem})");
        return made;
    }

    public Shape Revolve(PlanarProfile profile, Axis3d axis, double angle) => New(Sweeps.Revolve(profile, axis, angle));
    /// <summary>
    /// Flat regions wrapped round a cylinder, each a solid between two radii with walls that run squarely outwards
    /// (see Wrap.cs): what Emboss raises on a cylindrical face or cuts into it. Checked before it is given out.
    /// </summary>
    public Shape WrapOnCylinder(IReadOnlyList<Region2d> regions, Axis3d axis, Vec3d xRef, double refRadius, double r0, double r1)
    {
        var basis = CylinderWrap.Basis(axis, xRef, refRadius, r0, r1);
        CylinderWrap.CheckSpan(regions, refRadius);
        BrepShape made;
        try { made = New(Wrap.OnCylinder(regions.Select(r => r.Normalized()).ToList(), axis.Origin, basis, refRadius, r0, r1)); }
        catch (Exception e) when (e is not KernelException) { throw new KernelException($"The {Name} could not wrap this outline round the cylinder ({e.Message})", e); }
        if (Problem(made) is { } problem) throw new KernelException($"The {Name}'s wrap round the cylinder did not come out right ({problem})");
        return made;
    }
    /// <summary>
    /// A profile of straight sides moved along a screw about an axis in its plane (the groove of a thread, see
    /// Helical.cs). Checked before it is given out.
    /// </summary>
    public Shape HelicalSweep(PlanarProfile profile, Axis3d axis, double pitch, double turns, bool leftHanded = false)
    {
        BrepShape made;
        try { made = New(Helical.Sweep(profile, axis, pitch, turns, leftHanded)); }
        catch (Exception e) when (e is not KernelException) { throw new KernelException($"The {Name} could not make this helical sweep ({e.Message})", e); }
        if (Problem(made) is { } problem) throw new KernelException($"The {Name}'s helical sweep did not come out right ({problem})");
        return made;
    }
    /// <summary>
    /// Sweep a profile along a path (see <see cref="PathSweeps"/>): lines, arcs, parts of ellipses and splines,
    /// running smoothly into each other or, between straight stretches, meeting at corners that are mitred; with
    /// a twist and a changing size if asked. Checked before it is given out: a proper closed solid whose faces do
    /// not pass through each other.
    /// </summary>
    public Shape Sweep(PlanarProfile profile, Path3d path, SweepOptions options)
    {
        BrepShape made;
        try { made = New(PathSweeps.Run(this, profile, path, options ?? new SweepOptions())); }
        // Anything unexpected inside is a case not covered, not a crash of the feature.
        catch (Exception e) when (e is not KernelException) { throw new KernelException($"The {Name} could not sweep this profile ({e.Message})", e); }
        if (Validity.Check(made) is { } problem) throw new KernelException($"The {Name}'s sweep did not come out right ({problem})");
        if (Retarget.PassThrough(this, made, everywhere: true)) throw PathSweeps.Final("The sweep does not fit: the body would pass through itself (the path comes back across where the profile has already been, or turns too sharply for the profile). Sweep it in parts that do not cross and join them.");
        return made;
    }
    /// <summary>
    /// Loft through sections (see <see cref="Lofts"/>), in a row or closed into a ring; outlines with different
    /// numbers of sides have their sides cut to match. Flat faces, cylinders and cones where the sides allow,
    /// spline surfaces otherwise. Checked before it is given out: a proper closed solid whose faces do not pass
    /// through each other.
    /// </summary>
    public Shape Loft(IReadOnlyList<PlanarProfile> sections, LoftOptions options)
    {
        BrepShape made;
        try { made = New(Lofts.Run(sections, options ?? new LoftOptions())); }
        // Anything unexpected inside is a case not covered, not a crash of the feature.
        catch (Exception e) when (e is not KernelException) { throw new KernelException($"The {Name} could not loft these sections ({e.Message})", e); }
        if (Validity.Check(made) is { } problem) throw new KernelException($"The {Name}'s loft did not come out right ({problem})");
        if (Retarget.PassThrough(this, made, everywhere: true)) throw new KernelException($"The {Name}'s loft did not come out right (it passes through itself).");
        return made;
    }

    // ---- modify ----

    /// <summary>
    /// Join, cut or intersect (see <see cref="Booleans"/>), one tool after the other. Each result is checked before it
    /// is used: a proper closed solid whose volume is possible for the operation. A case not covered, or a result
    /// that fails the check, is a <see cref="KernelException"/>.
    /// </summary>
    public Shape Boolean(BooleanOp op, Shape target, IReadOnlyList<Shape> tools)
    {
        var result = S(target);
        if (op == BooleanOp.Subtract && tools.Count >= 4 && Hollows(result, tools.Select(S).ToList()) is { } hollowed) return hollowed;
        double? volume = null;
        foreach (var tool in tools)
        {
            var whole = S(tool);
            try
            {
                var step = Combine(op, result, whole, volume);
                result = step.Made;
                volume = step.After;
            }
            // A tool of several solids that cannot go in as one goes in solid by solid. Two that touch along a
            // whole face (the solids of two profiles lying side by side) are, taken as one body, a body with a
            // wall inside it: two faces back to back, and where the wall ends four or six faces at one edge,
            // which pair off into no solid. One after the other they are joined, or cut away, like any two tools;
            // for what the body has in common with them, they are first made one.
            catch (KernelException) when (whole.Solids.Count > 1)
            {
                var pieces = whole.Solids.Select(s => New(new[] { s })).ToList();
                if (op == BooleanOp.Intersect) pieces = new List<BrepShape> { (BrepShape)Boolean(BooleanOp.Union, pieces[0], pieces.Skip(1).ToList<Shape>()) };
                foreach (var piece in pieces)
                {
                    var step = Combine(op, result, piece, volume);
                    result = step.Made;
                    volume = step.After;
                }
            }
        }
        return result;
    }

    /// <summary>
    /// Many small bodies cut out of one where each lies wholly inside its material, touching neither its skin nor
    /// one another (the cells of a wall infill: hundreds of small hollows): the answer is the body with each of
    /// them added as a hollow of its own, their faces turned inside out, and nothing has to be cut against
    /// anything. Done one after another the usual way, each cut checks and measures the whole body again, and
    /// ninety balls take twenty seconds.
    ///
    /// It is only taken where that is certain, and otherwise null is given back and the usual way is gone:
    ///  1. One solid, and each tool one solid.
    ///  2. No tool's box touches the box of any face of the body (the skin lies inside its faces' boxes, so a tool
    ///     whose box clears them all is all on one side of the skin); or, where it does, the ball the tool lies
    ///     in is clear of the body's mesh by more than the mesh is out; or, where that is not so either (a bay of
    ///     struts fills its wall from skin to skin: no ball round it is clear of anything), the tool's mesh and the
    ///     body's are nowhere nearer to each other than four times what a mesh may be out, measured triangle to
    ///     triangle and not just corner to triangle.
    ///  3. Which side: lines from the middle of the tool's box (or, for a tool that had to be measured mesh to
    ///     mesh, which may be bent round so that the middle of its box is not in it, from a place on its own
    ///     skin) in three directions must each pass through the body's display mesh an odd number of times. (The mesh of a flat face is exact but for the chords along
    ///     a curved outline, which a line may slip past; hence three, which must agree.)
    ///  4. No two tools touch: their boxes clear each other, or their balls do, or their meshes are apart, triangle
    ///     to triangle, by more than the meshes are out.
    ///  5. What is made passes the check every result has to pass.
    /// </summary>
    private BrepShape? Hollows(BrepShape body, List<BrepShape> tools)
    {
        if (body.Solids.Count != 1 || tools.Any(t => t.Solids.Count != 1)) return null;
        double size = Brep.Bounds.Of(body).Diagonal, gap = 1e-7 * (1 + size);
        static bool Apart(Box3d a, Box3d b, double by) =>
            a.Min.X > b.Max.X + by || b.Min.X > a.Max.X + by || a.Min.Y > b.Max.Y + by || b.Min.Y > a.Max.Y + by || a.Min.Z > b.Max.Z + by || b.Min.Z > a.Max.Z + by;
        var skin = body.Faces.Select(f => Brep.Bounds.Of(f)).ToList();
        var boxes = tools.Select(t => Brep.Bounds.Of(t)).ToList();
        if (boxes.Any(box => box.IsEmpty)) return null;

        var mesh = MeshToJudge(body, TessellationOptions.Default);
        double coarse = TessellationOptions.Default.LinearDeflection;
        var meshes = new ShapeMesh?[tools.Count];
        ShapeMesh MeshOf(int i) => meshes[i] ??= MeshToJudge(tools[i], TessellationOptions.Default);
        // The ball a tool lies in: about the middle of its box, as far as the farthest corner of its mesh and as
        // much again as the mesh may be out.
        var balls = new (Vec3d C, double R)?[tools.Count];
        (Vec3d C, double R) Ball(int i) => balls[i] ??= (boxes[i].Center, MeshOf(i).Positions.Max(p => Vec3d.Distance(p, boxes[i].Center)) + coarse);
        // 2, for a tool whose box does touch a face's box (inside a dome, every box does): its ball has to be clear
        // of the body's mesh by more than the mesh may be out. The ball is then all on one side of the skin.
        ProximitySet? all = null;
        // (A place that is certainly on the same side of the body's skin as the whole tool is.)
        var inside = boxes.Select(box => box.Center).ToArray();
        for (int i = 0; i < tools.Count; i++)
        {
            if (!skin.Any(f => !Apart(f, boxes[i], gap))) continue;
            if (all == null)
            {
                all = new ProximitySet();
                for (int t = 0; t < mesh.TriangleCount; t++) { var (a, b, c) = mesh.Triangle(t); all.AddTriangle(a, b, c, 0); }
                if (all.Count == 0) return null;
            }
            var (centre, radius) = Ball(i);
            if (all.Closest(centre)!.Value.Distance > radius + coarse + gap) continue;
            // Not clear as a ball: mesh against mesh.
            var own = MeshOf(i);
            var set = new ProximitySet();
            for (int t = 0; t < own.TriangleCount; t++) { var (a, b, c) = own.Triangle(t); set.AddTriangle(a, b, c, 0); }
            if (set.Count == 0 || ProximitySet.Closest(set, all)!.Value.Distance <= 4 * coarse + gap) return null;
            var (p, q, r) = own.Triangle(0);
            inside[i] = (p + q + r) / 3;
        }
        var ways = new[] { new Vec3d(0.5773, 0.4082, 0.7071).Normalized(), new Vec3d(-0.7372, 0.6124, 0.2857).Normalized(), new Vec3d(0.2113, -0.8660, 0.4532).Normalized() };
        // How many times a line from a point passes through the mesh; null where it runs along the edge of a triangle.
        int? Crossings(Vec3d from, Vec3d way)
        {
            int count = 0;
            for (int i = 0; i < mesh.TriangleCount; i++)
            {
                var (a, b, c) = mesh.Triangle(i);
                Vec3d e1 = b - a, e2 = c - a, h = Vec3d.Cross(way, e2);
                double det = Vec3d.Dot(e1, h);
                if (Math.Abs(det) < 1e-14 * e1.Length * e2.Length) continue;
                Vec3d s = from - a, q = Vec3d.Cross(s, e1);
                double u = Vec3d.Dot(s, h) / det, v = Vec3d.Dot(way, q) / det, t = Vec3d.Dot(e2, q) / det;
                if (t <= 0 || u < -1e-9 || v < -1e-9 || u + v > 1 + 1e-9) continue;
                if (u < 1e-9 || v < 1e-9 || u + v > 1 - 1e-9) return null;
                count++;
            }
            return count;
        }
        foreach (var place in inside)
            foreach (var way in ways)
                if (Crossings(place, way) is not { } crossed || crossed % 2 == 0) return null;

        double out_ = 4 * coarse + gap;
        var sets = new ProximitySet?[tools.Count];
        ProximitySet SetOf(int i)
        {
            if (sets[i] is { } have) return have;
            var set = new ProximitySet();
            var m = MeshOf(i);
            for (int t = 0; t < m.TriangleCount; t++) { var (a, b, c) = m.Triangle(t); set.AddTriangle(a, b, c, 0); }
            return sets[i] = set;
        }
        for (int i = 0; i < tools.Count; i++)
            for (int j = i + 1; j < tools.Count; j++)
            {
                if (Apart(boxes[i], boxes[j], gap)) continue;
                // (Or their balls clear each other.)
                if (Vec3d.Distance(Ball(i).C, Ball(j).C) > Ball(i).R + Ball(j).R + gap) continue;
                // Mesh against mesh, triangle to triangle.
                if (SetOf(i).Count == 0 || SetOf(j).Count == 0 || ProximitySet.Closest(SetOf(i), SetOf(j))!.Value.Distance <= out_) return null;
            }

        var made = new BrepShape(this, new[] { new Solid(body.Faces.Concat(tools.SelectMany(t => t.Faces.Select(f => new Face(f.Surface, !f.Sense, f.Loops))))) });
        return Validity.Check(made) == null ? made : null;
    }

    /// <summary>
    /// One body combined with one other, checked, with the three volumes that the check measured (so that a caller
    /// doing many steps in a row does not measure them again: measuring a body's volume costs more than combining
    /// it). <paramref name="known"/> is the first body's volume when the caller already has it.
    /// </summary>
    internal (BrepShape Made, double Before, double Tool, double After) Combine(BooleanOp op, BrepShape result, BrepShape t, double? known = null)
    {
        BrepShape? made = null; string? problem = null; KernelException? refused = null;
        StageClock.Inner("(outside the combining)");
        try { made = CombineUnchecked(op, result, t); StageClock.Inner("combining: the cutting"); problem = Validity.Check(made); StageClock.Inner("combining: the check of what came out"); }
        catch (KernelException e) when (!CameToNothing(e)) { refused = e; }
        if (made == null || problem != null)
        {
            // A result much smaller than what it was made of is checked more closely than its curves were kept
            // (see Booleans.FitWithin), and so is a small body's cut in a large one, in its own way: once more,
            // with the curves kept to a tenth of what the small thing is checked to. (The small thing: the result
            // if there is one, else the smaller of the two bodies.)
            double one = Brep.Bounds.Of(result).Diagonal, other = Brep.Bounds.Of(t).Diagonal;
            double small = Math.Max(1, made != null ? Brep.Bounds.Of(made).Diagonal : Math.Min(one, other)), large = Math.Max(1, Math.Max(one, other));
            BrepShape? again = null;
            if (small < 0.5 * large)
            {
                Booleans.FitWithin = 1e-8 * small;
                try { again = CombineUnchecked(op, result, t); }
                catch (KernelException) { }
                finally { Booleans.FitWithin = 0; }
            }
            if (again == null || Validity.Check(again) != null)
            {
                if (refused != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(refused).Throw();
                throw new KernelException($"The {Name}'s result did not come out right ({problem})");
            }
            made = again;
        }
        StageClock.Inner("combining: the second try");
        double va = known ?? MassProps.Compute(result).Volume, vb = MassProps.Compute(t).Volume, v = MassProps.Compute(made).Volume, slack = 1e-9 * (va + vb) + FittedSlack(result, t, made);
        StageClock.Inner("combining: the three volumes");
        bool possible = op switch
        {
            BooleanOp.Union => v >= Math.Max(va, vb) - slack && v <= va + vb + slack,
            BooleanOp.Intersect => v <= Math.Min(va, vb) + slack,
            _ => v <= va + slack && v >= va - vb - slack,
        };
        if (!possible) throw new KernelException($"The {Name}'s result did not come out right (its volume is not possible).");
        return (made, va, vb, v);
    }

    private const string Nothing = "TarazedCad.Boolean.Nothing";
    /// <summary>Whether a refusal says that combining the bodies leaves nothing (bodies with nothing in common have no intersection, whoever is asked), not that this kernel cannot combine them yet.</summary>
    internal static bool CameToNothing(KernelException refusal) => refusal.Data.Contains(Nothing);

    /// <summary>
    /// One body combined with one other and nothing checked: for a caller that does many steps in a row and checks
    /// the last result itself (checking a body costs several times what combining it does).
    /// </summary>
    internal BrepShape CombineUnchecked(BooleanOp op, BrepShape result, BrepShape t, bool touchOnly = false, Face? onlyCutter = null)
    {
        // Every combining of two bodies starts here, the long ways' many ones too: where work no longer wanted stops.
        KernelWork.Check();
        List<Solid> solids;
        // Two bodies that stand end to end on one flat face are joined there, with nothing to cut (see EndToEnd);
        // what comes of it is checked like any other join below, and if it is not right the general way is taken.
        List<Solid>? ended = null;
        if (op == BooleanOp.Union && !touchOnly && onlyCutter == null)
        {
            try { ended = EndToEnd.Join(result, t); if (ended != null && Problem(new BrepShape(this, ended)) != null) ended = null; }
            catch (Exception e) when (e is KernelException or ArgumentException or InvalidOperationException) { ended = null; }
        }
        if (ended != null) solids = ended;
        else
        try { solids = Booleans.Run(result, t, op, touchOnly, onlyCutter); }
        // Anything unexpected inside is a case not covered, not a crash of the feature.
        catch (Exception e) when (e is not KernelException) { throw new KernelException($"The {Name} could not combine these bodies ({e.Message})", e); }
        if (solids.Count == 0)
        {
            var nothing = new KernelException($"The {Name} got nothing out of combining these bodies.");
            nothing.Data[Nothing] = true;
            throw nothing;
        }
        return New(solids);
    }

    /// <summary>What is wrong with a body as a body (null when nothing is): the check every result of this kernel passes before it is given out.</summary>
    internal static string? Problem(BrepShape shape) => Validity.Check(shape);

    /// <summary>
    /// How far off a volume may be on account of edges that are fitted splines (where a ring is cut at a slant, or
    /// two round faces cross): such an edge follows both its faces to within the modelling tolerance, not exactly,
    /// which leaves a sliver that wide along it between them. Nothing for bodies with exact edges only.
    /// </summary>
    private static double FittedSlack(params BrepShape[] shapes)
    {
        double slack = 0;
        foreach (var shape in shapes)
        {
            double length = 0;
            foreach (var e in shape.Edges())
            {
                if (e.Curve is not BSpline3 { Degree: 3, Weights: null }) continue;
                var last = e.At(e.T0);
                for (int k = 1; k <= 32; k++) { var p = e.At(e.T0 + (e.T1 - e.T0) * k / 32); length += Vec3d.Distance(last, p); last = p; }
            }
            if (length == 0) continue;
            double size = Math.Max(1, Brep.Bounds.Of(shape).Diagonal);
            slack = Math.Max(slack, 1e-8 * size * length * size);
        }
        return slack;
    }

    public Shape Fillet(Shape shape, IReadOnlyList<int> edges, double radius)
    {
        KernelWork.Check();
        _bossSaid = null;
        Rolling.Folded = null;
        try
        {
            var made = Blended(shape, edges, radius, true, null);
            // (A round whose surface folds over on itself is not handed out: see Rolling.Folded.)
            if (Rolling.Folded is { Count: > 0 } folded && S(made).Faces.Any(f => folded.Any(x => ReferenceEquals(x, f.Surface))))
                throw new KernelException(Rolling.FoldsOverWords);
            return made;
        }
        // Refused in the words of something this kernel cannot do yet. Where what it found is in truth that a
        // round of this size has no room there, that is what is said: see DoesNotFitHere. (Looked into here and
        // nowhere further in: every way a round is made has been tried by now, and each goes by the words the
        // one before it said. Nothing that was made is made differently for this.)
        catch (KernelException said) when (!Blend.CannotBe(said) && said.Message.Contains("cannot round here yet"))
        {
            KernelException? truer = null;
            try { truer = DoesNotFitHere(S(shape), edges, radius, said); }
            catch (KernelException) { }
            if (truer != null) throw truer;
            throw;
        }
        finally { _bossSaid = null; Rolling.Folded = null; }
    }

    /// <summary>What the two goes of <see cref="RoundABoss"/> said, where that was that a face is not wide enough (see DoesNotFitHere).</summary>
    [ThreadStatic] private static KernelException? _bossSaid;

    /// <summary>
    /// For a round refused as one this kernel "cannot round here yet": the refusal it should have been where the
    /// kernel has itself found, in refusing, that no round of that size has room there. Null otherwise, and the
    /// words stand. Three findings count, and nothing else does (not what was picked, not that a smaller round
    /// would be made):
    ///
    /// 1. A round all the way round a closed run left a face beside it with an outline that crosses itself
    ///    (Rolling.NoRoom). A closed run has no end where its round could pass over onto another face, so one
    ///    of its two faces is not wide enough for it.
    ///
    /// 2. Something joined onto a body with every edge round it picked (<see cref="RoundABoss"/>), where one of
    ///    the two goes says a face beside the edge is not wide enough: the rim's round by itself, which that
    ///    corner's shape has whole, or the round at the foot with the rim's round made (a post that stands less
    ///    than two radii proud).
    ///
    /// 3. A picked edge that simply ends at a corner (no other picked edge comes in there), whose round cannot
    ///    end there: taken by itself on the body as it is, the ball rolled on past the corner does not come
    ///    clear of the face across the end (Rolling.EndsAlone), and at a smaller radius it does. Such a round
    ///    would have to carry on along edges that were not picked, or stop short with an end of its own, and
    ///    neither is done (the author's ruling, v148): it does not fit, and the radius at which the ball does come
    ///    clear is said. Asked only where the refusal is that very test's ("does not run out through the face
    ///    at the end of the edge"); a second round stopped at a first one (the corner where an outside and an
    ///    inside edge meet, both picked) is refused in the same words and is not this: taken by themselves
    ///    those edges do end, and such a corner is never told that it does not fit (nor is a pick that has one
    ///    anywhere, whatever else in it does not end).
    ///
    /// The asking in 3 is the first part of a run only (the ball rolled past the ends; nothing fitted or cut):
    /// once per run of picked edges, and up to nine times more at smaller radii for the one that does not end.
    /// </summary>
    private KernelException? DoesNotFitHere(BrepShape body, IReadOnlyList<int> edges, double radius, KernelException said)
    {
        const string narrow = "The fillet does not fit: a face beside the edge is not wide enough for it.";
        if (said.Data.Contains(Rolling.NoRoom)) return new KernelException(narrow);
        if (_bossSaid != null) return new KernelException(narrow);
        if (!said.Message.Contains("a round that does not run out through the face at the end of the edge")) return null;
        var all = body.Edges();
        var picked = new HashSet<Edge>(edges.Where(i => i >= 0 && i < all.Count).Select(i => all[i]).Where(e => HasCorner(body, e)), ReferenceEqualityComparer.Instance);
        var had = new HashSet<Edge>(all, ReferenceEqualityComparer.Instance);
        bool Known(Edge x) => had.Contains(x);
        bool Asked(Edge x) => picked.Contains(x);
        bool Clear(Edge e, double r) => Rolling.EndsAlone(this, body, e, r, Known, Asked) is { Ends: true };
        // Not where a picked outside edge and a picked inside edge meet at a corner anywhere in what was picked:
        // that corner is refused in the same words, at every radius, for want of a way to make it, and a pick
        // that has one is not to be told that it would fit if only it were smaller.
        bool? Outside(Edge x, Vertex v)
        {
            var faces = Rolling.Between(body, x);
            if (faces.Count != 2 || ReferenceEquals(faces[0].F, faces[1].F)) return null;
            try { return Blend.Corner(x, faces, ReferenceEquals(x.V0, v) ? x.T0 : x.T1).Convex; }
            catch (KernelException) { return null; }
        }
        foreach (var v in picked.SelectMany(x => new[] { x.V0, x.V1 }).Distinct<Vertex>(ReferenceEqualityComparer.Instance))
        {
            var kinds = picked.Where(x => ReferenceEquals(x.V0, v) || ReferenceEquals(x.V1, v)).Select(x => Outside(x, v)).ToList();
            if (kinds.Contains(true) && kinds.Contains(false)) return null;
        }
        var seen = new HashSet<Edge>(ReferenceEqualityComparer.Instance);
        foreach (var e in picked)
        {
            if (!seen.Add(e)) continue;
            var run = Rolling.RunOf(body, e, Known, Asked);
            seen.UnionWith(run);
            if (Rolling.EndsAlone(this, body, e, radius, Known, Asked) is not { Ends: false, At: { } corner }) continue;
            // (Not where another picked edge comes in at that corner: what happens there is between the two.)
            if (all.Any(x => picked.Contains(x) && !run.Any(y => ReferenceEquals(y, x)) && (ReferenceEquals(x.V0, corner) || ReferenceEquals(x.V1, corner)))) continue;
            // At what radius the ball does come clear: looked for at these parts of the one asked, and it has
            // to be clear at every smaller one tried as well (a matter of size, then, and not of the corner's
            // make-up, at which no ball of any size would come clear).
            var parts = new[] { 0.75, 0.5, 0.375, 0.25, 0.125 };
            var clear = parts.Select(part => Clear(e, part * radius)).ToList();
            int first = clear.IndexOf(true);
            if (first < 0 || clear.Skip(first).Any(c => !c)) continue;
            double fits = parts[first], tooBig = first == 0 ? 1 : parts[first - 1];
            for (int halving = 0; halving < 4; halving++)
            {
                double middle = 0.5 * (fits + tooBig);
                if (Clear(e, middle * radius)) fits = middle; else tooBig = middle;
            }
            // (Said to two figures, rounded down.)
            double at = fits * radius, unit = Math.Pow(10, Math.Floor(Math.Log10(at)) - 1);
            string about = (Math.Floor(at / unit) * unit).ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);
            return new KernelException("The fillet does not fit: the round has nowhere to end at the corner where a picked edge ends. Rolled on past the corner, the ball does not come clear of the face across the end of the edge; " +
                $"with a radius of about {about} or less it does.");
        }
        return null;
    }
    /// <summary>
    /// With a second distance: the first is measured along the face of each picked edge that comes first among the
    /// body's faces, the second along the other (OpenCascade's rule, and the mesh kernel's). Along a run of edges
    /// that carry on as each other the chamfer keeps its sides from the edge picked first.
    /// </summary>
    public Shape Chamfer(Shape shape, IReadOnlyList<int> edges, double distance, double? distance2 = null)
    {
        KernelWork.Check();
        try { return Blended(shape, edges, distance, false, distance2); }
        // Last of all, where every way has said no: corners whose patch is made by cutting the corner back to it
        // first (see PatchedCorners). Tried only here, so that nothing made before is made another way.
        // (Only for the refusals it answers: a chamfer that does not run out through the face at the end of its
        // edge, which is where the third edge's chamfer at such a corner stops; and an edge that the round does not
        // end on, which is the refusal at the foot of a ball standing in a slot (70.4 of the list), where the third
        // edge, the slot's rim, is one the exact tools take: for that refusal, only where a corner's third edge is
        // such an edge, so that the many refusals in those words elsewhere (a thread's corners) are not slowed by
        // a second try that cannot come out.)
        catch (KernelException e) when (distance2 == null && distance > 0 && shape is BrepShape body
            && (e.Message.Contains("does not run out through the face at the end of the edge") ? PatchedCorners(body, edges, distance)
                : e.Message.Contains("an edge that the round does not end on") ? PatchedCorners(body, edges, distance, exactThirdOnly: true) : null) is { } patched) { return patched; }
    }

    /// <summary>
    /// Whether an edge has a corner along it that a round or chamfer could take off: it lies between two different
    /// faces, and they do not run into each other smoothly all the way along it.
    /// </summary>
    private static bool HasCorner(BrepShape body, Edge e)
    {
        if (e.IsDegenerate || e.Curve == null) return false;
        var between = Rolling.Between(body, e);
        if (between.Count != 2 || ReferenceEquals(between[0].F, between[1].F)) return false;
        for (int k = 0; k <= 4; k++)
        {
            // (Not at the very ends, where an edge may come in along a pole.)
            double t = e.T0 + (e.T1 - e.T0) * (0.02 + 0.96 * k / 4);
            var along = e.Curve.Deriv(t);
            if (!(along.Length > 0)) continue;
            var uv = between[0].C.Pcurve.At(t); var uv2 = between[1].C.Pcurve.At(t);
            var into = Vec3d.Cross(between[0].F.Surface.Normal(uv.X, uv.Y), between[0].C.Forward ? along : -along).Normalized();
            if (Math.Abs(Vec3d.Dot(into, between[1].F.Outward(uv2.X, uv2.Y).Normalized())) >= 1e-7) return true;
        }
        return false;
    }

    /// <summary>
    /// Rounds on outside and inside edges that meet at a corner (the top of a lower block beside a taller one: the
    /// inside edge along the taller block, the outside edges at either end of it), done in two goes.
    ///
    /// First the outside edges, the usual way. Each of those rounds ends on the face the inside edge runs along,
    /// and leaves an arc there: the outline of its own cross-section, where the two faces of the inside edge used
    /// to meet in a corner and now meet round a bend. Then the inside edges, each as what is left of it: its
    /// round follows that arc as the edge's own continuation (a piece of a ring), which is what a ball rolled
    /// along the inside of the corner does when the corner's other side has been rounded off.
    ///
    /// At the arc's far end the next edge usually carries on smoothly too (the upright inside edge below the
    /// arc), and it was not picked. So in the second go a run may carry on only along edges that are new (made
    /// by the first go) or were in a picked inside edge's own run to begin with; where it would have to carry on
    /// along any other, the round stops there with a flat end (Rolling: End.Stops).
    ///
    /// Where several inside edges were picked that meet each other (the floor of a slot cut into a block's side:
    /// the edges along its two walls and the one along its back), they are rolled one after another, and each
    /// crosses the ones before it at the corner where they meet, as two rounds made in turn do (Rolling: RunsOut).
    /// The round made first ends on the wall beside it in an arc, and that arc leaves the corner in the very
    /// direction the next inside edge arrives in. It is not an edge for the next round to carry on along (it
    /// would turn up along the first round instead of crossing it), and not one to stop at with a flat end either:
    /// Rolling is told which edges this go's own rounds have made.
    /// Null where any of that does not come out; the caller then says what was said before.
    /// </summary>
    /// <param name="feet">What the caller has put together to go on between the two goes (see OnARoundSide).</param>
    /// <param name="carry">Where the second go may carry on although the edge there was not picked (each says of a place whether it is on such an edge): the helper block's own edge with a round side, beyond the body (see OnARoundSide).</param>
    /// <param name="refused">If given: told what stopped the two goes, where they do not come out (see <see cref="RoundABoss"/>).</param>
    /// <param name="stops">Called by <see cref="RoundABoss"/> for a boss part of which was picked: where the second go stops with a flat end, it may do so between faces that are not flat (Rolling.StopsOnRound).</param>
    /// <param name="boss">Called by <see cref="RoundABoss"/>: the first go's rounds are fitted surfaces and an edge may carry on beside one to its accuracy (Blend.BesideRounds); and an inside edge that the run of the one before it has taken up, as its own continuation, is not rolled again.</param>
    private Shape? InTwoGoes(Shape shape, IReadOnlyList<int> edges, double size, bool flush = true, IReadOnlyList<Shape>? feet = null, IReadOnlyList<Func<Vec3d, bool>>? carry = null, bool boss = false, Action<KernelException>? refused = null, bool stops = false)
    {
        bool said = Blend.BesideRounds, stopped = Rolling.StopsOnRound;
        try
        {
            var body = S(shape);
            var all = body.Edges();
            double span = Brep.Bounds.Of(body).Diagonal, near = 1e-7 * (1 + span);
            var outside = new List<int>(); var inside = new List<Edge>();
            foreach (int i in edges.Distinct())
            {
                if (i < 0 || i >= all.Count || all[i].Curve == null || all[i].IsDegenerate) return null;
                if (Blend.Corner(all[i], Rolling.Between(body, all[i])).Convex) outside.Add(i); else inside.Add(all[i]);
            }
            if (outside.Count == 0 || inside.Count == 0) return null;
            // The edges of the body as it was that the second go may not carry on along: all but the inside edges'
            // own runs.
            var own = new HashSet<Edge>(inside.SelectMany(e => Rolling.RunOf(body, e)), ReferenceEqualityComparer.Instance);
            var barred = all.Where(x => x.Curve != null && !x.IsDegenerate && !own.Contains(x)).ToList();
            // (Whether an edge of the new body is one of those, or what is left of one: it lies along it.)
            bool Along(Edge x, Edge old) => LiesAlong(x, old, near);
            var first = S(Blended(body, outside, size, true, null, false));
            // (What the caller has to put on between the two goes: see OnARoundSide.)
            if (feet is { Count: > 0 }) first = S(Boolean(BooleanOp.Union, first, feet));
            var now = first.Edges();
            var again = new List<int>();
            foreach (var e in inside)
            {
                int found = now.FindIndex(x => x.Curve != null && !x.IsDegenerate && Along(x, e));
                if (found < 0) return null;
                again.Add(found);
            }
            // The second go: each inside edge rolled (the exact way would carry on down the edge beyond, having no
            // way to be told not to), as what is left of it after the ones before.
            var shorter = new Dictionary<Edge, Edge>(ReferenceEqualityComparer.Instance);
            Edge Now(Edge e) { while (shorter.TryGetValue(e, out var next)) e = next; return e; }
            var asked = again.Select(i => now[i]).ToList();
            // (An edge made by one of this go's own rounds: the body had no such edge after the first go, and it is
            // not what is left of one that had to be cut back.)
            var had = new HashSet<Edge>(now, ReferenceEqualityComparer.Instance);
            bool Made(Edge x) => x.Curve != null && !x.IsDegenerate && !had.Contains(x) && !shorter.Values.Any(v => ReferenceEquals(v, x));
            bool Carries(Edge x) => carry != null && carry.Any(on => new[] { 0.25, 0.5, 0.75 }.All(part => on(x.At(x.T0 + part * (x.T1 - x.T0)))));
            bool MayChain(Edge x) => x.Curve == null || x.IsDegenerate || (!Made(x) && (Carries(x) || !barred.Any(old => Along(x, old))));
            bool Asked(Edge x) => asked.Any(p => ReferenceEquals(Now(p), x));
            var result = first;
            // (For a boss: the edges each run has gone along. The inside round that follows the outside round's
            // arc comes out of it onto the next picked inside edge and takes that with it.)
            var taken = new HashSet<Edge>(ReferenceEqualityComparer.Instance);
            Blend.BesideRounds = boss; Rolling.StopsOnRound = stops;
            foreach (var e in asked)
            {
                var edge = Now(e);
                if (boss)
                {
                    if (taken.Contains(edge)) continue;
                    taken.UnionWith(Rolling.RunOf(result, edge, MayChain, Asked));
                }
                result = Rolling.Run(this, result, edge, size, shorter, MayChain, false, null, Asked, true, null, Made);
            }
            // (Every picked inside edge has to have gone into a round for the whole of it. The first go may cut
            // one into runs that do not meet: a lug on a ball, with a round so wide on an outside edge that the
            // ball shows through it. Only the run found first was rolled above and the other would be left
            // sharp, in a body that is sound and is not what was asked for; no sum holds two such runs yet.)
            var left = result.Edges();
            if (inside.Any(e => left.Any(x => x.Curve != null && !x.IsDegenerate && Along(x, e)))) return null;
            return result;
        }
        catch (KernelException why)
        {
            Blend.BesideRounds = said; Rolling.StopsOnRound = stopped;
            refused?.Invoke(why);
            if (!flush) return null;
            try { return FlushCorners(S(shape), edges, size); }
            catch (KernelException) { return null; }
        }
        finally { Blend.BesideRounds = said; Rolling.StopsOnRound = stopped; }
    }

    /// <summary>
    /// Rounds where one outside edge and two inside edges meet at a corner and all three were picked: something
    /// joined onto a body (a boss on the side of a cone) with every edge round it picked. The outside edge is the
    /// joined-on part's own rim; the inside edges are the curve where its side meets the body and the curve
    /// where its top meets the body, and the two carry on from each other past the corner.
    ///
    /// The shape is the rolling ball's and needs nothing more than the two goes of <see cref="InTwoGoes"/>: the
    /// rim's round whole, ending on the body's face in an arc; then the inside round along the one curve, round
    /// that arc as the curve's own continuation, and on along the other. No stop (the edge beyond the arc was
    /// picked) and no cut. With flat faces the plain attempt says "one outside edge and one inside edge meet at a
    /// corner" and the two goes are turned to; with a curved edge among them the edges are rolled one after
    /// another and the second is stopped at the first in the words of a run-out, so they are turned to from
    /// here as well, where every corner at which a picked outside edge meets a picked inside edge is of this
    /// kind. Where the third edge at such a corner is an inside edge that was not picked (part of the boss
    /// picked: its rim and the curve where its side meets the body), the inside round stops at the corner with a
    /// flat end, between faces that are not flat (Rolling: End.Open). The flat end is the round's own
    /// cross-section through the corner: the plane of the one ball's arc that passes through it (the author's ruling for
    /// v150, of the two readings v149 set out: not the plane square to the edge that was not picked). Held
    /// against the rule (StopTests.ByTheRule), and taken only within what was held against it (see Rolling,
    /// where the stop is found: beside a flat on the side of a cylinder or cone that stands square to it, or,
    /// next to a straight edge's round, beside a flat on a ball or along a cone; and not on a run that turns a
    /// corner). The
    /// same two goes do a block joined onto a cone or a ball with a face's edges picked (a lug: v151), its
    /// straight outside edges first, each ending on the body's face, then the curve where the face meets the
    /// body, round the arcs those rounds leave and to a flat end at each side face that was not picked: held
    /// against LugTests.ByTheRule. Where the first go's rounds cut the inside edge into runs apart (InTwoGoes),
    /// or what is made has a display mesh that does not close, nothing is handed out.
    ///
    /// Held against the rolling-ball rule summed without the kernel (BossTests.ByTheRule: the body as the two
    /// things it was joined from, each with its own rims rounded, and what a ball rolled round the outside of
    /// the two leaves filled in). What is made is measured before it is handed out (see RolledTrue). Null where
    /// the pick is not of this kind or any of it does not come out; the caller then says what was said before.
    /// </summary>
    private Shape? RoundABoss(Shape shape, IReadOnlyList<int> edges, double size)
    {
        var body = S(shape);
        var all = body.Edges();
        var picked = new HashSet<Edge>(ReferenceEqualityComparer.Instance);
        foreach (int i in edges.Distinct())
        {
            if (i < 0 || i >= all.Count || all[i].Curve == null || all[i].IsDegenerate) return null;
            picked.Add(all[i]);
        }
        var between = new Dictionary<Edge, List<(Face F, Coedge C)>>(ReferenceEqualityComparer.Instance);
        // Whether an edge is an outside one at a corner of it; null where it has no corner to take off there (a
        // seam, an edge along which its faces run into each other smoothly).
        bool? Outside(Edge x, Vertex v)
        {
            if (x.Curve == null || x.IsDegenerate) return null;
            if (!between.TryGetValue(x, out var faces)) between[x] = faces = Rolling.Between(body, x);
            if (faces.Count != 2 || ReferenceEquals(faces[0].F, faces[1].F)) return null;
            try { return Blend.Corner(x, faces, ReferenceEquals(x.V0, v) ? x.T0 : x.T1).Convex; }
            catch (KernelException) { return null; }
        }
        int corners = 0, stopping = 0;
        foreach (var v in all.Where(x => x.Curve != null && !x.IsDegenerate).SelectMany(x => new[] { x.V0, x.V1 }).Distinct<Vertex>(ReferenceEqualityComparer.Instance))
        {
            var here = all.Where(x => x.Curve != null && !x.IsDegenerate && (ReferenceEquals(x.V0, v) || ReferenceEquals(x.V1, v))).ToList();
            var kinds = here.Select(x => (Edge: x, Out: Outside(x, v))).ToList();
            bool anyOut = kinds.Any(k => k.Out == true && picked.Contains(k.Edge)), anyIn = kinds.Any(k => k.Out == false && picked.Contains(k.Edge));
            if (!anyOut || !anyIn) continue;
            // (Three edges, each with a corner to take off, one of them an outside edge; all picked, or the one
            // inside edge not picked, where the inside round then stops: see below.)
            if (here.Count != 3 || kinds.Any(k => k.Out == null) || kinds.Count(k => k.Out == true) != 1) return null;
            int left = kinds.Count(k => !picked.Contains(k.Edge));
            if (left > 1 || (left == 1 && kinds.Single(k => !picked.Contains(k.Edge)).Out != false)) return null;
            corners++;
            if (left == 1) stopping++;
        }
        if (corners == 0) return null;
        // (Where a go says a face beside the edge is not wide enough for the round, that is kept for whoever
        // answers for the whole pick: see DoesNotFitHere.)
        KernelException? why = null;
        if (InTwoGoes(shape, edges, size, false, null, null, true, e => why = e, stopping > 0) is not { } made)
        {
            // (Not of a pick with a corner where the round has to stop: there the words stay as they were.)
            if (stopping == 0 && why != null && why.Message == "The fillet does not fit: a face beside the edge is not wide enough for it.") _bossSaid = why;
            return null;
        }
        // (A round that stops: not handed out with a display mesh that does not close. At the last size before
        // the round runs out over the edge of the round beside it, a face of that round is left that the mesh
        // cannot fill: a lug on a cone at the radius where the inside round reaches the block's own corner.)
        bool Closed(Shape s) => stopping == 0 || PathSweeps.Open(Tessellator.Run(S(s), TessellationOptions.Default)) == 0;
        if (RolledTrue(S(made), size, 1e-5)) return Closed(made) ? made : null;
        // Measured and found out at a round's corner: once more with the arcs next to the rounds' ends kept apart
        // (see Rolling.EndsApart), and measured again.
        Rolling.EndsApart = true;
        try { made = InTwoGoes(shape, edges, size, false, null, null, true, null, stopping > 0); }
        finally { Rolling.EndsApart = false; }
        if (made == null) return null;
        return RolledTrue(S(made), size, 1e-5) && Closed(made) ? made : null;
    }

    /// <summary>
    /// Rounds on straight inside and outside edges between flat faces, where one of each meets at a corner and the
    /// two goes of <see cref="InTwoGoes"/> do not come out, with <see cref="FlushCorners"/> or without (the floor
    /// of a slot cut into a block's side, all four of its edges picked, where something else stands on the side
    /// next to the corner). What is made here is not that corner's proper shape, in which the outside round is
    /// whole and the inside round follows it; it is what is fallen back on where that cannot be made yet, and is
    /// not to be given more to do.
    ///
    /// The inside edges first, together, just as if they alone had been picked. Their rounds end on the side, and
    /// each leaves an arc there that the outside edge, now shorter by what the round took of it, runs into
    /// smoothly. A round is ordinarily carried on along a smooth run, but that arc is not an edge anybody picked:
    /// followed, the round would go on up the rim of the slot (that was tried, and it rounds more than was asked
    /// for). So each outside edge is rounded as what is left of it and no further, and stops there with a flat end
    /// square to the edge: the step from the round down to the sharp rim beyond. It is carried on only along edges
    /// the body had to begin with, as it would have been had it been picked alone.
    ///
    /// Only where the two edges at such a corner stand square to each other, so that the line where the inside
    /// round leaves the face they share lies in that flat end. Null where any of this does not hold or does not
    /// come out; the caller then says what was said before.
    /// </summary>
    private Shape? InsideFirst(Shape shape, IReadOnlyList<int> edges, double size, bool anyWall)
    {
        try
        {
            var body = S(shape);
            var all = body.Edges();
            double near = 1e-7 * (1 + Brep.Bounds.Of(body).Diagonal);
            var isOutside = new Dictionary<Edge, bool>(ReferenceEqualityComparer.Instance);
            var inside = new List<int>();
            foreach (int i in edges.Distinct())
            {
                if (i < 0 || i >= all.Count || all[i].Curve is not Line3 || all[i].IsDegenerate) return null;
                var between = Rolling.Between(body, all[i]);
                if (between.Count != 2 || ReferenceEquals(between[0].F, between[1].F) || !between.All(x => x.F.Surface is PlaneSurface)) return null;
                if (!(isOutside[all[i]] = Blend.Corner(all[i], between).Convex)) inside.Add(i);
            }
            if (inside.Count == 0 || inside.Count == isOutside.Count) return null;
            // Every corner where picked edges of both kinds meet: one of each, square to each other, and one edge
            // more that was not picked.
            foreach (var (_, here) in Meeting(body))
            {
                var picked = here.Where(isOutside.ContainsKey).ToList();
                int outer = picked.Count(e => isOutside[e]);
                if (outer == 0 || outer == picked.Count) continue;
                if (picked.Count != 2 || here.Count != 3) return null;
                if (Math.Abs(Vec3d.Dot((picked[0].V1.P - picked[0].V0.P).Normalized(), (picked[1].V1.P - picked[1].V0.P).Normalized())) > 1e-9) return null;
            }
            var first = S(Blended(body, inside, size, true, null, false, anyWall));
            // The outside edges, each as what is left of it; and which of the new body's edges the old one had too.
            var now = first.Edges();
            bool Was(Edge x, Edge old) => old.Curve != null && !old.IsDegenerate && old.Curve.GetType() == x.Curve!.GetType() && LiesAlong(x, old, near);
            var pieces = new List<int>();
            foreach (var (old, outer) in isOutside)
            {
                if (!outer) continue;
                var left = Enumerable.Range(0, now.Count).Where(i => now[i].Curve != null && !now[i].IsDegenerate && Was(now[i], old)).ToList();
                if (left.Count == 0) return null;
                pieces.AddRange(left);
            }
            // (An edge the body had to begin with: it lies along one of the old edges, and neither face beside it is
            // one of the new rounds.)
            var surfaces = new HashSet<Surface>(body.Faces.Select(f => f.Surface), ReferenceEqualityComparer.Instance);
            return Blend.Run(this, first, pieces, size, true, null, null, anyWall,
                x => x.Curve != null && !x.IsDegenerate && all.Any(old => Was(x, old)) && Rolling.Between(first, x).All(f => surfaces.Contains(f.F.Surface)));
        }
        catch (KernelException) { return null; }
    }

    /// <summary>
    /// Chamfers on straight outside and inside edges between flat faces, where one of each meets at a corner (the
    /// floor of a slot cut into a block's side, all four of its edges picked; the side of a block that stands on a
    /// plate, likewise). Such a corner has one shape: the outside chamfer is whole, a flat cut along all of its
    /// edge, and the inside chamfer ends on it, cut off by its plane. (Chamfers leave no bend for one to follow
    /// round the other, as rounds do: see <see cref="InTwoGoes"/>.)
    ///
    /// So in two goes, and nothing new is made for it. First the outside edges, just as if they alone had been
    /// picked. Then the inside edges, each as what is left of it, on the body that leaves: the first go has cut
    /// each of them back to where the outside chamfer's flat begins, and that flat is now the face across its end,
    /// which a chamfer runs out through as through any other. Neither go carries on along an edge nobody picked:
    /// the lines the outside chamfer leaves at the corner lie in its own flat, and the inside edge does not.
    ///
    /// By hand, from the body with only the inside edges chamfered (d the distance): each outside chamfer takes
    /// d squared over 2 along the whole of its edge, and at each such corner the inside chamfer loses what lies
    /// beyond the outside chamfer's plane, two thirds of d cubed where the three faces stand square. (OpenCascade
    /// makes another shape of these corners: of the blend survey's six, three are 0.36 mm3 a corner larger at
    /// 0.8, and two fail its own check.)
    ///
    /// Where an inside edge is short, the outside chamfer's plane comes to more than the one inside chamfer: to
    /// the chamfer of the next inside edge as well (the back of a slot whose wall is short). Decided: the plane
    /// cuts every inside chamfer it comes to. The two goes do not: the second ends the wall's chamfer on the
    /// plane and leaves the back's whole up to the line where the two chamfers meet, which stands out beyond the
    /// plane as a step. So what is left beyond the plane is cut off afterwards (see <see cref="Beyond"/>). How
    /// short is short: an edge's end on the plane reaches back along the edge as far as the chamfer's line on
    /// the wall runs to the plane (twice the distance where all is square, more where the wall leans), and its
    /// other end is allowed twice the distance, or its own reach where it is such a corner too. That errs on
    /// the side of cutting, and a cut that finds nothing to take changes nothing.
    ///
    /// Only where every corner at which picked edges of both kinds meet is plainly this: one of each and a third
    /// edge that was not picked. All straight and flat here; an outside edge that is an arc round a post is
    /// <see cref="AlongAnArc"/>. Where the second go says its chamfers do not fit (a floor with no room for the
    /// outside chamfer and an inside one side by side), the other way about: <see cref="WhereNoFloorIsLeft"/>.
    /// Null where any of this does not hold or the second go does not come out, or the first leaves nothing of
    /// an inside edge (a wall that ends nearer the side than the outside chamfer reaches in over the floor: that
    /// chamfer then ends on the back carried on down, and what the rule makes of that has not been asked); the
    /// caller then says what was said before. Where the outside edges alone do not fit, neither does the whole,
    /// and that is said.
    /// </summary>
    private Shape? OutsideFirst(Shape shape, IReadOnlyList<int> edges, double size)
    {
        BrepShape body, first;
        var inside = new List<Edge>(); var outside = new List<int>();
        // (The outside edges whose chamfer's plane may come to more than the one inside chamfer, each with the
        // face it has in common with that inside edge: the floor.)
        var reaching = new List<(Edge Outer, Face Floor)>();
        // (Every outside edge that meets an inside one at such a corner, likewise.)
        var meets = new List<(Edge Outer, Face Floor)>();
        double near;
        try
        {
            body = S(shape);
            var all = body.Edges();
            near = 1e-7 * (1 + Brep.Bounds.Of(body).Diagonal);
            var isOutside = new Dictionary<Edge, bool>(ReferenceEqualityComparer.Instance);
            foreach (int i in edges.Distinct())
            {
                if (i < 0 || i >= all.Count || all[i].Curve == null || all[i].IsDegenerate) return null;
                var between = Rolling.Between(body, all[i]);
                if (between.Count != 2 || ReferenceEquals(between[0].F, between[1].F)) return null;
                if (isOutside[all[i]] = Blend.Corner(all[i], between).Convex) outside.Add(i); else inside.Add(all[i]);
            }
            if (outside.Count == 0 || inside.Count == 0) return null;
            // How much of each inside edge its two ends take up (asked only of those that end at such a corner).
            var taken = inside.ToDictionary(e => e, _ => 0.0, (IEqualityComparer<Edge>)ReferenceEqualityComparer.Instance);
            var ending = new List<(Edge Inner, Edge Outer)>();
            bool curved = false;
            foreach (var (v, here) in Meeting(body))
            {
                var picked = here.Where(isOutside.ContainsKey).ToList();
                int outer = picked.Count(e => isOutside[e]);
                if (outer == 0 || outer == picked.Count)
                {
                    foreach (var e in picked.Where(e => !isOutside[e])) taken[e] += 2 * size;
                    continue;
                }
                if (picked.Count != 2 || here.Count != 3) return null;
                var faces = here.SelectMany(e => Rolling.Between(body, e)).Select(x => x.F).Distinct<Face>(ReferenceEqualityComparer.Instance).ToList();
                if (faces.Count != 3) return null;
                // (Not all straight and flat: the outside edge may be an arc round a post, see AlongAnArc.)
                if (!here.All(e => e.Curve is Line3) || !faces.All(f => f.Surface is PlaneSurface)) { curved = true; continue; }
                // The outside chamfer's plane: through the two lines the distance from its edge, one on each face.
                // The inside chamfer has three lines along its edge, the edge itself and one on each face; where
                // the last of them comes to that plane is as far as its end reaches.
                Edge inner = picked.First(e => !isOutside[e]), outer1 = picked.First(e => isOutside[e]);
                var cut = Blend.Corner(outer1, Rolling.Between(body, outer1));
                var fill = Blend.Corner(inner, Rolling.Between(body, inner));
                Vec3d normal = Vec3d.Cross(cut.Along, cut.Into1 - cut.Into2), away = ((ReferenceEquals(inner.V0, v) ? inner.V1.P : inner.V0.P) - v.P).Normalized();
                double slope = Vec3d.Dot(normal, away);
                if (Math.Abs(slope) < 1e-9 * normal.Length) return null;
                taken[inner] += new[] { Vec3d.Zero, fill.Into1 * size, fill.Into2 * size }.Max(from => Vec3d.Dot(normal, cut.Into1 * size - from) / slope);
                ending.Add((inner, outer1));
            }
            if (curved) return AlongAnArc(body, inside, outside.Select(i => all[i]).ToList(), size, near);
            if (ending.Count == 0) return null;
            foreach (var (inner, outer1) in ending)
            {
                var floor = Rolling.Between(body, outer1).Select(x => x.F).First(f => Rolling.Between(body, inner).Any(x => ReferenceEquals(x.F, f)));
                if (!meets.Any(x => ReferenceEquals(x.Outer, outer1) && ReferenceEquals(x.Floor, floor))) meets.Add((outer1, floor));
                if (taken[inner] <= Vec3d.Distance(inner.V0.P, inner.V1.P) * (1 + 1e-9)) continue;
                if (!reaching.Any(x => ReferenceEquals(x.Outer, outer1) && ReferenceEquals(x.Floor, floor))) reaching.Add((outer1, floor));
            }
            // What such a plane cuts is the chamfers that lie on the floor. An inside edge picked as well that
            // stands on the floor (the upright edge in the back corner of a slot) has a chamfer the plane would
            // cut through from the floor up, more of it the higher: no shape anyone has asked for.
            foreach (var (_, floor) in reaching)
            {
                var own = floor.Loops.SelectMany(l => l.Coedges).Select(c => c.Edge).ToList();
                if (inside.Any(e => !own.Any(x => ReferenceEquals(x, e)) && own.Any(x => ReferenceEquals(x.V0, e.V0) || ReferenceEquals(x.V0, e.V1) || ReferenceEquals(x.V1, e.V0) || ReferenceEquals(x.V1, e.V1)))) return null;
            }
        }
        catch (KernelException) { return null; }
        try { first = S(Blended(body, outside, size, false, null)); }
        catch (KernelException e) when (!e.Message.Contains("does not fit")) { return null; }
        try
        {
            var now = first.Edges();
            var pieces = new List<int>();
            foreach (var e in inside)
            {
                var left = Enumerable.Range(0, now.Count).Where(i => now[i].Curve != null && !now[i].IsDegenerate && now[i].Curve!.GetType() == e.Curve!.GetType() && LiesAlong(now[i], e, near)).ToList();
                if (left.Count == 0) return null;
                pieces.AddRange(left);
            }
            BrepShape made;
            try { made = S(Blended(first, pieces.Distinct().ToList(), size, false, null)); }
            // (No room on what the first go left of the floor: the other way about, see WhereNoFloorIsLeft.)
            catch (KernelException e) when (e.Message.Contains("does not fit")) { return WhereNoFloorIsLeft(body, first, inside, outside, meets, size, near); }
            if (reaching.Count == 0) return made;
            // Where an outside chamfer's plane comes to more than the one inside chamfer. The second go has ended
            // the chamfer of the edge that meets the outside one on that plane, and left the next one whole up to
            // the line where the two chamfers meet: a step. All that is left beyond the plane is taken off: a
            // block that holds everything beyond it above the floor, less the body as it was (the walls, the
            // back), is cut from what the two goes made.
            var blocks = reaching.Select(x => Beyond(body, x.Outer, x.Floor, size)).ToList();
            var beyond = InTheOpen(body, blocks, near);
            if (beyond.Count == 0) return made;
            var cut = S(Boolean(BooleanOp.Subtract, made, beyond));
            // Nothing was beyond (the edge was short by the measure above, which errs on that side): the body
            // as the two goes left it.
            double least = MassProps.Compute(first).Volume, most = MassProps.Compute(made).Volume, left1 = MassProps.Compute(cut).Volume;
            if (Math.Abs(most - left1) <= 1e-11 * most) return made;
            // Only chamfer comes off by that, none of the body the first go left; and the cut shows nowhere but
            // in the planes themselves: a new corner anywhere else is where a block's top or end has cut into
            // something that reaches further than the chamfers on the floor do.
            if (cut.Solids.Count != made.Solids.Count || left1 > most || left1 < least * (1 - 1e-12)) return null;
            var had = made.Edges().SelectMany(e => new[] { e.V0.P, e.V1.P }).ToList();
            foreach (var at in cut.Edges().SelectMany(e => new[] { e.V0.P, e.V1.P }))
                if (!had.Any(p => Vec3d.Distance(p, at) <= near) && !blocks.Any(x => Math.Abs(Vec3d.Dot(at - x.On, x.Normal)) <= near)) return null;
            return cut;
        }
        catch (KernelException) { return null; }
    }

    /// <summary>
    /// Of the blocks of <see cref="Beyond"/>, what is left of each once the body as it was is taken from it (the
    /// walls, the back), and of that the pieces that lie along the outside edge itself. A piece that lies wholly
    /// past one of the edge's ends is in another opening of the same floor, behind a wall that comes right up to
    /// the side: no chamfer of this edge is there for anything to end on.
    /// </summary>
    private List<Shape> InTheOpen(BrepShape body, List<(Shape Block, Vec3d On, Vec3d Normal, Edge Outer)> blocks, double near)
    {
        var beyond = new List<Shape>();
        foreach (var (block, _, _, outer1) in blocks)
        {
            Vec3d along = (outer1.V1.P - outer1.V0.P).Normalized();
            double length = Vec3d.Distance(outer1.V0.P, outer1.V1.P);
            foreach (var piece in S(Boolean(BooleanOp.Subtract, block, new[] { body })).Solids)
            {
                var lump = New(new[] { piece });
                var box = Brep.Bounds.Of(lump);
                var reach = Enumerable.Range(0, 8).Select(i => Vec3d.Dot(new Vec3d((i & 1) == 0 ? box.Min.X : box.Max.X, (i & 2) == 0 ? box.Min.Y : box.Max.Y, (i & 4) == 0 ? box.Min.Z : box.Max.Z) - outer1.V0.P, along)).ToList();
                if (reach.Max() > near && reach.Min() < length - near) beyond.Add(lump);
            }
        }
        return beyond;
    }

    /// <summary>
    /// The chamfers of <see cref="OutsideFirst"/> where the second go says the inside chamfers do not fit: the
    /// outside chamfer has taken so much of the floor that there is no room left on it for the chamfer of an
    /// inside edge that runs along it (a slot cut into a block's side less than twice the distance deep: the
    /// outside chamfer and the chamfer along the back want the same strip of floor). The shape the rule gives is
    /// there all the same. The outside chamfer is whole, the inside chamfers are cut off by its plane, and where
    /// both want the floor none of it is left: the plane runs from the side straight up to what is left of the
    /// back's chamfer, or, where the two lie alike, as in a slot cut in square, to the back itself.
    ///
    /// The second go has no floor to put that chamfer on. So the other way about, as <see cref="AlongAnArc"/>
    /// does it: the inside edges are chamfered on the body as it was, just as if they alone had been picked, and
    /// from that is cut all that lies beyond each outside chamfer's plane above its floor (the blocks of
    /// <see cref="Beyond"/>, less the body as it was) and all that the outside chamfers themselves take, which is
    /// the body as it was less the body the first go made. What comes of it is the first go's body with what is
    /// left of the inside chamfers on it, and is held to that: no smaller than the first go's body, no larger
    /// than the inside chamfers make it less what the outside ones take, nothing beyond the body as it was, and
    /// no new corner anywhere but in the planes.
    ///
    /// Only where every outside edge picked on a face that a picked inside edge runs along meets a picked inside
    /// edge at a corner of that face, so that its plane is one of those cut by. An outside edge at the far end
    /// of a floor, which no inside edge comes to, has a chamfer that takes floor from under the inside chamfer
    /// just the same, and nothing here would take off what then hangs over. And not with an inside edge picked
    /// that stands on a floor (see OutsideFirst). Null where any of this does not hold or a step does not come
    /// out; the caller then says what was said before.
    /// </summary>
    private Shape? WhereNoFloorIsLeft(BrepShape body, BrepShape first, List<Edge> inside, List<int> outside, List<(Edge Outer, Face Floor)> meets, double size, double near)
    {
        try
        {
            var all = body.Edges();
            foreach (var (_, floor) in meets)
            {
                var own = floor.Loops.SelectMany(l => l.Coedges).Select(c => c.Edge).ToList();
                if (inside.Any(e => !own.Any(x => ReferenceEquals(x, e)) && own.Any(x => ReferenceEquals(x.V0, e.V0) || ReferenceEquals(x.V0, e.V1) || ReferenceEquals(x.V1, e.V0) || ReferenceEquals(x.V1, e.V1)))) return null;
            }
            foreach (var face in inside.SelectMany(e => Rolling.Between(body, e)).Select(x => x.F).Distinct<Face>(ReferenceEqualityComparer.Instance))
                foreach (var edge in face.Loops.SelectMany(l => l.Coedges).Select(c => c.Edge))
                    if (outside.Any(i => ReferenceEquals(all[i], edge)) && !meets.Any(x => ReferenceEquals(x.Outer, edge) && ReferenceEquals(x.Floor, face))) return null;
            var filled = S(Blended(body, inside.Select(e => all.FindIndex(x => ReferenceEquals(x, e))).ToList(), size, false, null));
            var blocks = meets.Select(x => Beyond(body, x.Outer, x.Floor, size)).ToList();
            var tools = InTheOpen(body, blocks, near);
            if (tools.Count == 0) return null;
            tools.AddRange(S(Boolean(BooleanOp.Subtract, body, new[] { first })).Solids.Select(x => (Shape)New(new[] { x })));
            var made = S(Boolean(BooleanOp.Subtract, filled, tools));
            double least = MassProps.Compute(first).Volume, most = MassProps.Compute(filled).Volume - (MassProps.Compute(body).Volume - least), left = MassProps.Compute(made).Volume;
            if (made.Solids.Count != first.Solids.Count || left > most * (1 + 1e-12) || left < least * (1 - 1e-12)) return null;
            Box3d was = Brep.Bounds.Of(body), box = Brep.Bounds.Of(made);
            if (box.Min.X < was.Min.X - near || box.Min.Y < was.Min.Y - near || box.Min.Z < was.Min.Z - near || box.Max.X > was.Max.X + near || box.Max.Y > was.Max.Y + near || box.Max.Z > was.Max.Z + near) return null;
            var had = filled.Edges().Concat(first.Edges()).SelectMany(e => new[] { e.V0.P, e.V1.P }).ToList();
            foreach (var at in made.Edges().SelectMany(e => new[] { e.V0.P, e.V1.P }))
                if (!had.Any(p => Vec3d.Distance(p, at) <= near) && !blocks.Any(x => Math.Abs(Vec3d.Dot(at - x.On, x.Normal)) <= near)) return null;
            return made;
        }
        catch (KernelException) { return null; }
    }

    /// <summary>
    /// A block that holds all that lies beyond an outside chamfer's plane above the floor (the face its edge has
    /// in common with the inside edge it meets), and a place on that plane with the plane's normal. Seen along
    /// the edge, it stands on the floor between the edge and the line where the plane leaves the floor, and
    /// rises to one and a half times the distance above the floor (no chamfer on the floor stands higher than
    /// the distance): along the plane on the one hand, and on the other along the edge's other face carried on
    /// upwards, which no chamfer on the floor passes either (picked alone, each ends level with it). So it does
    /// not stand out in front of that face, where it would join what lies in one opening of the floor to what
    /// lies in the next. It is as long as the floor is, which may go on past the edge's own ends where a wall
    /// stands at a slant to it, and twice the distance longer either way, for a wall that leans back over the
    /// floor. It is the caller's to take from it whatever of the body it runs into: the walls, the back.
    /// </summary>
    private (Shape Block, Vec3d On, Vec3d Normal, Edge Outer) Beyond(BrepShape body, Edge outer, Face floor, double size)
    {
        var between = Rolling.Between(body, outer);
        var corner = Blend.Corner(outer, between);
        bool isFirst = ReferenceEquals(between[0].F, floor);
        Vec3d into = isFirst ? corner.Into1 : corner.Into2, other = isFirst ? corner.Into2 : corner.Into1;
        var uv = (isFirst ? between[0] : between[1]).C.Pcurve.At(0.5 * (outer.T0 + outer.T1));
        Vec3d up = floor.Outward(uv.X, uv.Y).Normalized();
        // (In the frame of the floor: across is into the floor from the edge, and the edge's other face goes
        // down from it, leaning in under the floor or out from under it.)
        double height = 1.5 * size, lean = Vec3d.Dot(other, into), drop = -Vec3d.Dot(other, up);
        var outline = new Loop2d(new Curve2d[] {
            new LineSeg2d(new Vec2d(size, 0), new Vec2d(size + (1 - lean) * height / drop, height)), new LineSeg2d(new Vec2d(size + (1 - lean) * height / drop, height), new Vec2d(-lean * height / drop, height)),
            new LineSeg2d(new Vec2d(-lean * height / drop, height), new Vec2d(0, 0)), new LineSeg2d(new Vec2d(0, 0), new Vec2d(size, 0)) });
        var frame = new Frame3d(outer.V0.P, into, up);
        var along = floor.Loops.SelectMany(l => l.Coedges).SelectMany(c => new[] { c.Edge.V0.P, c.Edge.V1.P }).Select(p => Vec3d.Dot(p - outer.V0.P, frame.ZDir)).ToList();
        var block = Extrude(new PlanarProfile(frame, new Region2d(outline)), along.Min() - 2 * size, along.Max() + 2 * size);
        return (block, outer.V0.P + into * size, Vec3d.Cross(corner.Along, into - other).Normalized(), outer);
    }

    /// <summary>
    /// The chamfers of <see cref="OutsideFirst"/> where the outside edge is an arc of a circle: the rim of a flat
    /// floor where it runs out through the side of a round post or cone that stands square to it (a pocket cut
    /// into a post so that it breaks out through the post's side: the floor's edge on the post is the outside
    /// edge, its edges along the pocket's walls the inside ones). The rule is the same. The outside chamfer is
    /// whole: a piece of a cone about the post's own middle line, from the floor at the distance in from the
    /// edge to the post's side at the distance down it, as far round as the edge goes and on to the flat walls
    /// that stand across its two ends. The inside chamfer ends on it, cut off by that cone carried on above the
    /// floor, as it is cut off by the plane where all is flat.
    ///
    /// Not in two goes: an arc's chamfer is rolled, its face a fitted one, and the exact way has nothing to end
    /// a straight chamfer on such a face with. So the other way about, and with the cone itself. The inside
    /// edges are chamfered as if they alone had been picked, each running out through the post's side. Then all
    /// that lies beyond the cone is cut from that: a ring of the cone's own cross-section turned about the
    /// middle line (the corner the outside chamfer takes below the floor, and above the floor everything out
    /// from the cone to one and a half times the distance up), as far round as the arc goes and far enough past
    /// each end for the wall's plane there to cut all of it off; and cut off by those planes.
    ///
    /// That ring is held to the kernel's own outside chamfer before it is used: cut from the body as it was, it
    /// has to leave what chamfering the arc alone leaves, to a hundred-thousandth of the chamfer's own size.
    /// That says the cone is the chamfer's, and that the ring takes nothing of the body above the floor (a far
    /// wall of the pocket within its reach, a boss on the floor). And what it cuts from the chamfered body may
    /// show nowhere but on the cone. The cone is the outside chamfer's only near its own edge: carried on all
    /// the way round the post it can come back through the far end of an inside chamfer, which is not cut.
    ///
    /// Only where every outside edge picked is such an arc, with a flat wall across each end; every inside edge
    /// picked is straight and between flat faces; and none of them stands on a floor (see OutsideFirst). Null
    /// where any of this does not hold, and declined in the kernel's own words where a step does not come out:
    /// the caller takes either for "not this way".
    /// </summary>
    private Shape? AlongAnArc(BrepShape body, List<Edge> inside, List<Edge> outside, double size, double near)
    {
        var all = body.Edges();
        var meeting = Meeting(body);
        foreach (var e in inside)
            if (e.Curve is not Line3 || !Rolling.Between(body, e).All(x => x.F.Surface is PlaneSurface)) return null;
        // (Each ring with its cone, for the check at the end: the middle line, and in the half plane through it
        // a place on the cone and the cone's direction there.)
        var rings = new List<(Shape Ring, Vec3d Centre, Vec3d Up, Vec2d On, Vec2d Slope)>();
        foreach (var arc in outside)
        {
            if (arc.Curve is not Ellipse3 circle || !circle.IsCircle(out double radius) || ReferenceEquals(arc.V0, arc.V1)) return null;
            var between = Rolling.Between(body, arc);
            int flat = between[0].F.Surface is PlaneSurface ? 0 : between[1].F.Surface is PlaneSurface ? 1 : -1;
            if (flat < 0) return null;
            Face floor = between[flat].F, side = between[1 - flat].F;
            // The floor's own edges, and no inside edge picked that stands on it.
            var own = floor.Loops.SelectMany(l => l.Coedges).Select(c => c.Edge).ToList();
            if (inside.Any(e => !own.Any(x => ReferenceEquals(x, e)) && own.Any(x => ReferenceEquals(x.V0, e.V0) || ReferenceEquals(x.V0, e.V1) || ReferenceEquals(x.V1, e.V0) || ReferenceEquals(x.V1, e.V1)))) return null;
            double middle = 0.5 * (arc.T0 + arc.T1);
            var corner = Blend.Corner(arc, between, middle);
            var uv = between[flat].C.Pcurve.At(middle);
            Vec3d up = floor.Outward(uv.X, uv.Y).Normalized(), spin = Vec3d.Cross(circle.A, circle.B).Normalized();
            // The side: a round post or cone about the circle's own middle line, square to the floor.
            Vec3d axis;
            if (side.Surface is CylinderSurface post) { if (!post.TryRound(out axis, out _) || Vec3d.Cross(post.O - circle.O, axis).Length > near) return null; }
            else if (side.Surface is ConeSurface cone) { if (!cone.TryRound(out axis) || Vec3d.Cross(cone.O - circle.O, axis).Length > near) return null; }
            else return null;
            if (Vec3d.Cross(axis, up).Length > 1e-9 || Vec3d.Cross(spin, up).Length > 1e-9) return null;
            Vec3d Out(double t) => (circle.A * Math.Cos(t) + circle.B * Math.Sin(t)) / radius;
            // Seen in the half plane through the middle line: x out from it, y up out of the floor. Into the
            // floor from the edge is inwards or outwards; into the side is down it.
            Vec3d into = flat == 0 ? corner.Into1 : corner.Into2, down = flat == 0 ? corner.Into2 : corner.Into1;
            double way = Vec3d.Dot(into, Out(middle)) > 0 ? 1 : -1, lean = Vec3d.Dot(down, into), drop = -Vec3d.Dot(down, up);
            if (!(drop > 1e-6) || Math.Abs(Vec3d.Dot(into, up)) > 1e-9) return null;
            // (The floor inside the circle. One that lies round a hole, its rim the outside edge, would be made
            // the same way with the ring turned inside out; no such body has been held against a figure yet.)
            if (way > 0) return null;
            double height = 1.5 * size, far = Math.Min(0, -lean * height / drop) - size;
            double ConeAt(double high) => size + (1 - lean) * high / drop;
            Vec2d Placed(double x, double y) => new(radius + way * x, y);
            // (The corner below the floor, and above it from past the side carried on upwards to the cone.)
            var across = new[] { Placed(lean * size, -drop * size), Placed(0, 0), Placed(far, 0), Placed(far, height), Placed(ConeAt(height), height) }.ToList();
            if (across.Any(q => !(q.X > 1e-6 * radius))) return null;
            // How far round: the arc, and past each end until the wall's plane there (the third face at the
            // corner, which has to be flat) has behind it all that it is to cut off. That is the outside chamfer's
            // own corner below the floor; and where an inside edge picked comes in at that end, the whole of the
            // cross-section as high as a chamfer on the floor stands, so that the ring holds everything of that
            // edge's chamfer that is beyond the cone, to where the cone leaves it through the wall. (Higher up,
            // what the plane leaves of the ring's end stands in the open.) A wall that the cone never comes to
            // at that height has no such place: the cone would run along the top of that wall's chamfer for as
            // long as the wall is, and on round the corner beyond; that is not made.
            var corner3 = new[] { across[0], across[1], Placed(size, 0) };
            var low = new[] { across[0], across[1], across[2], Placed(far, size), Placed(ConeAt(size), size) };
            double from = arc.T0, to = arc.T1;
            var walls = new List<(Vec3d At, Vec3d Normal)>();
            foreach (var (v, start) in new[] { (arc.V0, true), (arc.V1, false) })
            {
                if (!meeting.TryGetValue(v, out var here) || here.Count != 3) return null;
                var others = here.SelectMany(e => Rolling.Between(body, e)).Select(x => x.F).Distinct<Face>(ReferenceEqualityComparer.Instance).Where(f => !ReferenceEquals(f, floor) && !ReferenceEquals(f, side)).ToList();
                if (others.Count != 1 || others[0].Surface is not PlaneSurface) return null;
                Vec3d normal = others[0].Outward(0, 0).Normalized();
                var whole = here.Any(e => inside.Any(x => ReferenceEquals(x, e))) ? low : corner3;
                double past = 0;
                bool Behind(double t) => whole.All(q => Vec3d.Dot(circle.O + Out(t) * q.X + up * q.Y - v.P, normal) < -near);
                while (!Behind(start ? from - past : to + past)) { past += Math.PI / 90; if (past > 0.45 * Math.PI) return null; }
                if (start) from -= past; else to += past;
                walls.Add((v.P, normal));
            }
            if (to - from > 2 * Math.PI - 0.1) return null;
            var outline = new Region2d(new Loop2d(Enumerable.Range(0, across.Count).Select(i => (Curve2d)new LineSeg2d(across[i], across[(i + 1) % across.Count])).ToList())).Normalized();
            Shape ring = Revolve(new PlanarProfile(new Frame3d(circle.O, Out(from), up), outline), new Axis3d(circle.O, spin), to - from);
            foreach (var (at, normal) in walls)
            {
                if (Split(ring, new Plane3d(at, normal)).Positive is not { } kept) return null;
                ring = kept;
            }
            if (S(ring).Solids.Count != 1) return null;
            // The ring against the kernel's own chamfer of the arc alone.
            double alone = MassProps.Compute(S(Blended(body, new[] { all.FindIndex(x => ReferenceEquals(x, arc)) }, size, false, null))).Volume;
            double mine = MassProps.Compute(S(Boolean(BooleanOp.Subtract, body, new[] { ring }))).Volume;
            if (Math.Abs(alone - mine) > 1e-5 * size * size * (size + radius * (arc.T1 - arc.T0))) return null;
            rings.Add((ring, circle.O, up, across[4], (across[4] - across[0]) / Vec2d.Distance(across[4], across[0])));
        }
        if (rings.Count == 0) return null;
        // The inside edges, as if picked alone. (Where the side is a cone, a straight edge that ends on it is
        // declined when picked alone; here it may end on it, as on a round post: Blend.Ended.)
        BrepShape filled;
        var numbers = inside.Select(e => all.FindIndex(x => ReferenceEquals(x, e))).ToList();
        try { filled = S(Blended(body, numbers, size, false, null)); }
        catch (KernelException declined) when (declined.Message.Contains("the edge ends on a curved face")) { filled = S(Blended(body, numbers, size, false, null, true, true)); }
        var made = S(Boolean(BooleanOp.Subtract, filled, rings.Select(r => r.Ring).ToList()));
        if (made.Solids.Count != filled.Solids.Count || MassProps.Compute(made).Volume >= MassProps.Compute(filled).Volume) return null;
        // The cut shows nowhere but on the cones: a new corner anywhere else is where a ring's top or end has
        // cut into something that reaches further than the chamfers on the floor do.
        var had = filled.Edges().SelectMany(e => new[] { e.V0.P, e.V1.P }).ToList();
        foreach (var at in made.Edges().SelectMany(e => new[] { e.V0.P, e.V1.P }))
        {
            if (had.Any(p => Vec3d.Distance(p, at) <= near)) continue;
            bool onACone = rings.Any(r =>
            {
                double high = Vec3d.Dot(at - r.Centre, r.Up);
                var q = new Vec2d((at - r.Centre - r.Up * high).Length, high) - r.On;
                return Math.Abs(q.X * r.Slope.Y - q.Y * r.Slope.X) <= near;
            });
            if (!onACone) return null;
        }
        return made;
    }

    /// <summary>Whether three faces are flat and stand square to one another.</summary>
    private static bool Square(List<Face> faces)
    {
        if (faces.Count != 3 || !faces.All(f => f.Surface is PlaneSurface)) return false;
        var normals = faces.Select(f => f.Outward(0, 0).Normalized()).ToList();
        return Math.Abs(Vec3d.Dot(normals[0], normals[1])) < 1e-9 && Math.Abs(Vec3d.Dot(normals[1], normals[2])) < 1e-9 && Math.Abs(Vec3d.Dot(normals[0], normals[2])) < 1e-9;
    }

    /// <summary>The proper edges that meet at each of a body's corners, in the body's own order of edges.</summary>
    private static Dictionary<Vertex, List<Edge>> Meeting(BrepShape body)
    {
        var at = new Dictionary<Vertex, List<Edge>>(ReferenceEqualityComparer.Instance);
        foreach (var x in body.Edges())
        {
            if (x.IsDegenerate || x.Curve == null) continue;
            foreach (var v in ReferenceEquals(x.V0, x.V1) ? new[] { x.V0 } : new[] { x.V0, x.V1 })
            {
                if (!at.TryGetValue(v, out var list)) at[v] = list = new();
                list.Add(x);
            }
        }
        return at;
    }

    /// <summary>
    /// At each corner of three picked edges on three faces, one of them at least curved, where two of the three
    /// chamfers are to be joined by a patch across the third: that third edge. It is chamfered first, the other
    /// two after it as one run (see <see cref="OverFeet"/>).
    /// </summary>
    /// <remarks>
    /// <para>
    /// Where two edges are bent one way and one the other, the third is the odd one. Where all three are bent the
    /// one way it is the edge CornerFacet.Foot names, if it names one; otherwise the corner gets a flat facet
    /// (see <see cref="Facetted"/>) and is not listed here.
    /// </para>
    /// <para>
    /// An edge may be the third at one corner and one of the other two at another: it is then done after the
    /// one and before the other (<see cref="Turns"/>). But round a ring of corners that can leave no order at
    /// all. (A bore that breaks out through a block's side at a sharp angle: OpenCascade joins across the rim at
    /// one end of the breakout and across the block's edge at the other, top and bottom the other way round, and
    /// each waits for the next.) Since v121 such corners are taken out of the order: each has a piece cut out of
    /// it first, patch and all (<see cref="CornerPiece"/>, asked for with <paramref name="ring"/>). Where that
    /// does not come out, as before: a corner that has a second edge which would also do takes it, at as few
    /// corners as it takes; failing that, corners of three like edges go without their patch and get the flat
    /// facet. That is not the body OpenCascade makes there (it builds all the chamfers first and each corner
    /// after, in no order), but a sound one with every corner shaped; on the bore it is 0.003 to 0.01 mm3 off.
    /// </para>
    /// </remarks>
    /// <param name="joins">
    /// If given: the corners of three like edges that are to have a patch, by where they are, each with its third
    /// edge as it was when that was decided (the body may have had other corners cut back since, which changes
    /// the order of its edges, and the choice goes by that order). Nothing is decided anew then.
    /// </param>
    /// <param name="apart">
    /// Whether no edge at all may be the third at one corner and one of the two at another: the second thing
    /// tried, where doing them in turns did not come out (the bore again, with its centre farther in).
    /// </param>
    /// <param name="flatToo">
    /// Whether corners of three like edges between flat faces are listed as well. Not when their patches are made
    /// with a piece cut out of the corner first (<see cref="Facetted"/>, CornerFacet.Patch): those wait for nothing.
    /// </param>
    /// <param name="ring">
    /// If given, and the corners wait for one another in a ring: filled with the corners of three like edges that
    /// were to have a patch, each with its third edge, and those are left out of what is returned. They are then
    /// made with a piece cut out of each first (<see cref="CornerPiece"/>), which waits for nothing; no second
    /// edge is tried.
    /// </param>
    private Dictionary<Vertex, Edge> Thirds(BrepShape body, List<Edge> picked, double size, IReadOnlyList<(Vec3d At, Edge Foot)>? joins, bool apart = false, bool flatToo = true, List<(Vertex V, Edge Foot)>? ring = null)
    {
        double near = 1e-7 * (1 + Brep.Bounds.Of(body).Diagonal);
        bool Picked(Edge x) => picked.Any(p => ReferenceEquals(p, x));
        var at = Meeting(body);
        var thirds = new Dictionary<Vertex, Edge>(ReferenceEqualityComparer.Instance);
        var open = new List<(Vertex V, List<Edge> Feet)>();
        var flatOnes = new List<Vertex>();
        foreach (var (v, here) in at)
        {
            if (here.Count != 3 || !here.All(Picked)) continue;
            var faces = here.SelectMany(x => Rolling.Between(body, x)).Select(u => u.F).Distinct<Face>(ReferenceEqualityComparer.Instance).ToList();
            if (faces.Count != 3) continue;
            bool flat = faces.All(f => f.Surface is PlaneSurface);
            // (Between three flat faces square to one another the exact tools shape the corner themselves.)
            if (flat && Square(faces)) continue;
            var outside = new List<bool>();
            try { foreach (var x in here) outside.Add(Blend.Corner(x, Rolling.Between(body, x), ReferenceEquals(x.V0, v) ? x.T0 : x.T1).Convex); }
            catch (KernelException) { continue; }
            int outer = outside.Count(o => o);
            if (outer == 1 || outer == 2) thirds[v] = here[outside.IndexOf(outer == 1)];
            else if (flat && !flatToo) continue;
            else if (joins != null)
            {
                foreach (var (where, foot) in joins)
                    if (Vec3d.Distance(where, v.P) <= near && here.FirstOrDefault(x => LiesAlong(x, foot, near)) is { } same) thirds[v] = same;
            }
            else if (CornerFacet.Feet(body, v, here, size) is { Count: > 0 } feet)
            {
                thirds[v] = feet[0];
                open.Add((v, feet));
                if (flat) flatOnes.Add(v);
            }
        }
        bool Settled()
        {
            if (!apart) return Turns(thirds, at) != null;
            var last = new HashSet<Edge>(thirds.SelectMany(t => at[t.Key].Where(x => !ReferenceEquals(x, t.Value))), ReferenceEqualityComparer.Instance);
            return !last.Overlaps(thirds.Values);
        }
        if (Settled()) return thirds;
        // No order to do them in. Between flat faces that is where this stops: there the two edges a corner could
        // be joined across give bodies that differ by tenths of a cubic millimetre (a right-angled wedge with its
        // two sharp corners, top and bottom: 0.17 mm3 for a chamfer of 0.8), and a facet instead of the patch by
        // as much. Declined, so that OpenCascade's own is taken, until such a corner is built with no order.
        if (flatOnes.Count > 0) throw Blend.NotYet("corners between flat faces, where two chamfers are joined across the third, wait for one another in a ring");
        // With a curved face, where the caller will cut a piece out of each such corner first: those corners, to
        // be taken out of the order altogether.
        if (ring != null && open.Count > 0)
        {
            foreach (var c in open) { ring.Add((c.V, c.Feet[0])); thirds.Remove(c.V); }
            return thirds;
        }
        // Otherwise: the second edge that would do, at as few corners as will settle it.
        var both = open.Where(c => c.Feet.Count > 1).ToList();
        if (both.Count is > 0 and <= 12)
        {
            for (int changed = 1; changed <= both.Count; changed++)
                for (int mask = 1; mask < 1 << both.Count; mask++)
                {
                    if (System.Numerics.BitOperations.PopCount((uint)mask) != changed) continue;
                    for (int i = 0; i < both.Count; i++) thirds[both[i].V] = both[i].Feet[(mask >> i) & 1];
                    if (Settled()) return thirds;
                }
            foreach (var c in both) thirds[c.V] = c.Feet[0];
        }
        // Then without the patch at corners of three like edges, the last first, until there is an order.
        for (int i = open.Count - 1; i >= 0 && !Settled(); i--) thirds.Remove(open[i].V);
        return thirds;
    }

    /// <summary>
    /// In which turn each edge at these corners is chamfered: at every corner the third edge before the other
    /// two, and those two together (they are one run, see <see cref="OverFeet"/>). 0 for an edge that waits for
    /// nothing. Null where there is no such order: round a ring of corners each waits for the next.
    /// </summary>
    private static Dictionary<Edge, int>? Turns(Dictionary<Vertex, Edge> thirds, Dictionary<Vertex, List<Edge>> at)
    {
        var turn = new Dictionary<Edge, int>(ReferenceEqualityComparer.Instance);
        for (int pass = 0; pass <= 2 * thirds.Count + 2; pass++)
        {
            bool moved = false;
            foreach (var (v, third) in thirds)
            {
                var two = at[v].Where(x => !ReferenceEquals(x, third)).ToList();
                int needed = Math.Max(1 + turn.GetValueOrDefault(third), Math.Max(turn.GetValueOrDefault(two[0]), turn.GetValueOrDefault(two[1])));
                foreach (var x in two)
                    if (turn.GetValueOrDefault(x) < needed) { turn[x] = needed; moved = true; }
            }
            if (!moved) return turn;
        }
        return null;
    }

    /// <summary>
    /// A chamfer on all three edges of a corner where two are bent one way and the third the other, and one of the
    /// corner's faces at least is curved (round the foot of a block that stands on a cone, with the block's upright
    /// edges). In two goes. First everything that was picked but the two like edges of each such corner: the odd
    /// edge's chamfer cuts the corner off and leaves its own foot there, a short edge between the two like edges.
    /// Then the like edges, found again by where they lie, each run carried across those feet from one edge to the
    /// next (Rolling: Bridge), which makes the four-sided patch that joins the two chamfers under the third.
    /// Null where there is no such corner, or any of it does not come out; the caller then goes on as before.
    /// (Corners of three flat faces are Blend's, which has its own way with them.)
    /// </summary>
    private BrepShape? OverFeet(BrepShape body, List<Edge> picked, double size, IReadOnlyList<(Vec3d At, Edge Foot)>? joins, bool apart = false)
    {
        try
        {
            double near = 1e-7 * (1 + Brep.Bounds.Of(body).Diagonal);
            bool Picked(Edge x) => picked.Any(p => ReferenceEquals(p, x));
            var at = Meeting(body);
            var like = new HashSet<Edge>(ReferenceEqualityComparer.Instance);
            var odd = new HashSet<Edge>(ReferenceEqualityComparer.Instance);
            var corners = new List<(Vertex V, Edge One, Edge Other)>();
            var thirds = Thirds(body, picked, size, joins, apart);
            foreach (var (v, third) in thirds)
            {
                var two = at[v].Where(x => !ReferenceEquals(x, third)).ToList();
                odd.Add(third); like.Add(two[0]); like.Add(two[1]);
                corners.Add((v, two[0], two[1]));
            }
            // (An edge that is one of the two at one corner and the odd one at another is done between the two:
            // in turns. No order to do them in: not here.)
            if (corners.Count == 0 || Turns(thirds, at) is not { } turn) return null;
            int Turn(Edge x) => turn.GetValueOrDefault(x);
            // (Nor a like edge whose other end is another corner of three picked edges or more, as where all
            // three are bent the one way. That corner has a facet between its three chamfers, flat faces or
            // not, which only doing the three together gives (or Facetted, beforehand); here the like edge
            // would be done after the other two and would run out through their chamfers instead: a sound
            // body, but with a point where the corners beside it have a facet.)
            foreach (var x in like)
                foreach (var v in new[] { x.V0, x.V1 })
                    if (!corners.Any(c => ReferenceEquals(c.V, v)) && at.TryGetValue(v, out var here) && here.Count(Picked) >= 3) return null;

            // The first go: all the others together, the usual way (a straight one of them may end on the curved
            // face at such a corner, which goes on behind it: see Blend.Ended).
            var others = picked.Where(x => Turn(x) == 0).ToList();
            List<int> Left(BrepShape on, IEnumerable<Edge> olds)
            {
                var edges = on.Edges();
                return Enumerable.Range(0, edges.Count).Where(i => edges[i].Curve != null && !edges[i].IsDegenerate && olds.Any(old => LiesAlong(edges[i], old, near))).ToList();
            }
            var now = body;
            if (others.Count > 0)
            {
                try { now = S(Blended(body, Left(body, others), size, false, null, false, true)); }
                catch (KernelException)
                {
                    // Declined together (the exact way leaves an odd edge that is an arc to be rolled, and rolls
                    // nothing next to edges that meet at corners of their own). Then group by group: the edges
                    // that hang together by their corners, each group by itself; a group has no corner in common
                    // with another, so nothing is lost by that. A group that is one smooth run and is still
                    // declined is asked for by one of its edges, which takes the others with it.
                    bool Meet(Edge x, Edge y) => ReferenceEquals(x.V0, y.V0) || ReferenceEquals(x.V0, y.V1) || ReferenceEquals(x.V1, y.V0) || ReferenceEquals(x.V1, y.V1);
                    var groups = new List<List<Edge>>();
                    foreach (var x in others)
                    {
                        var joined = groups.Where(g => g.Any(y => Meet(x, y))).ToList();
                        var group = new List<Edge> { x };
                        foreach (var g in joined) { group.AddRange(g); groups.Remove(g); }
                        groups.Add(group);
                    }
                    if (groups.Count < 2 && others.Count > 1) throw;
                    now = body;
                    foreach (var group in groups)
                    {
                        if (Left(now, group) is not { Count: > 0 } left) continue;
                        try { now = S(Blended(now, left, size, false, null, false, true)); }
                        catch (KernelException)
                        {
                            // (One smooth run: at every corner two of its edges share, the one carries on as the other.)
                            Vec3d Along(Edge x, Vertex v) => x.Curve!.Deriv(ReferenceEquals(x.V0, v) ? x.T0 : x.T1).Normalized();
                            bool smooth = group.All(x => group.All(y => ReferenceEquals(x, y) || new[] { x.V0, x.V1 }.All(v => !(ReferenceEquals(v, y.V0) || ReferenceEquals(v, y.V1)) || Math.Abs(Vec3d.Dot(Along(x, v), Along(y, v))) > 1 - 1e-9)));
                            if (!smooth || group.Count < 2) throw;
                            now = S(Blended(now, new[] { left[0] }, size, false, null, false, true));
                        }
                    }
                }
            }
            // The later goes, turn by turn. At each corner whose turn it is: what is left of its two like edges,
            // the ends of those nearest where the corner was, and the one edge between those two ends, which is
            // the third chamfer's foot. Then the like edges of this turn, each run carried across those feet.
            var shorter = new Dictionary<Edge, Edge>(ReferenceEqualityComparer.Instance);
            Edge Now(Edge e) { while (shorter.TryGetValue(e, out var next)) e = next; return e; }
            for (int go = 1; go <= turn.Values.Max(); go++)
            {
                var after = now.Edges().Where(x => x.Curve != null && !x.IsDegenerate).ToList();
                var feet = new HashSet<Edge>(ReferenceEqualityComparer.Instance);
                foreach (var (v, one, other) in corners)
                {
                    if (Turn(one) != go) continue;
                    Vertex? End(Edge old)
                    {
                        Vertex? nearest = null; double least = double.MaxValue;
                        foreach (var x in after)
                        {
                            if (!LiesAlong(x, old, near)) continue;
                            foreach (var end in new[] { x.V0, x.V1 })
                                if (Vec3d.Distance(end.P, v.P) < least) { least = Vec3d.Distance(end.P, v.P); nearest = end; }
                        }
                        return nearest;
                    }
                    if (End(one) is not { } q1 || End(other) is not { } q2 || ReferenceEquals(q1, q2)) return null;
                    var between = after.Where(x => ((ReferenceEquals(x.V0, q1) && ReferenceEquals(x.V1, q2)) || (ReferenceEquals(x.V0, q2) && ReferenceEquals(x.V1, q1))) && !LiesAlong(x, one, near) && !LiesAlong(x, other, near)).ToList();
                    if (between.Count != 1) return null;
                    feet.Add(between[0]);
                }
                foreach (var piece in after.Where(x => like.Any(old => Turn(old) == go && LiesAlong(x, old, near))).ToList())
                {
                    var edge = Now(piece);
                    // (Gone already: it was in the run of one before it.)
                    if (!now.Edges().Any(x => ReferenceEquals(x, edge))) continue;
                    now = Rolling.Run(this, now, edge, size, shorter, null, true, null, null, true, feet.Contains);
                }
            }
            return now;
        }
        catch (KernelException) { return null; }
    }

    /// <summary>
    /// A chamfer on all three edges of a corner of three faces, one of them at least curved, the three edges bent
    /// the one way (all outside edges: the top of a hole's wall where a pocket cuts into it, with both rims). The
    /// exact tools have no form for that corner. It is given its facet first (see CornerFacet): the corner is cut
    /// back to the plane through the three points where the chamfers' side lines will cross on its three faces
    /// (or, at an inside corner, filled up to it). On the body that leaves, every edge of the corner ends on that
    /// flat face, and everything that was picked is chamfered as what is left of it, the usual way: each of the
    /// three chamfers runs out through the facet and takes a corner of it off, from one crossing point to the
    /// next. Null where there is no such corner or any of it does not come out; the caller then goes on as before.
    /// </summary>
    /// <param name="joined">
    /// Whether a corner where two of the three chamfers can be joined by a patch across the third (see
    /// CornerFacet.Foot) is left to be made that way (by <see cref="OverFeet"/>, which the chamfering that follows
    /// comes to). If not, such a corner gets its flat facet like the others.
    /// </param>
    private BrepShape? Facetted(BrepShape body, List<Edge> picked, double size, bool joined, bool apart = false, bool byPiece = true) => Facetted(body, picked, size, joined, apart, byPiece, out _);

    /// <param name="byPiece">
    /// Whether a corner between flat faces that is to have a patch has its piece cut out first (CornerFacet.Patch).
    /// If not, its patch is left to <see cref="OverFeet"/> like one with a curved face: the way of v119, kept for
    /// where the piece does not come out.
    /// </param>
    /// <param name="cut">Whether there was such a corner (so that the other way is worth trying).</param>
    private BrepShape? Facetted(BrepShape body, List<Edge> picked, double size, bool joined, bool apart, bool byPiece, out bool cut)
    {
        cut = false;
        try
        {
            double near = 1e-7 * (1 + Brep.Bounds.Of(body).Diagonal);
            bool Picked(Edge x) => picked.Any(p => ReferenceEquals(p, x));
            var at = Meeting(body);
            // The corners of three picked edges on three faces: how their edges are bent there, and whether a
            // face is curved.
            var threes = new List<(Vertex V, List<Edge> Edges, List<bool> Outside, bool Curved)>();
            foreach (var (v, here) in at)
            {
                if (here.Count != 3 || !here.All(Picked)) continue;
                var faces = here.SelectMany(x => Rolling.Between(body, x)).Select(u => u.F).Distinct<Face>(ReferenceEqualityComparer.Instance).ToList();
                if (faces.Count != 3) continue;
                var outside = new List<bool>();
                try { foreach (var x in here) outside.Add(Blend.Corner(x, Rolling.Between(body, x), ReferenceEquals(x.V0, v) ? x.T0 : x.T1).Convex); }
                catch (KernelException) { continue; }
                // (A corner between flat faces that are not square to one another, its edges bent the one way, is
                // shaped here like one with a curved face: the exact tools have a form only for the square one.)
                threes.Add((v, here, outside, faces.Any(f => f.Surface is not PlaneSurface) || !Square(faces)));
            }
            // (The two like edges of a corner with a curved face where the third is bent the other way: those are
            // done after everything else, see OverFeet.)
            var late = new HashSet<Edge>(ReferenceEqualityComparer.Instance);
            var feet = new Dictionary<Vertex, Edge>(ReferenceEqualityComparer.Instance);
            // (Corners with a curved face that wait for one another in a ring: each has its piece cut out first.)
            // (Not on the later try where no edge may be both third and one of two: that try is for what this did
            // not make, and has its own way out of a ring.)
            var ring = byPiece && joined && !apart ? new List<(Vertex V, Edge Foot)>() : null;
            var thirds = joined ? Thirds(body, picked, size, null, apart, !byPiece, ring) : null;
            foreach (var (v, edges3, outside, curved) in threes)
            {
                if (!curved) continue;
                if (outside.Distinct().Count() == 2)
                    foreach (var x in edges3.Where((_, i) => outside[i] == (outside.Count(o => o) == 2))) late.Add(x);
                // (And the two of a corner of three bent the one way that are to be joined across the third.)
                else if (thirds != null && thirds.TryGetValue(v, out var foot))
                {
                    feet[v] = foot;
                    foreach (var x in edges3.Where(x => !ReferenceEquals(x, foot))) late.Add(x);
                }
            }
            // The corners to give a facet: three edges bent the one way, with a curved face; or between flat faces
            // where one of the three is such a late edge (the exact tools shape a flat corner only when its three
            // edges are done together).
            var blocks = new List<(BrepShape Block, Vec3d N, double D, bool Outside)>();
            // And the corners between flat faces that are to have a patch: the piece of each that goes first (or,
            // inside, is filled in first), with the patch for one of its faces. See CornerFacet.Patch.
            var pieces = new List<(BrepShape Piece, Surface Patch, List<Surface> Walls, bool Outside)>();
            foreach (var (v, edges3, outside, curved) in threes)
            {
                if (outside.Distinct().Count() != 1 || feet.ContainsKey(v) || !(curved || edges3.Any(late.Contains))) continue;
                if (ring != null && ring.Any(r => ReferenceEquals(r.V, v)))
                {
                    cut = true;
                    if (CornerPiece(body, v, edges3, ring.First(r => ReferenceEquals(r.V, v)).Foot, size, outside[0], ring.Select(r => r.V).ToList()) is not { } alone) return null;
                    pieces.Add((alone.Piece, alone.Patch, alone.Walls, outside[0]));
                    continue;
                }
                if (edges3.SelectMany(x => Rolling.Between(body, x)).All(u => u.F.Surface is PlaneSurface) && CornerFacet.Feet(body, v, edges3, size) is { Count: > 0 } across)
                {
                    cut = true;
                    // (Without pieces and without joining there is nothing right to put here: not a facet, which
                    // is as far from the patch as the other edge's patch is. See Thirds.)
                    if (!byPiece) return null;
                    if (CornerFacet.Patch(body, v, edges3, across[0], size) is not { } piece) return null;
                    var solid = New(new[] { piece.Piece });
                    if (Problem(solid) != null) return null;
                    pieces.Add((solid, piece.Patch, piece.Walls, outside[0]));
                    continue;
                }
                if (CornerFacet.Block(this, body, v, edges3, size) is not { } block) return null;
                blocks.Add((block.Block, block.N, block.D, outside[0]));
            }
            if (blocks.Count == 0 && pieces.Count == 0) return null;

            // The corners cut back (or filled), one after another; each must take away (or add) something, and a
            // piece exactly itself: all of it lies in the corner.
            var now = body;
            foreach (var (block, _, _, outside) in blocks)
            {
                double before = Brep.MassProps.Compute(now).Volume;
                now = S(Boolean(outside ? BooleanOp.Subtract : BooleanOp.Union, now, new[] { block }));
                double after = Brep.MassProps.Compute(now).Volume;
                if (now.Solids.Count != 1 || (outside ? !(after < before) : !(after > before))) return null;
            }
            foreach (var (piece, _, _, outside) in pieces)
            {
                double before = Brep.MassProps.Compute(now).Volume, its = Brep.MassProps.Compute(piece).Volume;
                now = S(Boolean(outside ? BooleanOp.Subtract : BooleanOp.Union, now, new[] { piece }));
                double after = Brep.MassProps.Compute(now).Volume;
                if (now.Solids.Count != 1 || !(its > 0) || Math.Abs((outside ? before - after : after - before) - its) > 1e-9 * (before + its)) return null;
            }
            // Then everything that was picked, as what is left of it.
            var edges = now.Edges();
            var left = Enumerable.Range(0, edges.Count).Where(i => edges[i].Curve != null && !edges[i].IsDegenerate && picked.Any(old => LiesAlong(edges[i], old, near))).ToList();
            if (left.Count == 0) return null;
            var made = S(Blended(now, left, size, false, null, true, false, true, feet.Select(f => (f.Key.P, f.Value)).ToList()));
            // Of each block nothing may be left on the body but the facet: one face, in the block's plane, with
            // chamfers on every side of it (it touches the body's own faces only in its corners). Anything else is
            // skin the block took that no chamfer takes (see CornerFacet.Block).
            var own = new HashSet<Surface>(body.Faces.Select(f => f.Surface), ReferenceEqualityComparer.Instance);
            foreach (var (block, n, d, _) in blocks)
            {
                var its = new HashSet<Surface>(block.Faces.Select(f => f.Surface), ReferenceEqualityComparer.Instance);
                var kept = made.Faces.Where(f => its.Contains(f.Surface)).ToList();
                if (kept.Count != 1 || kept[0].Loops.Count != 1) return null;
                foreach (var c in kept[0].Loops[0].Coedges)
                {
                    if (Math.Abs(Vec3d.Dot(n, c.Start.P) - d) > 1e-7 * (1 + Brep.Bounds.Of(body).Diagonal)) return null;
                    if (Rolling.Between(made, c.Edge).Any(u => own.Contains(u.F.Surface))) return null;
                }
            }
            // Of each piece: the patch and nothing else, with its four sides.
            foreach (var (_, patch, walls, _) in pieces)
            {
                var kept = made.Faces.Where(f => ReferenceEquals(f.Surface, patch)).ToList();
                if (kept.Count != 1 || kept[0].Loops.Count != 1 || kept[0].Loops[0].Coedges.Count != 4) return null;
                if (made.Faces.Any(f => walls.Any(w => ReferenceEquals(w, f.Surface)))) return null;
            }
            return made;
        }
        catch (KernelException) { return null; }
    }

    /// <summary>
    /// For a corner of three like edges with a curved face that is to have a patch: the piece of the corner that
    /// comes away (or, at an inside corner, is filled in) before any of its edges is chamfered, as
    /// CornerFacet.Patch gives it between flat faces. Null where it cannot be made.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Not built face by face: with a curved face the piece's sides are arcs and cuts through cylinders, its
    /// patch lies between a line that is straight on a cone's own map and one on the face across. All of that
    /// the kernel already makes, where it does such a corner in turns (<see cref="OverFeet"/>): the third edge's
    /// chamfer first, the other two as one run across its foot. What cannot be done in turns is a ring of such
    /// corners, each waiting for the next. So the corner is taken out of the ring. A cell is cut out of the body
    /// round it: what lies near the corner, as far along each of its three edges as that edge's chamfer takes
    /// part in the corner and some way further, each edge ending square on a flat cut. In that cell the corner
    /// is alone, and is chamfered in turns. What the chamfering took away from the cell (or added to it) is the
    /// piece: the corner's part of the finished body, which is the patch, with a stub of each of the three
    /// chamfers and a flat wall across the end of each stub, where the cell was cut.
    /// </para>
    /// <para>
    /// The stubs stay on the piece. (Cut off square at the patch's end, as CornerFacet.Patch has it between flat
    /// faces, the piece would be the same thing here; but that cut holds the very edge in which patch and stub
    /// meet, and it came out at two corners of four.) The third edge's stub is the exact tools' work and lies
    /// on the surface that chamfer has everywhere. The other two were rolled and lie on fitted surfaces: each
    /// is put on the plane or the cone it is a piece of (<see cref="TrueTo"/>), so that it runs on as one face
    /// into the rest of its chamfer, made afterwards (Booleans.Unify), or into the next corner's stub.
    /// </para>
    /// <para>
    /// With the pieces of all such corners gone, every edge that is left ends on a flat wall square to it and
    /// is chamfered like any other, its chamfer taking the wall away exactly; nothing waits for anything.
    /// </para>
    /// </remarks>
    /// <param name="others">
    /// The other corners that get such a piece. An edge from this corner to one of those is shared out between the
    /// two at its middle: their cells end on the same cut there, each piece has its half of the edge's chamfer,
    /// and nothing of the edge is left to chamfer afterwards.
    /// </param>
    private (BrepShape Piece, Surface Patch, List<Surface> Walls)? CornerPiece(BrepShape body, Vertex corner, IReadOnlyList<Edge> edges, Edge foot, double size, bool outside, IReadOnlyCollection<Vertex>? others = null)
    {
        if (CornerFacet.Reaches(body, corner, edges, size) is not { } reach) return null;
        var (_, at, points, _) = reach;
        int f = -1;
        for (int i = 0; i < 3; i++) if (ReferenceEquals(edges[i], foot)) f = i;
        if (f < 0) return null;
        int a = (f + 1) % 3, b = (f + 2) % 3;
        double near = 1e-7 * (1 + Brep.Bounds.Of(body).Diagonal);
        // Along each edge, from the corner: where its chamfer's part in the corner ends, and where the cell ends:
        // at the edge's middle, if its other end is a corner that gets a piece too; else three chamfers' widths
        // further on, but no more than half way to the middle from there.
        double From(int i) => ReferenceEquals(edges[i].V0, corner) ? edges[i].T0 : edges[i].T1;
        double Middle(int i) => 0.5 * (edges[i].T0 + edges[i].T1);
        double Farther(int i, double s, double t) => Math.Abs(s - From(i)) >= Math.Abs(t - From(i)) ? s : t;
        var ends = new double[3];
        ends[a] = at[a, f]; ends[b] = at[b, f]; ends[f] = Farther(f, at[f, a], at[f, b]);
        var cells = new double[3];
        for (int i = 0; i < 3; i++)
        {
            double way = Middle(i) > From(i) ? 1 : -1, speed = edges[i].Curve!.Deriv(ends[i]).Length;
            if (!(speed > 0) || way * (Middle(i) - ends[i]) <= 0) return null;
            var far = ReferenceEquals(edges[i].V0, corner) ? edges[i].V1 : edges[i].V0;
            cells[i] = others != null && others.Any(o => ReferenceEquals(o, far)) ? Middle(i) : ends[i] + way * Math.Min(3 * size / speed, 0.5 * Math.Abs(Middle(i) - ends[i]));
            if (Vec3d.Distance(edges[i].Curve!.At(cells[i]), edges[i].Curve!.At(ends[i])) < 0.5 * size) return null;
        }
        (Vec3d P, Vec3d N) Cut(int i, double t) => (edges[i].Curve!.At(t), edges[i].Curve!.Deriv(t).Normalized() * (Middle(i) > From(i) ? 1 : -1));

        // The cell: a block round the corner (askew, so that none of its sides lies in a face of the body), less
        // what is beyond each of the three cuts.
        double reach3 = Enumerable.Range(0, 3).Max(i => Vec3d.Distance(Cut(i, cells[i]).P, corner.P)), half = 2 * reach3 + 4 * size;
        Vec3d x0 = new Vec3d(1, 0.31, 0.17).Normalized(), y0 = Vec3d.Cross(new Vec3d(-0.23, 0.11, 1), x0).Normalized(), z0 = Vec3d.Cross(x0, y0);
        Shape cell = Box(new Frame3d(corner.P - (x0 + y0 + z0) * half, x0, y0), 2 * half, 2 * half, 2 * half);
        Shape Beyond(Vec3d p, Vec3d n)
        {
            var x = Vec3d.Cross(n, Math.Abs(n.Z) < 0.9 ? Vec3d.UnitZ : Vec3d.UnitX).Normalized(); var y = Vec3d.Cross(n, x);
            return Box(new Frame3d(p - (x + y) * (4 * half), x, y), 8 * half, 8 * half, 8 * half);
        }
        for (int i = 0; i < 3; i++) { var (p, n) = Cut(i, cells[i]); cell = Boolean(BooleanOp.Subtract, cell, new[] { Beyond(p, n) }); }
        var cut = S(Boolean(BooleanOp.Intersect, body, new[] { cell }));
        // (The part of it the corner is in.)
        var own = cut.Solids.Where(solid => solid.Faces.SelectMany(face => face.Loops).SelectMany(l => l.Coedges).Any(c => Vec3d.Distance(c.Start.P, corner.P) <= near)).ToList();
        if (own.Count != 1) return null;
        var alone = New(own);
        var meeting = Meeting(alone);
        var here = meeting.Where(m => Vec3d.Distance(m.Key.P, corner.P) <= near).Select(m => m.Value).FirstOrDefault();
        if (here == null || here.Count != 3) return null;
        var three = new Edge?[3];
        for (int i = 0; i < 3; i++) three[i] = here.FirstOrDefault(x => LiesAlong(x, edges[i], near));
        if (three.Any(x => x == null) || three.Distinct().Count() != 3) return null;

        // The corner alone, in turns; and what that took away (or put on).
        if (OverFeet(alone, three.Select(x => x!).ToList(), size, new[] { (corner.P, three[f]!) }) is not { } shaped) return null;
        var taken = S(outside ? Boolean(BooleanOp.Subtract, alone, new[] { shaped }) : Boolean(BooleanOp.Subtract, shaped, new[] { alone }));
        if (taken.Solids.Count != 1) return null;
        // Its faces: the corner's own skin; the cell's three flat cuts, which are its walls; the patch, which has
        // both the points where the third edge's side lines cross the other two's; the third chamfer's stub, made
        // by the exact tools; and the stubs of the other two, which were rolled and lie on fitted surfaces. Those
        // two are put on the surfaces they are pieces of (a plane along a straight edge, a cone along a circle),
        // so that each runs on into the chamfer made afterwards as one face.
        var skin = new HashSet<Surface>(body.Faces.Select(face => face.Surface), ReferenceEqualityComparer.Instance);
        var walls = Enumerable.Range(0, 3).Select(i => Cut(i, cells[i])).ToList();
        bool OnWall(Face face, (Vec3d P, Vec3d N) wall) => face.Surface is PlaneSurface && face.Loops.SelectMany(l => l.Coedges).All(c => Math.Abs(Vec3d.Dot(c.Start.P - wall.P, wall.N)) <= near);
        bool Has(Face face, Vec3d point) => face.Loops.SelectMany(l => l.Coedges).Any(c => Vec3d.Distance(c.Start.P, point) <= 100 * near);
        var wallSurfaces = new List<Surface>();
        Surface? patch = null;
        var faces = new List<Face>();
        foreach (var face in taken.Faces)
        {
            if (skin.Contains(face.Surface)) { faces.Add(face); continue; }
            if (walls.Any(w => OnWall(face, w))) { wallSurfaces.Add(face.Surface); faces.Add(face); continue; }
            if (Has(face, points[a, f]) && Has(face, points[b, f]) && face.Surface is LoftSurface)
            {
                if (patch != null) return null;
                patch = face.Surface; faces.Add(face);
                continue;
            }
            if (face.Surface is not LoftSurface) { faces.Add(face); continue; }
            if (TrueTo(face, edges.Select(e => e.Curve!), near) is not { } exact) return null;
            faces.Add(exact);
        }
        if (patch == null || wallSurfaces.Count != 3) return null;
        var piece = New(new[] { new Solid(faces) });
        if (Problem(piece) != null) return null;
        return (piece, patch, wallSurfaces);
    }

    /// <summary>
    /// A chamfer on all three edges of corners where two of the chamfers are joined across the third by the
    /// four-sided patch, made where every other way has said no (tried last, from <see cref="Chamfer"/>).
    /// </summary>
    /// <remarks>
    /// <para>
    /// The other ways make that patch by doing the third edge first: its chamfer runs out through the face
    /// across the end of the edge, and the other two are rolled as one run across its foot there (OverFeet). That
    /// face may wrap round the corner so that the chamfer never comes out through it: a ring on the side of a
    /// tapered oval, crossing the oval's ridge at 30 degrees, a ball in a hole at the foot of the hole's rim. The
    /// chamfer's far side runs on along its own face beside the ring and never into it.
    /// </para>
    /// <para>
    /// The patch itself does not need that. Its four corners are where the third edge's side lines cross the
    /// other two's (Qa, Qb) and the other ends of those two chamfers' cross-sections there (A, B), on the face
    /// those two share; it is the surface of straight lines from A-Qa to B-Qb (CornerFacet.Patch). So the corner
    /// is cut back to that surface first (or, where its edges are inside ones, filled up to it), between the two
    /// cross-sections' planes. Each of the two edges then ends on its cross-section, which its chamfer takes away
    /// exactly; the third edge ends on the patch's surface, and its chamfer meets the patch in the curve where
    /// the two cross. The three chamfers are then made the usual way, with nothing at the corner left to them.
    /// </para>
    /// <para>
    /// Which edge is the third: where two edges are bent one way and one the other, the odd one; where all three
    /// are bent one way, the one CornerFacet.Foot names, its side lines' crossings looked for far out; and where
    /// two of the side lines never meet, the third edge, the one not on that face (the author's ruling of
    /// 2026-12-20). A corner that is to have a flat facet is not made this way.
    /// </para>
    /// </remarks>
    /// <param name="exactThirdOnly">Only where at least one corner's third edge is one the exact tools take (Blend's: the
    /// rolled chamfer does not want it), as at 70.4's slot rims; null at once otherwise.</param>
    internal BrepShape? PatchedCorners(BrepShape body, IReadOnlyList<int> edges, double size, bool exactThirdOnly = false)
    {
        try
        {
            double scale = Math.Max(1, Brep.Bounds.Of(body).Diagonal), near = 1e-7 * (1 + Brep.Bounds.Of(body).Diagonal);
            var all = body.Edges();
            var picked = edges.Distinct().Where(i => i >= 0 && i < all.Count).Select(i => all[i]).Where(e => HasCorner(body, e)).ToList();
            bool Picked(Edge x) => picked.Any(p => ReferenceEquals(p, x));
            // The corners: three picked edges on three faces, one face at least curved; the third edge, the two
            // others, and whether those two are outside edges.
            var corners = new List<(Vertex V, Edge F, Edge A, Edge B, bool Outside)>();
            foreach (var (v, here) in Meeting(body))
            {
                if (here.Count != 3 || !here.All(Picked)) continue;
                var uses = here.Select(x => Rolling.Between(body, x)).ToList();
                var faces = uses.SelectMany(u => u).Select(u => u.F).Distinct<Face>(ReferenceEqualityComparer.Instance).ToList();
                if (faces.Count != 3 || faces.All(x => x.Surface is PlaneSurface)) continue;
                var outside = new List<bool>();
                try { for (int i = 0; i < 3; i++) outside.Add(Blend.Corner(here[i], uses[i], ReferenceEquals(here[i].V0, v) ? here[i].T0 : here[i].T1).Convex); }
                catch (KernelException) { continue; }
                int outer = outside.Count(o => o);
                Edge? f = null;
                if (outer == 1 || outer == 2) f = here[outside.IndexOf(outer == 1)];
                else if (CornerFacet.Feet(body, v, here, size, true) is { Count: > 0 } feet) f = feet[0];
                else
                {
                    // (The author's ruling: where the side lines of two of the edges never meet on the face they
                    // share, the third edge is the one the patch is across.)
                    var apart = new List<int>();
                    for (int i = 0; i < 3; i++)
                    {
                        int j = (i + 1) % 3, k = (i + 2) % 3;
                        var face = uses[j].Select(u => u.F).FirstOrDefault(x => uses[k].Any(u => ReferenceEquals(u.F, x)));
                        if (face == null) { apart.Clear(); break; }
                        if (CornerFacet.WideCrossing(face, here[j], uses[j].First(u => ReferenceEquals(u.F, face)).C, here[k], uses[k].First(u => ReferenceEquals(u.F, face)).C, v, size, scale) == null) apart.Add(i);
                    }
                    if (apart.Count == 1) f = here[apart[0]];
                }
                // (A corner that is to have a flat facet is not made this way.)
                if (f == null) continue;
                var two = here.Where(x => !ReferenceEquals(x, f)).ToList();
                corners.Add((v, f, two[0], two[1], outside[here.IndexOf(two[0])]));
            }
            if (corners.Count == 0 || (exactThirdOnly && corners.All(c => Rolling.Wants(body, c.F, null, true)))) return null;
            var now = body;
            var patches = new List<(Surface Patch, List<Surface> Walls)>();
            foreach (var (v, f, a, b, likesOut) in corners)
            {
                if (CornerFacet.PatchCorners(body, v, f, a, b, size) is not { } corner) return null;
                var (pA, pQa, pQb, pB, ta, tb) = corner;
                // The patch's surface: straight lines from its side on the face a and b share to its side on f's
                // chamfer (CornerFacet.PatchSides). x runs from a's side to b's, y from the shared face to f's chamfer.
                if (CornerFacet.PatchSides(body, v, f, a, b, size) is not { } sides) return null;
                Vec3d Patch(double x, double y) => sides.OnShared(x) * (1 - y) + sides.OnThird(x) * y;
                Vec3d Across(double x, double y) { const double h = 1e-5; return (Patch(x + h, y) - Patch(x - h, y)) / (2 * h); }
                Vec3d Up(double x, double y) => Vec3d.Cross(Across(x, y), sides.OnThird(x) - sides.OnShared(x));
                // Where the piece ends along a and b: in the cross-sections' planes, square to the edges there, each
                // with its normal away from the corner. Each edge's chamfer takes that wall away whole, edge on edge
                // (see Rolling.WallsTakenWhole).
                Vec3d pa = a.Curve!.At(ta), pb = b.Curve!.At(tb), awayA = a.Curve.Deriv(ta).Normalized(), awayB = b.Curve.Deriv(tb).Normalized();
                if (Vec3d.Dot(awayA, v.P - pa) > 0) awayA = -awayA;
                if (Vec3d.Dot(awayB, v.P - pb) > 0) awayB = -awayB;
                // The side of the patch the piece is on: the side the two edges' points there are on (where they
                // are outside edges the piece is cut away with them; where inside ones, filled in over them).
                var natural = Up(0.5, 0.5).Normalized();
                int sideOf = Vec3d.Dot(natural, (pa - pA) + (pb - pB)) < 0 ? -1 : 1;
                if (Vec3d.Dot(Up(0, 0.5), pa - pA) * sideOf <= 0 || Vec3d.Dot(Up(1, 0.5), pb - pB) * sideOf <= 0) return null;
                var up = natural * sideOf;
                double reach = new[] { pA, pQa, pQb, pB }.Max(q => Vec3d.Distance(q, v.P)), half = 4 * reach + 4 * size;
                Shape Beyond(Vec3d at, Vec3d n)
                {
                    var x = Vec3d.Cross(n, Math.Abs(n.Z) < 0.9 ? Vec3d.UnitZ : Vec3d.UnitX).Normalized(); var y = Vec3d.Cross(n, x);
                    return Box(new Frame3d(at - (x + y) * (4 * half), x, y), 8 * half, 8 * half, 8 * half);
                }
                // The piece: what lies between the patch's surface and a slab's top over it (on the piece's side),
                // between the two cross-sections, and in the body (cut) or out of it (filled). The slab reaches past
                // the patch's four sides, by less where it is tried again: where it has to reach far it may meet
                // other skin, and a patch that twists turns its back on the slab's height when carried far.
                BrepShape? piece = null;
                foreach (var (y0, y1, tall, spread) in new[] { (-0.5, 2.0, 1.0, 1.5), (-1.0, 3.0, 1.0, 1.5), (-0.5, 2.0, 2.0, 1.5), (-0.25, 1.5, 1.0, 1.5), (-0.25, 1.5, 0.5, 0.5), (-0.1, 1.25, 0.5, 0.25) })
                {
                    double h = tall * reach + size, wide = Math.Clamp(spread * size / Math.Min(Vec3d.Distance(pA, pB), Vec3d.Distance(pQa, pQb)), 0.05, 1.0);
                    bool folds = false;
                    for (int i = 0; i <= 8 && !folds; i++)
                        for (int j = 0; j <= 8 && !folds; j++)
                            folds = Vec3d.Dot(Up(-wide + (1 + 2 * wide) * i / 8.0, y0 + (y1 - y0) * j / 8.0).Normalized(), natural) < 0.02;
                    if (folds) continue;
                    // (Each long side of the slab's foot, followed by a spline, from x = -wide to 1 + wide.)
                    double X(double at) => -wide + at * (1 + 2 * wide);
                    BSpline3 Along(double y)
                    {
                        const double step = 1e-6;
                        return Followed.Spline(q => Patch(X(q), y), q => (Patch(X(q + step), y) - Patch(X(q - step), y)) / (2 * step), null, 0, 1,
                            Array.Empty<double>(), 1e-9 * scale, () => new KernelException("The patch's side could not be followed closely enough."));
                    }
                    if (Slab(Along(y0), Along(y1), up * h) is not { } slab) continue;
                    var cutter = S(Boolean(BooleanOp.Subtract, New(new[] { slab }), new[] { Beyond(pa, awayA), Beyond(pb, awayB) }));
                    var got = S(likesOut ? Boolean(BooleanOp.Intersect, now, new[] { (Shape)cutter }) : Boolean(BooleanOp.Subtract, cutter, new[] { (Shape)now }));
                    // Of the slab only the patch's surface may be left on the piece: the rest of it lies outside the
                    // body (cut) or in it (filled), and the planes of the two cross-sections are its sides. It is
                    // one solid, and has the corner.
                    var bottom = slab.Faces[0].Surface;
                    var own = new HashSet<Surface>(now.Faces.Select(x => x.Surface), ReferenceEqualityComparer.Instance);
                    bool Plane(Face x, Vec3d at, Vec3d n) => x.Surface is PlaneSurface && x.Loops.SelectMany(l => l.Coedges).All(c => Math.Abs(Vec3d.Dot(c.Start.P - at, n)) <= 1e3 * near);
                    bool stray = got.Faces.Any(x => !own.Contains(x.Surface) && !ReferenceEquals(x.Surface, bottom) && !Plane(x, pa, awayA) && !Plane(x, pb, awayB));
                    bool hasCorner = got.Faces.SelectMany(x => x.Loops).SelectMany(l => l.Coedges).Any(c => Vec3d.Distance(c.Start.P, v.P) <= 1e3 * near);
                    if (got.Solids.Count != 1 || stray || !hasCorner || got.Faces.Count(x => ReferenceEquals(x.Surface, bottom)) != 1) continue;
                    piece = got;
                    patches.Add((bottom, got.Faces.Where(x => x.Surface is PlaneSurface && !own.Contains(x.Surface)).Select(x => x.Surface).ToList()));
                    break;
                }
                if (piece == null) return null;
                double before = Brep.MassProps.Compute(now).Volume, its = Brep.MassProps.Compute(piece).Volume;
                now = S(Boolean(likesOut ? BooleanOp.Subtract : BooleanOp.Union, now, new[] { (Shape)piece }));
                double after = Brep.MassProps.Compute(now).Volume;
                if (now.Solids.Count != 1 || !(its > 0) || Math.Abs((likesOut ? before - after : after - before) - its) > 1e-9 * (before + its)) return null;
            }
            // Then everything that was picked, as what is left of it, with each wall taken whole.
            var left = now.Edges();
            var numbers = Enumerable.Range(0, left.Count).Where(i => left[i].Curve != null && !left[i].IsDegenerate && picked.Any(old => LiesAlong(left[i], old, near))).ToList();
            bool was = Rolling.WallsTakenWhole;
            var hadPatches = Rolling.Patches;
            Rolling.WallsTakenWhole = true;
            Rolling.Patches = patches.Select(x => x.Patch).ToList();
            BrepShape made;
            try { made = S(Blended(now, numbers, size, false, null)); }
            finally { Rolling.WallsTakenWhole = was; Rolling.Patches = hadPatches; }
            // Of each piece: the patch and nothing else, with its four sides; the cross-sections taken away.
            foreach (var (patch, walls) in patches)
            {
                var kept = made.Faces.Where(x => ReferenceEquals(x.Surface, patch)).ToList();
                if (kept.Count != 1 || kept[0].Loops.Count != 1 || kept[0].Loops[0].Coedges.Count != 4) return null;
                if (made.Faces.Any(x => walls.Any(w => ReferenceEquals(w, x.Surface)))) return null;
            }
            return made;
        }
        catch (KernelException) { return null; }
    }

    /// <summary>
    /// A solid of six faces: the surface of straight lines from each point of curve low to the matching point of
    /// curve high (both from 0 to 1), the same moved by up, the two between each curve and its moved copy, and
    /// the two flat ends. Null where it does not come out sound.
    /// </summary>
    private Solid? Slab(BSpline3 low, BSpline3 high, Vec3d up)
    {
        var shift = Mat4d.Translate(up);
        var lowUp = (BSpline3)low.Transformed(shift);
        var highUp = (BSpline3)high.Transformed(shift);
        Vertex L0 = new(low.At(0)), L1 = new(low.At(1)), H0 = new(high.At(0)), H1 = new(high.At(1));
        Vertex M0 = new(lowUp.At(0)), M1 = new(lowUp.At(1)), N0 = new(highUp.At(0)), N1 = new(highUp.At(1));
        Edge Curved(Curve3 c, Vertex from, Vertex to) => new(c, 0, 1, from, to);
        Edge eLow = Curved(low, L0, L1), eHigh = Curved(high, H0, H1), eLowUp = Curved(lowUp, M0, M1), eHighUp = Curved(highUp, N0, N1);
        var made = new Dictionary<(Vertex, Vertex), Edge>();
        Edge E(Vertex from, Vertex to) => made.TryGetValue((from, to), out var e) ? e : made[(from, to)] = Make.Line(from, to);
        Vec3d along = (low.At(1) - low.At(0)) + (high.At(1) - high.At(0)), across = (low.At(0) + low.At(1)) - (high.At(0) + high.At(1));
        // A face of straight lines from each point of one edge to the matching point of the other, facing the given way.
        Face Ruled(Edge one, Edge two, Edge left, Edge right, Vec3d outward)
        {
            var surface = new LoftSurface(new Curve3[] { one.Curve!, two.Curve! }, new[] { 0.0, 0.0 }, new[] { 1.0, 1.0 }, new[] { 0.0, 1.0 }, 1);
            return Make.Rect(surface, Vec3d.Dot(surface.Normal(0.5, 0.5), outward) > 0, 0, 1, 0, 1, one, right, two, left);
        }
        // A flat end through four corners, facing the given way.
        Face? Flat(Vec3d outward, params Vertex[] round)
        {
            var middle = round.Aggregate(Vec3d.Zero, (acc, x) => acc + x.P) * (1.0 / round.Length);
            var n = Vec3d.Zero;
            for (int i = 0; i < round.Length; i++) n += Vec3d.Cross(round[i].P - middle, round[(i + 1) % round.Length].P - middle);
            if (!(n.Length > 0)) return null;
            if (Vec3d.Dot(n, outward) < 0) n = -n;
            n = n.Normalized();
            if (round.Any(x => Math.Abs(Vec3d.Dot(n, x.P - middle)) > 1e-9 * (1 + (x.P - middle).Length))) return null;
            var loop = Enumerable.Range(0, round.Length).Select(i =>
            {
                Vertex from = round[i], to = round[(i + 1) % round.Length];
                return made.TryGetValue((from, to), out var e) ? (e, true) : made.TryGetValue((to, from), out e) ? (e, false) : (made[(from, to)] = Make.Line(from, to), true);
            });
            return Make.Planar(Make.Plane(round[0].P, n, round[1].P - round[0].P), true, new[] { loop });
        }
        var faces = new List<Face?>
        {
            Ruled(eLow, eHigh, E(L0, H0), E(L1, H1), -up), Ruled(eLowUp, eHighUp, E(M0, N0), E(M1, N1), up),
            Ruled(eLow, eLowUp, E(L0, M0), E(L1, M1), across), Ruled(eHigh, eHighUp, E(H0, N0), E(H1, N1), -across),
            Flat(-along, L0, H0, N0, M0), Flat(along, L1, H1, N1, M1),
        };
        if (faces.Any(x => x == null)) return null;
        var solid = new Solid(faces.Select(x => x!).ToArray());
        var problem = Problem(New(new[] { solid }));
        return problem == null ? solid : null;
    }

    /// <summary>
    /// A four-sided face on a fitted surface of straight lines, put on the plane or the cone it is a piece of:
    /// the same edges, their traces drawn anew. Null where it is a piece of neither.
    /// </summary>
    /// <param name="along">The curves of the edges it may be a chamfer of: a cone is looked for about the axis of each that is a circle.</param>
    private static Face? TrueTo(Face face, IEnumerable<Curve3> along, double near)
    {
        var corners = face.Loops.SelectMany(l => l.Coedges).Select(c => c.Start.P).ToList();
        if (face.Loops.Count != 1 || corners.Count < 3) return null;
        // (Places all over it: across the stretch of its own map that its corners span.)
        var mapped = face.Loops[0].Coedges.Select(c => c.Pcurve.At(c.Edge.T0)).ToList();
        double u0 = mapped.Min(q => q.X), u1 = mapped.Max(q => q.X), v0 = mapped.Min(q => q.Y), v1 = mapped.Max(q => q.Y);
        Vec3d Point(double u, double v) => face.Surface.At(u0 + (u1 - u0) * u, v0 + (v1 - v0) * v);
        var samples = new List<Vec3d>();
        for (int i = 0; i <= 4; i++) for (int j = 0; j <= 4; j++) samples.Add(Point(i / 4.0, j / 4.0));
        var middle = Point(0.5, 0.5);
        Surface? found = null;
        // A plane: through three of its corners, and everything else of it in that plane.
        {
            Vec3d n = Vec3d.Zero;
            for (int i = 1; i + 1 < corners.Count && n.Length < 1e-9; i++) n = Vec3d.Cross(corners[i] - corners[0], corners[i + 1] - corners[0]);
            if (n.Length > 1e-12)
            {
                n = n.Normalized();
                if (samples.Concat(corners).All(q => Math.Abs(Vec3d.Dot(q - corners[0], n)) <= 0.01 * near))
                {
                    var far = corners.Select(q => q - corners[0]).OrderByDescending(q => q.Length).First();
                    found = Make.Plane(corners[0], n, far);
                }
            }
        }
        // A cone: about the axis of a circle among its edges, through its two side lines, which are circles
        // about that axis.
        foreach (var circle in along.OfType<Ellipse3>().Where(c => Math.Abs(c.A.Length - c.B.Length) <= 1e-12 * (1 + c.A.Length) && Math.Abs(Vec3d.Dot(c.A, c.B)) <= 1e-12 * (1 + c.A.LengthSquared)))
        {
            if (found != null) break;
            var axis = Vec3d.Cross(circle.A, circle.B).Normalized();
            (double H, double Rho) Of(Vec3d q) { double h = Vec3d.Dot(q - circle.O, axis); return (h, (q - circle.O - axis * h).Length); }
            var levels = corners.Select(Of).OrderBy(q => q.H).ToList();
            var (low, high) = (levels[0], levels[^1]);
            if (high.H - low.H > 1e-9 && low.Rho > 1e-9 && high.Rho > 1e-9)
            {
                // (Its u counted from the side away from the face, so that the face lies clear of where a cone's own map starts.)
                var toward = middle - circle.O; toward -= axis * Vec3d.Dot(toward, axis);
                if (toward.Length > 1e-9)
                {
                    Vec3d x = -toward.Normalized(), y = Vec3d.Cross(axis, x);
                    var cone = new ConeSurface(circle.O + axis * low.H, x, y, axis * (high.H - low.H), low.Rho, high.Rho - low.Rho);
                    bool On(Vec3d q) { var uv = cone.Inverse(q, new Vec2d(Math.PI, 0.5)); return Vec3d.Distance(cone.At(uv.X, uv.Y), q) <= 0.01 * near; }
                    if (samples.Concat(corners).All(On)) found = cone;
                }
            }
        }
        if (found == null) return null;
        var at = found.Inverse(middle, new Vec2d(Math.PI, 0.5));
        bool same = Vec3d.Dot(found.Normal(at.X, at.Y), face.Surface.Normal(0.5 * (u0 + u1), 0.5 * (v0 + v1))) > 0;
        // (A loop runs anticlockwise on its surface's own map. Where the new surface's own side is the other one,
        // that is the other way round, with the face's side told the other way as well: the same face.)
        return new Face(found, same ? face.Sense : !face.Sense, face.Loops.Select(l => new Loop((same ? l.Coedges : l.Coedges.AsEnumerable().Reverse()).Select(c =>
            new Coedge(c.Edge, same ? c.Forward : !c.Forward, PlaneSplit.Pcurve(found, c.Edge.Curve!, c.Edge.T0, c.Edge.T1, found.Inverse(c.Edge.At(0.5 * (c.Edge.T0 + c.Edge.T1)), at)))))));
    }

    /// <summary>Three places along an edge lie on another edge's curve, within its ends.</summary>
    private static bool LiesAlong(Edge x, Edge old, double near)
    {
        foreach (double part in new[] { 0.25, 0.5, 0.75 })
        {
            var p = x.At(x.T0 + part * (x.T1 - x.T0));
            double t = old.Curve!.ParamOf(p, 0.5 * (old.T0 + old.T1));
            if (t < old.T0 - 1e-9 * (old.T1 - old.T0) || t > old.T1 + 1e-9 * (old.T1 - old.T0) || Vec3d.Distance(old.At(t), p) > near) return false;
        }
        return true;
    }

    /// <summary>
    /// The inside edge and an outside edge it meets, where the third edge at their corner is an outside edge too:
    /// the lower block standing flush with one side of the taller one, both tops' edges along that side picked.
    /// (<see cref="InTwoGoes"/> does the case where the lower block is set in from the side: the third edge is
    /// then the upright inside edge below.)
    ///
    /// What is right, by the rolling ball: the outside edge's round ends on the taller block's wall, leaving an
    /// arc there; the inside edge's round runs to where that arc starts and then follows it, a ring about the
    /// outside round's middle line, exactly as where the block is set in. But here the wall the ring leans
    /// against ends at the flush side, a third of the way round, and the ring would hang out beyond the side by
    /// up to its radius. A round does not stick out of a flat side of the part: the ring is cut off level with
    /// the side, which then has a curved piece of outline where it meets it. (OpenCascade makes these corners
    /// with a fitted patch of its own between the two rounds, not a rolled one, so there is nothing to agree
    /// with to the last digit; the volume of this one is held against the integral of the cut ring in the tests.)
    ///
    /// How: nothing new is rolled. A block is put on the flush side beside the corner, so that the wall goes on
    /// past it and the body there is the set-in kind; the two goes are done on that; and everything beyond the
    /// flush side near the corner is cut away again, block, overhanging ring and all. Only where it is plainly
    /// this: three edges at the corner, the third a straight outside edge that was not picked, the wall and the
    /// side flat, and nothing of the body beyond the side where the cut will be (asked by making that cut on the
    /// body as it was: it must take nothing).
    ///
    /// The wall need not stand square to the side (a slot cut into a block's side at a slant): up to 35 degrees
    /// off either way, which is as far as it has been held against a figure worked out without the kernel. The outside round then ends on the wall in a piece of an ellipse, and what the inside
    /// round follows it with is no ring but the surface a ball rolled along that ellipse leaves, which the
    /// rolling makes as it makes any other; it ends, as the ring does, on the line where the outside round runs
    /// into the side, and is cut off level with the side the same way. Only the block is another: one face of it
    /// has to lie in the wall's flat, which now leans over the side or back from it.
    ///
    /// The side may be round as well, a post's or a cone's, since v140: see <see cref="OnARoundSide"/>, which
    /// has the block and the cut for it (and a foot to go under the block, for a second try where the first does
    /// not come out).
    /// </summary>
    /// <param name="way">On a round side: 0 the first try, 1 the second, with a foot under each block, 2 the third, with the ball carried on along the block's own edge with the side (see OnARoundSide).</param>
    /// <param name="roundOnly">Only corners on a round side: when called for what the rolled way has declined, see Blended.</param>
    private Shape? FlushCorners(BrepShape body, IReadOnlyList<int> edges, double size, int way = 0, bool roundOnly = false)
    {
        var all = body.Edges();
        double span = Brep.Bounds.Of(body).Diagonal, near = 1e-7 * (1 + span);
        var picked = edges.Distinct().Where(i => i >= 0 && i < all.Count).Select(i => all[i]).ToList();
        bool Outside(Edge e) => Blend.Corner(e, Rolling.Between(body, e)).Convex;
        bool At(Edge e, Vertex v) => Vec3d.Distance(e.V0.P, v.P) <= near || Vec3d.Distance(e.V1.P, v.P) <= near;
        var blocks = new List<Shape>(); var cuts = new List<Shape>(); var under = new List<Shape>(); var carry = new List<Func<Vec3d, bool>>();
        bool roundSide = false, upright = false, holed = false;
        foreach (var inner in picked.Where(e => !Outside(e)))
            foreach (var v in new[] { inner.V0, inner.V1 })
            {
                var here = all.Where(x => x.Curve != null && !x.IsDegenerate && At(x, v)).ToList();
                if (here.Count != 3) continue;
                var outer = here.FirstOrDefault(x => !ReferenceEquals(x, inner) && picked.Any(p => ReferenceEquals(p, x)) && Outside(x));
                var third = here.FirstOrDefault(x => !ReferenceEquals(x, inner) && !ReferenceEquals(x, outer));
                if (outer == null || third == null || picked.Any(p => ReferenceEquals(p, third)) || !Outside(third)) continue;
                // The wall: the inside edge's face that the third edge bounds. The side: the third edge's other face.
                var mine = Rolling.Between(body, inner).Select(x => x.F).ToList();
                var between = Rolling.Between(body, third);
                if (between.Count != 2) continue;
                int w = mine.Any(f => ReferenceEquals(f, between[0].F)) ? 0 : mine.Any(f => ReferenceEquals(f, between[1].F)) ? 1 : -1;
                if (w < 0) continue;
                Face wall = between[w].F, side = between[1 - w].F;
                // (The wall flat; or, on a round side, the wall of a round hole: see OnARoundSide.)
                bool roundWall = wall.Surface is CylinderSurface && side.Surface is CylinderSurface or ConeSurface;
                if (!(wall.Surface is PlaneSurface || roundWall) || !Rolling.Between(body, outer).Any(x => ReferenceEquals(x.F, side))) continue;
                // (A round side, a post's or a cone's: see OnARoundSide.)
                if (side.Surface is CylinderSurface or ConeSurface)
                {
                    var floor = Rolling.Between(body, outer).Select(x => x.F).FirstOrDefault(f => !ReferenceEquals(f, side));
                    if (floor != null && OnARoundSide(v, third, between, w, floor, size, near, way) is { } round) { blocks.Add(round.Block); if (round.Foot != null) under.Add(round.Foot); cuts.Add(round.Cut); if (round.Carry != null) carry.Add(round.Carry); roundSide = true; upright |= !round.Turned; holed |= roundWall; }
                    continue;
                }
                if (roundOnly || third.Curve is not Line3 || side.Surface is not PlaneSurface || wall.Surface is not PlaneSurface) continue;
                var corner = Blend.Corner(third, between);
                Vec3d intoWall = w == 0 ? corner.Into1 : corner.Into2, intoSide = w == 0 ? corner.Into2 : corner.Into1;
                double lean = Vec3d.Dot(intoWall, intoSide);
                if (Math.Abs(lean) > 0.574) continue;
                // Up the third edge is away from the corner; out of the side is square to the side, on the far side
                // of it from the wall (back along the wall, where the two stand square).
                Vec3d up = ((At(third, v) && Vec3d.Distance(third.V0.P, v.P) <= near ? third.V1.P : third.V0.P) - v.P).Normalized();
                Vec3d outOf = Math.Abs(lean) <= 1e-9 ? -intoWall : Vec3d.Cross(up, intoSide).Normalized();
                if (Vec3d.Dot(outOf, intoWall) > 0) outOf = -outOf;
                double reach = 2.5 * size;
                // (A box is drawn from a corner along X and Y and raised along X cross Y, which has to be out of the side.)
                Vec3d x = up, start = v.P - up * reach;
                if (Vec3d.Dot(Vec3d.Cross(x, intoSide), outOf) < 0) { x = -up; start = v.P + up * reach; }
                // The block: on the side, behind the wall's flat, either way along the third edge's line.
                if (Math.Abs(lean) <= 1e-9) blocks.Add(Box(new Frame3d(start, x, intoSide), 2 * reach, 2 * size, reach));
                else
                {
                    // Where the wall leans: a block that reaches out in front of the wall's flat as well, less all
                    // of it that is in front (a box drawn in the wall's flat, from below the side to above the
                    // block, and raised out of the wall). That box starts farther back along the wall than the
                    // block reaches along the side, and ends that much beyond it: until v136 it started one
                    // radius back, and past 23 degrees of lean a sliver of the block was left in front of the
                    // wall, lying on the side across the outside edge (that was all that stood in the way at 25).
                    var wide = Box(new Frame3d(start - intoSide * reach, x, intoSide), 2 * reach, reach + 2 * size, reach);
                    Vec3d front = Vec3d.Cross(up, intoWall).Normalized();
                    if (Vec3d.Dot(front, intoSide) > 0) front = -front;
                    Vec3d along = -intoWall, across = Vec3d.Dot(Vec3d.Cross(up, along), front) > 0 ? up : -up;
                    var inFront = Box(new Frame3d(v.P - across * (reach + size) - along * (reach + size), across, along), 2 * (reach + size), 2 * (reach + size) + (reach + size) / Vec3d.Dot(along, outOf), 4 * reach);
                    blocks.Add(Boolean(BooleanOp.Subtract, wide, new[] { inFront }));
                }
                // The cut: all that is beyond the side there, wider than the block every way.
                cuts.Add(Box(new Frame3d(start - x * size - intoSide * reach, x, intoSide), 2 * reach + 2 * size, reach + 3 * size, reach + size));
            }
        if (blocks.Count == 0) return null;
        // Nothing of the body may be where the cuts will be.
        double before = MassProps.Compute(body).Volume;
        if (Math.Abs(MassProps.Compute(S(Boolean(BooleanOp.Subtract, body, cuts))).Volume - before) > 1e-9 * before) return null;
        var wider = S(Boolean(BooleanOp.Union, body, blocks));
        // (A block on a round side stands half in the body: it may add nothing on the body's side of the cut.)
        if (roundSide && Math.Abs(MassProps.Compute(S(Boolean(BooleanOp.Subtract, wider, cuts))).Volume - before) > 1e-9 * before) return null;
        var now = wider.Edges();
        var again = Enumerable.Range(0, now.Count).Where(i => now[i].Curve != null && !now[i].IsDegenerate && picked.Any(old => LiesAlong(now[i], old, near))).ToList();
        // (On a round side: once more with a foot under each block where the first try does not come out, see OnARoundSide.)
        // The two goes, the cut, and (where the round's last corner is in question) the measuring of what was made.
        // Null where the second go does not come out; said whether it was measured and found out.
        Box3d was = Brep.Bounds.Of(body);
        BrepShape? Made(out bool foundOut)
        {
            foundOut = false;
            // (The third way's ball leaves a ring for the side it runs into: see Rolling.LentBesideOwn.)
            Shape? rounded;
            Rolling.LentBesideOwn = roundSide && upright && way == 2;
            try { rounded = InTwoGoes(wider, again, size, false, under, carry); }
            finally { Rolling.LentBesideOwn = false; }
            if (rounded == null) return null;
            BrepShape made; bool said = false;
            try { made = S(Boolean(BooleanOp.Subtract, rounded, cuts)); }
            catch (KernelException) when (roundSide)
            {
                // On a round side the cut is along the side's own surface, which the rounds lie against along their
                // edges: once more with that said (see Booleans.AlongEdges).
                Booleans.AlongEdges = true; said = true;
                try { made = S(Boolean(BooleanOp.Subtract, rounded, cuts)); }
                finally { Booleans.AlongEdges = false; }
            }
            // (The block is gone again: the body is no bigger than it was.)
            Box3d box = Brep.Bounds.Of(made);
            if (box.Min.X < was.Min.X - near || box.Min.Y < was.Min.Y - near || box.Min.Z < was.Min.Z - near || box.Max.X > was.Max.X + near || box.Max.Y > was.Max.Y + near || box.Max.Z > was.Max.Z + near) return null;
            // (The turned corner, any corner at a round wall, and any round cut off with the edges said: its rounds
            // are measured before the body is handed out, see RolledTrue.)
            if ((carry.Count > 0 || said || holed) && !RolledTrue(made, size, 1e-5)) { foundOut = true; return null; }
            return made;
        }
        // (Another way to try, on a round side: the next of OnARoundSide's three. The turned corner has the one.)
        bool another = roundSide && upright && way < 2;
        BrepShape? first; bool measuredOut;
        try { first = Made(out measuredOut); }
        catch (KernelException) when (another) { return FlushCorners(body, edges, size, way + 1, roundOnly); }
        if (first != null) return first;
        if (!measuredOut) return another ? FlushCorners(body, edges, size, way + 1, roundOnly) : null;
        // Measured and found out at a round's last corner: once more with the arcs next to the rounds' ends kept
        // apart (see Rolling.EndsApart), and measured again.
        Rolling.EndsApart = true;
        try { if (Made(out _) is { } second) return second; }
        catch (KernelException) when (another) { }
        finally { Rolling.EndsApart = false; }
        if (another) return FlushCorners(body, edges, size, way + 1, roundOnly);
        throw new KernelException(NotRolledTrue);
    }

    /// <summary>What is said where <see cref="RolledTrue"/> finds a round's corner out.</summary>
    private const string NotRolledTrue = "The Tarazed kernel cannot round here yet: a round whose last corner, where it comes to the round side, is not made as closely as the rest of it.";

    /// <summary>
    /// Whether every corner of every fitted round of a body is where a rolled ball would have it: the ball of the
    /// round's radius that the face's own normal points to at that corner, on one side of the face or the other,
    /// has to touch two of the body's other surfaces, each to within <paramref name="within"/>.
    ///
    /// For the inside round of <see cref="OnARoundSide"/>'s turned corner. Its last corner is where the ball
    /// leaves the outside round for the cone, a few thousandths of a millimetre past the end of the arc it
    /// followed, and at some radii the fitted face's normal there is good only to a few hundred-thousandths of a
    /// millimetre at the ball's middle, where everywhere else it is good to a hundred-millionth. The survey of
    /// rounds (BlendSurveyTests.Shaped) counts a point as wrong from 0.00002 on; a body it would fault is not
    /// handed out, so this asks the same of the corners, at half that.
    /// </summary>
    private static bool RolledTrue(BrepShape made, double r, double within)
    {
        var faces = made.Faces.ToList();
        var surfaces = faces.Select(f => f.Surface).Distinct<Surface>(ReferenceEqualityComparer.Instance).ToList();
        // How far a point is from a surface: from the nearest place found on it, looked for from each corner of the
        // faces that lie on it (a fitted surface asked from anywhere may answer with a place off its far end).
        double Far(Surface s, Vec3d p)
        {
            double least = double.MaxValue;
            foreach (var start in faces.Where(f => ReferenceEquals(f.Surface, s)).SelectMany(f => f.Loops).SelectMany(l => l.Coedges).Select(c => c.UvStart))
            {
                var uv = s.Inverse(p, start);
                double best = Vec3d.Distance(p, s.At(uv.X, uv.Y));
                for (int it = 0; it < 12; it++)
                {
                    s.Eval(uv.X, uv.Y, out var q, out var su, out var sv);
                    double a = Vec3d.Dot(su, su), b = Vec3d.Dot(su, sv), c = Vec3d.Dot(sv, sv), f = Vec3d.Dot(p - q, su), g = Vec3d.Dot(p - q, sv), det = a * c - b * b;
                    if (!(Math.Abs(det) > 1e-14 * a * c) || !(a * c > 0)) break;
                    var next = new Vec2d(uv.X + (f * c - g * b) / det, uv.Y + (g * a - f * b) / det);
                    double d = Vec3d.Distance(p, s.At(next.X, next.Y));
                    if (!(d < best)) break;
                    (uv, best) = (next, d);
                }
                least = Math.Min(least, best);
            }
            return least;
        }
        foreach (var face in faces)
        {
            if (face.Surface is not LoftSurface own) continue;
            foreach (var corner in face.Loops.SelectMany(l => l.Coedges))
            {
                var uv = corner.UvStart;
                own.Eval(uv.X, uv.Y, out _, out var du, out var dv);
                var n = Vec3d.Cross(du, dv);
                // (Not where the surface comes to a point and has no normal.)
                if (!(n.Length > 1e-6 * du.Length * dv.Length)) continue;
                n = n.Normalized();
                bool touches = false;
                foreach (double side in new[] { 1.0, -1.0 })
                {
                    var middle = corner.Start.P + n * (side * r);
                    var off = surfaces.Where(s => !ReferenceEquals(s, own)).Select(s => Math.Abs(Far(s, middle) - r)).OrderBy(x => x).Take(2).ToList();
                    if (off.Count == 2 && off[1] <= within) touches = true;
                }
                if (!touches) return false;
            }
        }
        return true;
    }

    /// <summary>
    /// The block and the cut of <see cref="FlushCorners"/> where the side is round: a post's side or a cone's (a
    /// pocket cut in from the side of a post, the edge of its floor along the post's side picked with the edge
    /// along a wall). The rule is the flat side's: the inside round follows the arc the outside round leaves on
    /// the wall, and is cut off level with the side, here the post's own round side carried on.
    ///
    /// The block is a box behind the wall's flat, one face in it, reaching from a little inside the side to well
    /// outside it, so that the wall goes on past the side as far as the ball touches it (the sharper the notch
    /// between the wall and the side, the farther: the ball lies in the notch at the end). The cut is a box round
    /// the corner less all that is inside the side's own surface (a piece of that very post or cone), so it takes
    /// everything beyond the side and nothing within it.
    ///
    /// On a post the second go ends as on a flat side: the inside round stops with a flat end where the arc it
    /// follows ends, level with the line along which the outside round runs into the side. On a cone that end is
    /// not level (the side leans, and the arc with it), and the flat stop has no form for it. So where the first
    /// try does not come out there is a second with a foot: after the outside round is made, a slab is put on
    /// beyond the side and in front of the wall whose top is at the very level at which the outside round runs
    /// into the side, and the inside round ends on that top as a round ends on any face across its way. (Put on
    /// before the first go, the foot's top would lie right where that go's ball touches the side.) Block, foot
    /// and whatever of the round hangs out beyond the side are all taken off again by the cut.
    ///
    /// Since v145 a third way, where the second does not come out either (<paramref name="way"/> 2). On a cone at
    /// the smaller radii the foot stops with "an edge that the round does not end on": the ball is not done where
    /// the outside round runs into the side, and where it does come to the slab's top the block's front has
    /// ended (a leaning side is further out the lower it is). So the ball is carried on, as at the turned corner
    /// below: the slab two radii lower and longer, the block upright, deeper and wider, and the second go allowed
    /// to carry on down the block's own edge with the side to the slab. It needs four and a quarter radii of the
    /// body under the floor; where there is less the block would come out below the body and the way is not
    /// taken (FlushCorners finds the block adding to the body and returns null).
    ///
    /// Only what has been held against a figure worked out without the kernel (MixedCornerTests.OnARoundSide):
    /// the side a post's or a cone's that does not lean in under the floor, the floor flat and square to its
    /// axis, the wall flat and along its axis, the notch between the wall's front and the side from 25 degrees
    /// to 125. Null otherwise.
    ///
    /// The same corner turned over, since v144: the floor (the face the two rounds share) along the axis and the
    /// wall (the inside edge's other face) square to it. A box-shaped pocket cut in from a cone's side: the edge
    /// where one of its walls meets the cone, picked with the edge where that wall meets the pocket's ceiling.
    /// The rule is the same and so are block and cut (the block now sits on the ceiling's flat and carries it on
    /// past the cone). What is different is where the second go ends. The outside round is no ring here, and the
    /// line along which it runs into the cone is not level, so no flat-topped foot fits under it; and the ball
    /// that follows the arc is not done at the arc's end: it leaves the outside round for the cone a few
    /// thousandths of a millimetre further on. So the ball is let roll on: the foot is a slab beyond the cone
    /// that stands across the block's own edge with the cone, two radii past the corner, and the second go may
    /// carry on along that edge to it (<paramref name="way"/> is not asked; what says of a place whether it is
    /// on that edge is returned for <see cref="InTwoGoes"/>). Everything from the arc's end on is outside the
    /// cone and goes with the cut.
    ///   Held against MixedCornerTests.OnARoundSideTurnedOver: on the list's own corner (41.3), and since v145 on
    /// a post, on a cone whose slanting edge comes down to the pocket's floor, and at the floor of each (the
    /// same corner upside down: the cone widens upwards there). The cut that takes off what is beyond the cone
    /// ends where the round only touches the cone; until v145 it was made at some radii and not at others, and at
    /// some the round's last corner was not as close as the rest and the body was refused for that (see
    /// <see cref="RolledTrue"/>). Now a cut that is refused is tried once more "with the edges said" (see
    /// Booleans.AlongEdges), and a body found out by the measuring is made once more with the arcs at the rounds'
    /// ends kept apart (see Rolling.EndsApart) and measured again: FlushCorners does both, for either kind of
    /// corner on a round side, and only after the plain attempt has failed.
    ///
    /// Since v152 the wall may be round at an upright corner: a round hole bored along the side's own axis, off
    /// centre, that breaks out through the side (the list's 43.2: a frustum with such a hole bored up to a flat
    /// ceiling; the ceiling's rim on the cone picked with its edge round the hole). The rule is the same. What
    /// carries the wall on past the side is then no block but a box less the hole's own cylinder carried on; the
    /// foot's slab starts a little behind the wall's flat at the corner (set at it, it only touched the round
    /// wall along a line); the three ways are tried as before. At such a wall, and only there, the side may lean
    /// in under the floor: 43.2's cone does (its lip is 74 degrees). Every body made at a round wall is measured
    /// (<see cref="RolledTrue"/>) before it is handed out. Held against MixedCornerTests.OnARoundSideWithARoundWall,
    /// which has nothing of the kernel in it, and let go only within what was held: the hole round, along the
    /// side's axis and hollow towards the pocket; the notch between the wall and the side from 54 degrees to 101;
    /// the side leaning no more than 16 degrees in or out; the radius no more than 0.18 of the hole's.
    /// </summary>
    private (Shape Block, Shape? Foot, Shape Cut, Func<Vec3d, bool>? Carry, bool Turned)? OnARoundSide(Vertex v, Edge third, List<(Face F, Coedge C)> between, int w, Face floor, double size, double near, int way)
    {
        bool atStart = Vec3d.Distance(third.V0.P, v.P) <= near;
        double tv = atStart ? third.T0 : third.T1;
        var corner = Blend.Corner(third, between, tv + (atStart ? 1 : -1) * 1e-6 * (third.T1 - third.T0));
        Vec3d intoWall = w == 0 ? corner.Into1 : corner.Into2, intoSide = w == 0 ? corner.Into2 : corner.Into1;
        double lean = Vec3d.Dot(intoWall, intoSide);
        // (The notch between the wall's front and the side: its angle is that between the two faces' own directions.)
        if (lean > Math.Cos(25 * Math.PI / 180) || lean < -0.574) return null;
        double notch = Math.Acos(Math.Clamp(lean, -1, 1)), reach = size * (1.5 + 1 / Math.Tan(notch / 2));
        Vec3d up = (atStart ? corner.Along : -corner.Along).Normalized(), across = -intoWall;
        var uvWall = between[w].C.Pcurve.At(tv);
        Vec3d front = between[w].F.Outward(uvWall.X, uvWall.Y).Normalized();
        // The side's own surface: the axis, and the radius along it.
        Vec3d o, a, b, c; double r0, dr;
        switch (between[1 - w].F.Surface)
        {
            case CylinderSurface cyl: (o, a, b, c, r0, dr) = (cyl.O, cyl.A.Normalized(), cyl.B.Normalized(), cyl.C, cyl.A.Length, 0); break;
            case ConeSurface cone: (o, a, b, c, r0, dr) = (cone.O, cone.A, cone.B, cone.C, cone.R0, cone.DR); break;
            default: return null;
        }
        if (Math.Abs(c.Length - 1) > 1e-9 || Math.Abs(a.Length - 1) > 1e-9 || Math.Abs(b.Length - 1) > 1e-9 || Vec3d.Dot(Vec3d.Cross(a, b), c) < 1 - 1e-9) return null;
        // The floor square to the side's axis, the wall along it, and the side not leaning in under the floor.
        if (floor.Surface is not PlaneSurface) return null;
        Vec3d above = floor.Outward(0, 0).Normalized();
        // (Or turned over: the floor along the axis and the wall square to it.)
        bool turned = Math.Abs(Vec3d.Dot(above, c)) <= 1e-9 && Math.Abs(Math.Abs(Vec3d.Dot(front, c)) - 1) <= 1e-9;
        if (!turned && (Math.Abs(Math.Abs(Vec3d.Dot(above, c)) - 1) > 1e-9 || Math.Abs(Vec3d.Dot(front, c)) > 1e-9)) return null;
        var uvSide = between[1 - w].C.Pcurve.At(tv);
        double rise = Vec3d.Dot(between[1 - w].F.Outward(uvSide.X, uvSide.Y).Normalized(), above);
        // A round wall (v152): a round hole along the side's own axis, hollow towards the pocket, at an upright
        // corner. There, and only there, the side may lean in under the floor, as far as it has been held.
        CylinderSurface? hole = between[w].F.Surface as CylinderSurface;
        double holeRadius = 0;
        Vec3d holeAxis = c;
        if (hole != null)
        {
            if (turned || !hole.TryRound(out holeAxis, out holeRadius) || Math.Abs(Math.Abs(Vec3d.Dot(holeAxis, c)) - 1) > 1e-9) return null;
            // (Hollow towards the pocket: the wall's way out points at the hole's axis.)
            Vec3d toAxis = hole.O + holeAxis * Vec3d.Dot(v.P - hole.O, holeAxis) - v.P;
            if (Vec3d.Dot(toAxis, front) < 0.999 * holeRadius) return null;
            // (As far as it has been held: see the summary.)
            if (Math.Abs(rise) > Math.Sin(16 * Math.PI / 180) || size > 0.18 * holeRadius) return null;
            if (notch < 54 * Math.PI / 180 || notch > 101 * Math.PI / 180) return null;
        }
        else if (between[w].F.Surface is not PlaneSurface) return null;
        if (rise < -1e-9 && hole == null) return null;
        // (A box is drawn from a corner along X and Y and raised along X cross Y: behind the wall for the block.)
        Vec3d x = Vec3d.Dot(Vec3d.Cross(up, across), front) < 0 ? up : -up;
        // (Along the third edge the block need only pass the ball, which stays within two radii of the corner
        // that way; it is out from the side that it has to reach far.)
        double tall = 2.5 * size;
        // (Carried on, the third way, see below: only where the corner is upright.)
        bool carried = way == 2 && !turned;
        (Vec3d From, Vec3d X, Vec3d Y, double Sx, double Sy, double Sz) blockBox = (v.P - x * tall - across * (0.5 * size), x, across, 2 * tall, reach + 0.5 * size, 2 * size);
        if (carried)
        {
            // The ball is to roll on down the block's own edge with the side, two radii past where it leaves the
            // outside round, to a slab that much lower (below). So the block goes down past that slab, by half a
            // radius; and it stands along the side's axis, not along a leaning third edge, so that its far end is
            // level: under the slab's level top all the way out, and no lower than it need be (a block that leaned
            // with the edge cut the slab's line with the wall's flat short of where the ball comes to it, or, made
            // deeper, went below the body). It starts further inside the side, by as much as a leaning side moves
            // over its height; and it reaches further out from the side, by as much as a leaning side has moved
            // out at the slab, and a radius and a half: half a radius beyond the slab's own end.
            Vec3d xc = Vec3d.Dot(x, c) > 0 ? c : -c, level = (across - c * Vec3d.Dot(across, c)).Normalized();
            double deep = size * (1 - rise) + 3.5 * size;
            bool xUp = Vec3d.Dot(x, up) > 0;
            double back = xUp ? deep : tall, ahead = xUp ? tall : deep;
            double inset = 0.5 * size + Math.Abs(dr) * Math.Max(back, ahead);
            double wide = reach + Math.Abs(dr) * (size * (1 - rise) + 3 * size) / Math.Sin(notch) + 1.5 * size;
            blockBox = (v.P - xc * back - level * inset, xc, level, back + ahead, inset + wide, 2 * size);
        }
        var block = Box(new Frame3d(blockBox.From, blockBox.X, blockBox.Y), blockBox.Sx, blockBox.Sy, blockBox.Sz);
        (Vec3d From, Vec3d X, Vec3d Y, double Sx, double Sy, double Sz)? helper = null;
        if (hole != null)
        {
            // Behind a round wall the helper is no block: it is a box that reaches out in front of the wall's flat
            // at the corner as far as the wall bends that way over the box's width (and half a radius more), less
            // all that is inside the hole, the hole's own cylinder carried on. So it carries the round wall on past
            // the side as the block carries a flat one. Not where the box is nearly as wide as the hole.
            Vec3d level = Vec3d.Cross(holeAxis, front).Normalized();
            double widest = 0;
            for (int k = 0; k < 4; k++)
                widest = Math.Max(widest, Math.Abs(Vec3d.Dot(blockBox.From + blockBox.X * ((k & 1) * blockBox.Sx) + blockBox.Y * (((k >> 1) & 1) * blockBox.Sy) - v.P, level)));
            widest += 0.25 * size;
            if (widest >= 0.95 * holeRadius) return null;
            double bend = holeRadius - Math.Sqrt(holeRadius * holeRadius - widest * widest) + 0.5 * size;
            Vec3d behind = Vec3d.Cross(blockBox.X, blockBox.Y);
            helper = (blockBox.From - behind * bend, blockBox.X, blockBox.Y, blockBox.Sx, blockBox.Sy, blockBox.Sz + bend);
            var h = helper.Value;
            double longest = h.Sx + h.Sy + h.Sz + size, low = Vec3d.Dot(v.P - hole.O, holeAxis) - longest;
            Vec3d round = hole.A.Normalized();
            var bored = Cylinder(new Frame3d(hole.O + holeAxis * low, round, Vec3d.Cross(holeAxis, round)), holeRadius, 2 * longest);
            block = Boolean(BooleanOp.Subtract, Box(new Frame3d(h.From, h.X, h.Y), h.Sx, h.Sy, h.Sz), new[] { bored });
        }
        // The cut's box, measured from the corner along x, across and out of the wall's front: one radius wider
        // than the block every way, and in front of the wall as far as the ball reaches.
        double x0 = -(tall + size), x1 = tall + size, a0 = -reach, a1 = reach + size, f0 = -3 * size, f1 = reach + size;
        // The foot: all that is beyond the side, in front of the wall and below the level at which the outside
        // round runs into the side (its middle is one radius under the floor and one radius in from the side;
        // where it touches the side is lower than the floor by the radius, less as much of the radius as the
        // side's own way out points up). A slab, less all that is inside the side: see below.
        (Vec3d From, Vec3d X, Vec3d Y, double Sx, double Sy, double Sz)? slab = null;
        if (turned)
        {
            // The foot of the turned corner: under the block, beyond the side, from two radii past the corner
            // along the block's edge with the side to the block's end. (Past the corner: the other way from the
            // third edge, which the block has covered.)
            bool same = Vec3d.Dot(x, up) > 0;
            slab = (v.P + x * (same ? -tall : 2 * size) - across * (0.5 * size), across, x, reach + 0.5 * size, tall - 2 * size, 3 * size);
        }
        else if (way >= 1)
        {
            Vec3d outward = (across - c * Vec3d.Dot(across, c)).Normalized();
            Vec3d under = v.P - above * (size * (1 - rise) + size) - outward * (0.5 * size);
            double far = reach + 0.5 * size;
            if (way == 2)
            {
                // (The third way: two radii lower, so that the ball leaves the outside round for the side and rolls
                // on down the block's own edge with it before it comes to the slab. And longer out from the side,
                // by as much as a leaning side has moved out that far down, and a radius: the ball's place on the
                // wall's flat is that much further out when it comes to the slab, and the slab's edge with the flat
                // has to reach it.)
                under = v.P - above * (size * (1 - rise) + 3 * size) - outward * (0.5 * size);
                far = reach + Math.Abs(dr) * (size * (1 - rise) + 3 * size) / Math.Sin(notch) + 1.5 * size;
            }
            // (At a round wall the slab starts half a radius behind the wall's flat at the corner: set at the flat it
            // would only touch the wall along a line.)
            double backBy = hole != null ? 0.5 * size : 0;
            under -= front * backBy;
            slab = Vec3d.Dot(Vec3d.Cross(outward, front), above) > 0 ? (under, outward, front, far, 3 * size + backBy, size) : (under, front, outward, 3 * size + backBy, far, size);
        }
        void Cover((Vec3d From, Vec3d X, Vec3d Y, double Sx, double Sy, double Sz) of)
        {
            var (from, bx, by, lx, ly, lz) = of;
            for (int k = 0; k < 8; k++)
            {
                var d = from + bx * ((k & 1) * lx) + by * (((k >> 1) & 1) * ly) + Vec3d.Cross(bx, by) * (((k >> 2) & 1) * lz) - v.P;
                double dx = Vec3d.Dot(d, x), da = Vec3d.Dot(d, across), df = Vec3d.Dot(d, front);
                x0 = Math.Min(x0, dx - size); x1 = Math.Max(x1, dx + size); a0 = Math.Min(a0, da - size); a1 = Math.Max(a1, da + size); f0 = Math.Min(f0, df - size); f1 = Math.Max(f1, df + size);
            }
        }
        if (slab != null) Cover(slab.Value);
        if (carried) Cover(blockBox);
        if (helper != null) Cover(helper.Value);
        Vec3d corner0 = v.P + x * x0 + across * a0 + front * f1;
        double sx = x1 - x0, sy = a1 - a0, sz = f1 - f0;
        var box = Box(new Frame3d(corner0, x, across), sx, sy, sz);
        // All that is inside the side's surface, over the height of that box and a little more.
        double lo = double.MaxValue, hi = double.MinValue;
        for (int k = 0; k < 8; k++)
        {
            double h = Vec3d.Dot(corner0 + x * ((k & 1) * sx) + across * (((k >> 1) & 1) * sy) - front * (((k >> 2) & 1) * sz) - o, c);
            lo = Math.Min(lo, h); hi = Math.Max(hi, h);
        }
        lo -= size; hi += size;
        // (A cone only on the wide side of its point.)
        if (dr != 0)
        {
            double tip = -r0 / dr;
            if (r0 + lo * dr <= 0) lo = tip; else if (r0 + hi * dr <= 0) hi = tip;
            if (!(hi - lo > size)) return null;
        }
        var within = new[] { Cone(new Frame3d(o + c * lo, a, b), Math.Max(0, r0 + lo * dr), Math.Max(0, r0 + hi * dr), hi - lo) };
        Shape? standing = slab is { } s ? Boolean(BooleanOp.Subtract, Box(new Frame3d(s.From, s.X, s.Y), s.Sx, s.Sy, s.Sz), within) : null;
        Func<Vec3d, bool>? carry = null;
        if (turned) { var along = third.Curve!; carry = p => Vec3d.Distance(along.At(along.ParamOf(p, 0)), p) <= near; }
        else if (way == 2)
        {
            // (The block's own edge with the side: in the wall's flat and on the side's surface.)
            Surface flat = between[w].F.Surface, side = between[1 - w].F.Surface;
            carry = p => Math.Abs(flat.Offset(p, uvWall)) <= near && Math.Abs(side.Offset(p, uvSide)) <= near;
        }
        return (block, standing, Boolean(BooleanOp.Subtract, box, within), carry, turned);
    }

    /// <param name="twoGoes">Whether outside and inside edges that meet at a corner may be done in two goes (see <see cref="InTwoGoes"/>): not when called from there.</param>
    /// <param name="anyWall">Whether a straight edge may end on a round cone, a ball or a ring that goes on behind the corner (see Blend.Run): when called from <see cref="OverFeet"/>.</param>
    /// <param name="faceted">Whether the corners where three chamfers meet have been given their facets already (see <see cref="Facetted"/>): when called from there.</param>
    /// <param name="joins">With <paramref name="faceted"/>: the corners that are to have a patch instead, as settled before the facets were cut (see <see cref="Thirds"/>).</param>
    /// <summary>Marks a refusal of the rolled rounds in which a straight edge cut back by a round before it was rolled at once (see Blended's InTurn).</summary>
    private const string CutLinesFirst = "TarazedCad.CutLinesFirst";

    private Shape Blended(Shape shape, IReadOnlyList<int> edges, double size, bool round, double? size2, bool twoGoes = true, bool anyWall = false, bool faceted = false, IReadOnlyList<(Vec3d At, Edge Foot)>? joins = null, bool linesLast = false)
    {
        try
        {
            var body = S(shape);
            if (size2 is { } second && !(second > 0)) throw new KernelException("The chamfer distance must be positive.");
            // Edges that have no corner to take off are left out of what was picked: a face's own seam, the point
            // an edge shrinks to at a pole, an edge along which its two faces run into each other smoothly (where
            // the flat of a slot meets its round end). Picking every edge of a body, or of a face, picks those too,
            // and it is the others that are meant. With none of the others picked there is nothing to do, which is
            // said.
            {
                var every = body.Edges();
                var cornered = edges.Where(i => i < 0 || i >= every.Count || HasCorner(body, every[i])).ToList();
                // (That is the answer whoever is asked, and is not passed on to OpenCascade to try: given every
                // such pick of the blend survey, 272 of them, it made nothing of any, and its own words for it,
                // "there are no suitable edges", say less.)
                if (cornered.Count == 0 && edges.Count > 0)
                    throw Blend.Never($"The {(round ? "fillet" : "chamfer")} has nothing to do: along the picked edge{(edges.Count == 1 ? " its" : "s their")} faces run into each other smoothly.");
                if (cornered.Count != edges.Count) edges = cornered;
            }
            // A chamfer with two distances: the surface of each picked edge's first face, as the body is now. (The
            // faces themselves are made anew as the edges are done one after another, and their order changes; a
            // face's surface stays the one it was.)
            var firstOn = new Dictionary<Edge, Surface>(ReferenceEqualityComparer.Instance);
            Surface? FirstOn(Edge e) => firstOn.GetValueOrDefault(e);
            // Rounds (and chamfers) along curved edges that have no exact form are rolled (Rolling.cs), one after another;
            // the body's other edges stay what they were through that, and the rest of what was picked is then
            // done the exact way on the body as it has become.
            var all = body.Edges();
            var picked = edges.Where(i => i >= 0 && i < all.Count).Select(i => all[i]).Distinct().ToList();
            // (A chain of edges to round together passes only along edges the body had to begin with, or what is left
            // of them, never along an edge that one of these rounds has made. See Rolling.Run.)
            var original = new HashSet<Edge>(all, ReferenceEqualityComparer.Instance);
            bool Known(Edge x) => original.Contains(x);
            // (The edges picked, each as what is left of it by now: a rolled round turns a corner from one picked
            // edge to the next, see Rolling.Turn.)
            Dictionary<Edge, Edge> shorter = new(ReferenceEqualityComparer.Instance);
            Edge Now(Edge e) { while (shorter.TryGetValue(e, out var next)) e = next; return e; }
            bool Asked(Edge x) => picked.Any(p => ReferenceEquals(Now(p), x));
            if (picked.Count != edges.Distinct().Count()) return Blend.Run(this, body, edges, size, round, size2, anyWall: anyWall);
            // A chamfer on all three edges of a corner with a curved face, the three bent the one way: see Facetted.
            bool anyPiece = false;
            if (!round && size2 == null && twoGoes && !faceted && Facetted(body, picked, size, true, false, true, out anyPiece) is { } shaped) return shaped;
            // (Where a corner between flat faces was to have its piece cut out and that did not come out: its
            // patch by joining, as with a curved face.)
            if (anyPiece && Facetted(body, picked, size, true, false, false) is { } joinedOn) return joinedOn;
            // A chamfer on outside and inside edges that meet at a corner with a curved face, or on three bent the
            // one way of which two are joined across the third: see OverFeet.
            if (!round && size2 == null && twoGoes && OverFeet(body, picked, size, joins) is { } carried) return carried;
            // (Where an edge had to be done between two others for that and it did not come out: with the
            // corners settled so that none has to. See Thirds.)
            if (!round && size2 == null && twoGoes && !faceted)
            {
                Dictionary<Vertex, Edge> inTurns = Thirds(body, picked, size, null), kept = Thirds(body, picked, size, null, true);
                if (inTurns.Count != kept.Count || inTurns.Any(t => !kept.TryGetValue(t.Key, out var same) || !ReferenceEquals(same, t.Value)))
                {
                    if (Facetted(body, picked, size, true, true) is { } settled) return settled;
                    if (OverFeet(body, picked, size, null, true) is { } apart) return apart;
                }
            }
            // (Where that joining does not come out: those corners with a flat facet as well.)
            if (!round && size2 == null && twoGoes && !faceted && Facetted(body, picked, size, false) is { } plain) return plain;
            if (size2 != null)
                foreach (var e in picked)
                    if (body.Faces.FirstOrDefault(f => f.Loops.Any(l => l.Coedges.Any(c => ReferenceEquals(c.Edge, e)))) is { } lowest) firstOn[e] = lowest.Surface;
            // What the exact way has no form for is tried the rolled way as well, where the edges in question stand
            // apart from one another (a straight edge between two flat faces that ends on a round post, at a corner
            // where the post goes on and one of the flat faces does not: the exact way would have to shape that
            // corner, the rolling ball just runs out through the face there). Edges that meet at a corner are left
            // to the exact way, which shapes the corner between their rounds; one after another, rolled, each would
            // cross the one before instead. Where the rolled way cannot either, what the exact way said stands.
            BrepShape Exactly(BrepShape on, IReadOnlyList<int> numbers, List<Edge> those, Func<Edge, Surface?>? first)
            {
                try { return first == null ? Blend.Run(this, on, numbers, size, round, size2, anyWall: anyWall) : Blend.Run(this, on, numbers, size, round, size2, first, anyWall); }
                // (Or says its tool is too large for the corner where an edge ends: the tool has to run on past the
                // face across the edge's end and be clear of it there, which is a matter of the tool's shape and
                // not of the body. A chamfer along the foot of a cone standing in a hollow block was turned away
                // so; rolled, it runs out through that face and is OpenCascade's body to the cubic millimetre's
                // fourth place.)
                catch (KernelException declined) when (declined.Message.Contains("cannot round or chamfer here yet") || declined.Message.Contains("it is too large for the corner where the edge ends"))
                {
                    var ends = those.SelectMany(e => ReferenceEquals(e.V0, e.V1) ? new[] { e.V0 } : new[] { e.V0, e.V1 }).ToList();
                    if (ends.Distinct<Vertex>(ReferenceEqualityComparer.Instance).Count() != ends.Count)
                    {
                        // (Edges that share corners, a block's, cannot be rolled one after another. Where what stopped
                        // the exact way is a round's straight edge ending on a cone, a ball or a ring that goes on
                        // behind the corner, that is something it has a form for and is only not let do unasked
                        // (see Blend.Run, anyWall): the tool run on past the corner and cut off by the curved face's
                        // own surface, as on a round post. A lug on the side of a cone with the edges of its top
                        // picked. Held against the wedges summed without the kernel: LugTests.)
                        if (round && size2 == null && !anyWall && first == null && declined.Message.Contains("the edge ends on a curved face"))
                        {
                            // (Such a wall has to take the whole of the tool in: Blend.WallsWhole.)
                            bool was = Blend.WallsWhole;
                            Blend.WallsWhole = true;
                            try { return Blend.Run(this, on, numbers, size, round, size2, anyWall: true); }
                            catch (KernelException) { throw declined; }
                            finally { Blend.WallsWhole = was; }
                        }
                        throw;
                    }
                    try
                    {
                        foreach (var e in those)
                        {
                            var now = Now(e);
                            var (onA, onB) = Sizes(e, now);
                            on = Rolling.Run(this, on, now, onA, shorter, Known, !round, onB, Asked);
                            foreach (var made in shorter.Values) original.Add(made);
                        }
                        return on;
                    }
                    catch (KernelException) { throw declined; }
                }
            }
            if (!picked.Any(e => Rolling.Wants(body, e, Known, !round, Asked))) return Exactly(body, edges, picked, null);
            // Rolled along what is left of a picked edge: the chamfer's distance on the face that now comes first of
            // the edge's two (the rolled chamfer's first side), and on the other.
            (double A, double? B) Sizes(Edge was, Edge now)
            {
                if (size2 is not { } d2) return (size, null);
                var lowest = body.Faces.FirstOrDefault(f => f.Loops.Any(l => l.Coedges.Any(c => ReferenceEquals(c.Edge, now))));
                return lowest == null || !firstOn.TryGetValue(was, out var first) || ReferenceEquals(lowest.Surface, first) ? (size, d2) : (d2, size);
            }
            bool cutLines = false;
            BrepShape InTurn(bool linesLast)
            {
                var rest = new List<Edge>();
                var rolled = new HashSet<Edge>();
                // (shorter: edges that a rolled round cut back at a corner, each with the shorter edge now in its place.)
                // In two goes. First the runs that turn no corner: a curved edge, an arc that ends at sharp corners. Then
                // the runs that do turn corners (round the mouth of a pocket), which often come up against the first
                // kind at their own ends and cross them there (a straight round crossing a ring that is already made
                // is the order that is worked out).
                foreach (bool turning in new[] { false, true })
                    foreach (var e in picked)
                    {
                        // (Picked as well as another edge of a run already rolled: done with it.)
                        if (rolled.Contains(e)) continue;
                        // (An edge an earlier round cut back is rounded as what is left of it.)
                        var now = Now(e);
                        bool turns = round && Rolling.Turns(body, now, Known, Asked);
                        if (turns != turning) continue;
                        if (!Rolling.Wants(body, now, Known, !round, Asked) && !Rolling.EndsOnPatch(body, now)) { rest.Add(e); continue; }
                        // (A straight edge already cut back: left until the edges cut back are done, on the second
                        // try. See below.)
                        if (round && now.Curve is Line3 && !ReferenceEquals(now, e))
                        {
                            cutLines = true;
                            if (linesLast) { rest.Add(e); continue; }
                        }
                        // (The edges of its run, and with them the picked edges they are what is left of.)
                        var run = Rolling.RunOf(body, now, Known, round ? Asked : null);
                        rolled.UnionWith(run);
                        rolled.UnionWith(picked.Where(p => run.Any(x => ReferenceEquals(x, Now(p)))));
                        rolled.Add(e);
                        var (onA, onB) = Sizes(e, now);
                        body = Rolling.Run(this, body, now, onA, shorter, Known, !round, onB, Asked);
                        foreach (var made in shorter.Values) original.Add(made);
                    }
                // The others. One that a rolled round has cut back meets that round at the corner (the flat's edge on a
                // flat-sided boss whose round rim was just rounded): its own round has to cross the first, which is the
                // rolling ball's work too (RunsOut in Rolling.cs), with an exact cylinder for its surface where the edge
                // is straight. Each such round may cut back further edges, so they are taken one at a time until none
                // of what is left has been touched.
                for (int guard = 0; guard <= picked.Count; guard++)
                {
                    var touched = rest.FirstOrDefault(e => !ReferenceEquals(Now(e), e));
                    if (touched == null) break;
                    rest.Remove(touched);
                    var (onA, onB) = Sizes(touched, Now(touched));
                    body = Rolling.Run(this, body, Now(touched), onA, shorter, Known, !round, onB, Asked);
                    foreach (var made in shorter.Values) original.Add(made);
                }
                if (rest.Count == 0) return body;
                var left = body.Edges();
                var numbers = rest.Select(e => left.FindIndex(x => ReferenceEquals(x, e))).ToList();
                if (numbers.Any(i => i < 0)) throw new KernelException($"The {Name} cannot round here yet: an edge next to a rolled round changes with it.");
                return Exactly(body, numbers, rest, FirstOn);
            }
            // A straight edge that a round rolled before it has cut back at a corner (a picked corner of three: two
            // curved edges and the straight one) is rolled at once, as the second round of that corner: it crosses
            // the first and runs out through the third face, and the third edge's round then ends on the ball in the
            // corner (see Rolling, End.Meets). That is the block's corner. Where the corner's three faces are not
            // square to one another the second round's way out crosses the third edge short of where the first
            // round's line on the face comes to it, and the third round finds no way out: two bores overlapping, the
            // ridge between them and the two rims round it at the plate's face (57 degrees between the bores' walls
            // at the ridge). So, where that has declined and nothing else has made it, the same again with such a
            // straight edge left until the edges cut back are done (linesLast): the rims first, then the ridge,
            // which is then the third round and ends on the ball in the corner touching the face and both bores.
            // Tried last of all (see the end of Blended), so that nothing made before is made another way.
            try { return InTurn(linesLast); }
            catch (KernelException declined) when (cutLines && !linesLast)
            {
                declined.Data[CutLinesFirst] = true;
                throw;
            }
        }
        // Outside and inside edges picked together that meet at a corner: in two goes, see InTwoGoes (and
        // FlushCorners, which it turns to). Where that does not come out, what is fallen back on: the inside edges
        // first and each outside edge then as far as what is left of it goes, see InsideFirst. What was said
        // stands where that does not come out either.
        catch (KernelException e) when (round && twoGoes && size2 == null && e.Message.Contains("one outside edge and one inside edge meet at a corner"))
        {
            if (InTwoGoes(shape, edges, size) is { } made) return made;
            if (InsideFirst(shape, edges, size, anyWall) is { } stopped) return stopped;
            throw;
        }
        // The same for chamfers: the outside edges first and the inside edges after, each ending on the outside
        // chamfer it meets, see OutsideFirst. (Not for what is left to do once corners have had their facets
        // cut, see Facetted: what is said there decides which way those corners are made.)
        catch (KernelException e) when (!round && twoGoes && !faceted && size2 == null && e.Message.Contains("one outside edge and one inside edge meet at a corner"))
        {
            if (OutsideFirst(shape, edges, size) is { } made) return made;
            throw;
        }
        // A chamfer of edges in several groups that have no corner in common, where the exact way has no form
        // for the end of one of them (an arc that ends on a wall) and the rolled way, which has, was not let
        // try because other picked edges do share a corner: the groups one after another, see GroupByGroup.
        // Only here, where everything above has said no, so nothing made before is made another way.
        catch (KernelException e) when (!round && twoGoes && !faceted && size2 == null && e.Message.Contains("a round edge ends at a corner where it does not carry on smoothly as another"))
        {
            if (GroupByGroup(S(shape), edges, size) is { } made) return made;
            throw;
        }
        // A chamfer of inside edges whose runs meet at a corner where an outside edge that was not picked comes
        // in (a ball with a post through it: the post's side and its flat end both run into the ball, and the
        // post's rim comes down to the ball between them). Neither run ends on the other: each has to be carried
        // on past the corner and the two mitred. Made from pieces joined on, see MitredFromPieces. Only here,
        // where the ways above have said no, so nothing made before is made another way.
        catch (KernelException e) when (!round && twoGoes && !faceted && size2 == null && e.Message.Contains("an edge that the round does not end on"))
        {
            if (MitredFromPieces(S(shape), edges, size) is { } made) return made;
            // Or the chamfer's side leaves its face before the end, where a part joined on has taken some of the
            // face: made as if the face were whole, the part left as it is. See WholeFaces.
            if (WholeFaces.Run(this, S(shape), edges, size, false) is { } whole) return whole;
            throw new KernelException(e.Message.Replace("cannot round here", "cannot chamfer here").Replace("The fillet does not fit", "The chamfer does not fit"));
        }
        // (The rolled way speaks of rounds; a chamfer made that way is told in its own words.)
        // Every edge of a flat face that narrows to nothing (a sliver's top): the rounds have no room to end on the
        // face near its tips, which the ways above need. Each round is cut by the other instead (see Pinched).
        catch (KernelException e) when (round && size2 == null && !linesLast && (e.Message.Contains("cannot round") || e.Message.Contains("The fillet does not fit")))
        {
            // (Before that: an outside and an inside edge that meet at a corner on the round side of a post or a
            // cone. With a curved edge among them the edges are rolled one after another, and the second is
            // stopped at the first in one set of words or another ("a round that does not cross the round of the
            // next edge at the corner": the two are taken for rounds of one kind that cross). It is the corner of
            // InTwoGoes all the same, with the side round: see FlushCorners and OnARoundSide.)
            if (twoGoes && e.Message.Contains("cannot round here yet"))
            {
                try { if (FlushCorners(S(shape), edges, size, roundOnly: true) is { } flush) return flush; }
                // (Made, measured and found out at a corner: that is said, see RolledTrue.)
                catch (KernelException measured) when (measured.Message != NotRolledTrue) { }
                // (Or one outside edge and two inside edges at a corner, all picked: the two goes as they are,
                // see RoundABoss.)
                if (RoundABoss(shape, edges, size) is { } boss) return boss;
            }
            if (Pinched.Run(this, S(shape), edges, size) is { } made) return made;
            // The round's side leaves its face before the end, where a part joined onto the body has taken some
            // of the face (a ball joined on across a thread's groove, covering the far side of the groove's
            // floor): the round is made as if the face were whole, and the part left as it is. See WholeFaces.
            // Only here, where everything above has said no, so nothing made before is made another way.
            if (twoGoes && !faceted && e.Message.Contains("an edge that the round does not end on") && WholeFaces.Run(this, S(shape), edges, size, true) is { } whole) return whole;
            // Last, a straight edge that a round before it cut back at a corner rounded after the other edges cut
            // back instead of at once (see InTurn): it is then the third round of that corner and ends on the ball.
            if (e.Data.Contains(CutLinesFirst))
                try { return Blended(shape, edges, size, true, null, twoGoes, anyWall, faceted, joins, linesLast: true); }
                catch (KernelException) { }
            throw;
        }
        catch (KernelException e) when (!round && (e.Message.Contains("cannot round here") || e.Message.Contains("The fillet does not fit")))
        {
            throw new KernelException(e.Message.Replace("cannot round here", "cannot chamfer here").Replace("The fillet does not fit", "The chamfer does not fit"));
        }
        // Anything unexpected inside is a case not covered, not a crash of the feature.
        catch (Exception e) when (e is not KernelException) { throw new KernelException($"The {Name} could not {(round ? "round" : "chamfer")} these edges ({e.Message})", e); }
    }
    /// <summary>
    /// A chamfer of inside edges in runs that meet at corners where one outside edge, not picked, comes in: the
    /// list's 29.2, a ball with a post through it off centre, both rings of inside edges picked. At such a corner
    /// three faces meet: the one both runs lie on (the ball), and one more for each run (the post's flat end, the
    /// post's side), which meet each other in the outside edge (the post's rim). Each run's chamfer made alone
    /// ends flush with the other run's face. Picked together, the two are each carried on past the rim and cut by
    /// each other in a mitre, as a skirting board goes round an outside corner: what is filled beyond the rim is
    /// what lies in both chamfers carried on. (the hand-over record, "Kind 2"; OpenCascade's body is that shape.)
    /// </summary>
    /// <remarks>
    /// Made from pieces, each a body of its own made by ways the kernel has, and joined on along faces that lie
    /// in one another:
    ///  1. Each run chamfered alone on the body: the body with that run's wedge.
    ///  2. Each run carried on: a pad is joined onto the body that makes the run's own other face go on past the
    ///     corner (the post's flat end as a wide plate, the post's side as more of the post beyond its end),
    ///     which carries the run's edge on past the corner; the run is chamfered there, and what the chamfer
    ///     added there is its wedge carried on.
    ///  3. What lies in both wedges carried on is the mitred corner piece.
    ///  4. The body with the first run's chamfer, the other runs' wedges, and the corner pieces, joined.
    /// How far a pad goes does not matter so long as the corner pieces do not reach its far side, which is
    /// checked (a piece that does was cut short: a longer or shorter pad is tried, and none that passes means
    /// nothing is made). What comes out must be a sound body, and must add what the wedges and the corner
    /// pieces add, each measured by itself, to two millionths: pieces that overlapped, or left a gap, would
    /// not. Null where the pick is not of this kind or any step is not made; what was said stands.
    /// Held against the figure worked out without the kernel: BlendSurveyTests.TwoInsideChamfersMeetInAMitreAtAnUnpickedRim.
    /// </remarks>
    private BrepShape? MitredFromPieces(BrepShape body, IReadOnlyList<int> edges, double size)
    {
        StageClock.Mark("the ways before (each refusing)");
        var all = body.Edges();
        var picked = edges.Distinct().Where(i => i >= 0 && i < all.Count).Select(i => all[i]).Where(e => HasCorner(body, e)).ToList();
        if (picked.Count < 2) return null;
        try
        {
            // Every picked edge an inside edge between two faces.
            var sides = new Dictionary<Edge, (Face A, Face B)>(ReferenceEqualityComparer.Instance);
            foreach (var e in picked)
            {
                var between = Rolling.Between(body, e);
                if (between.Count != 2 || ReferenceEquals(between[0].F, between[1].F) || Blend.Corner(e, between).Convex) return null;
                sides[e] = (between[0].F, between[1].F);
            }
            bool SameSides(Edge x, Edge y) =>
                (ReferenceEquals(sides[x].A, sides[y].A) && ReferenceEquals(sides[x].B, sides[y].B)) || (ReferenceEquals(sides[x].A, sides[y].B) && ReferenceEquals(sides[x].B, sides[y].A));
            static bool Meet(Edge x, Edge y) => ReferenceEquals(x.V0, y.V0) || ReferenceEquals(x.V0, y.V1) || ReferenceEquals(x.V1, y.V0) || ReferenceEquals(x.V1, y.V1);
            // The runs: picked edges between the same two faces, joined through corners they share.
            var runs = new List<List<Edge>>();
            foreach (var e in picked)
            {
                var touching = runs.Where(g => g.Any(x => SameSides(x, e) && Meet(x, e))).ToList();
                var joined = new List<Edge> { e };
                foreach (var g in touching) { joined.AddRange(g); runs.Remove(g); }
                runs.Add(joined);
            }
            if (runs.Count < 2) return null;
            // The corners where two runs end: the face both lie on, each run's other face, and between those two
            // one outside edge that was not picked; nothing else comes in. Each run needs its own other face
            // carried on there, past the other run's (which is in its way). A corner of two runs that is not like
            // that is not this kind of pick.
            var needs = runs.Select(_ => new List<(Face Own, Face Way, Vec3d At)>()).ToList();
            var mitred = new HashSet<(int, int)>();
            var cornerEdges = body.Edges().Where(e => !e.IsDegenerate).ToList();
            for (int g = 0; g < runs.Count; g++)
                for (int h = g + 1; h < runs.Count; h++)
                    foreach (var eg in runs[g])
                        foreach (var eh in runs[h])
                            foreach (var v in new[] { eg.V0, eg.V1 })
                            {
                                if (!ReferenceEquals(v, eh.V0) && !ReferenceEquals(v, eh.V1)) continue;
                                var here = cornerEdges.Where(x => ReferenceEquals(x.V0, v) || ReferenceEquals(x.V1, v)).ToList();
                                if (here.Count != 3) return null;
                                var rim = here.Single(x => !ReferenceEquals(x, eg) && !ReferenceEquals(x, eh));
                                if (picked.Any(x => ReferenceEquals(x, rim))) return null;
                                Face? shared = new[] { sides[eg].A, sides[eg].B }.FirstOrDefault(f => ReferenceEquals(f, sides[eh].A) || ReferenceEquals(f, sides[eh].B));
                                if (shared == null) return null;
                                Face otherG = ReferenceEquals(sides[eg].A, shared) ? sides[eg].B : sides[eg].A, otherH = ReferenceEquals(sides[eh].A, shared) ? sides[eh].B : sides[eh].A;
                                if (ReferenceEquals(otherG, otherH) || ReferenceEquals(otherG, shared) || ReferenceEquals(otherH, shared)) return null;
                                var beside = Rolling.Between(body, rim);
                                if (beside.Count != 2 || !beside.Any(x => ReferenceEquals(x.F, otherG)) || !beside.Any(x => ReferenceEquals(x.F, otherH))) return null;
                                double span = rim.T1 - rim.T0;
                                if (!Blend.Corner(rim, beside, ReferenceEquals(rim.V0, v) ? rim.T0 + 0.02 * span : rim.T1 - 0.02 * span).Convex) return null;
                                needs[g].Add((otherG, otherH, v.P));
                                needs[h].Add((otherH, otherG, v.P));
                                mitred.Add((g, h));
                            }
            StageClock.Mark("mitre: reading the pick");
            if (mitred.Count == 0) return null;
            double before = MassProperties(body).Volume, extent = Brep.Bounds.Of(body).Diagonal;
            List<int> Numbers(BrepShape on, IEnumerable<Edge> which) { var now = on.Edges(); return which.Select(e => now.FindIndex(x => ReferenceEquals(x, e))).ToList(); }
            // 1. Each run alone, and what it adds.
            var alone = new List<BrepShape>(); var wedges = new List<BrepShape>(); double added = 0;
            foreach (var run in runs)
            {
                var made = S(Blended(body, Numbers(body, run), size, false, null, twoGoes: false));
                alone.Add(made);
                var wedge = S(Boolean(BooleanOp.Subtract, made, new[] { body }));
                wedges.Add(wedge);
                added += MassProperties(wedge).Volume;
            }
            StageClock.Mark("mitre: each run alone, and its wedge");
            // 2. and 3. Each run that ends at such a corner carried on past it, and what lies in two of them.
            // Carried on: the run's own face made to go on past the corner, by a pad joined onto the body there. A
            // flat face goes on as a wide plate set under it; a round post's or bore's side goes on, beyond a flat
            // face that ends it, as the whole post between that flat and the same flat a little further out.
            // (Not by moving the face in the way out, see Retarget: the edges found again there are fitted from
            // corner to corner and no further, and the run's end has to lie on one of them carried on.)
            var box = Brep.Bounds.Of(body);
            double wide = 2 * box.Diagonal;
            static Vec3d Out(Face f) { var c = f.Loops[0].Coedges[0]; var uv = c.Pcurve.At(0.5 * (c.Edge.T0 + c.Edge.T1)); return f.Outward(uv.X, uv.Y).Normalized(); }
            Shape Plate(PlaneSurface plane, Vec3d n, double from, double to)
            {
                Vec3d ex = Vec3d.Cross(n, Math.Abs(n.X) < 0.9 ? Vec3d.UnitX : Vec3d.UnitY).Normalized(), ey = Vec3d.Cross(n, ex);
                var centre = box.Center - n * Vec3d.Dot(box.Center - plane.O, n);
                return Box(new Frame3d(centre - ex * wide - ey * wide + n * from, ex, ey), 2 * wide, 2 * wide, to - from);
            }
            Shape? Pad(Face own, Face way, Vec3d at, double far)
            {
                if (own.Surface is PlaneSurface flat) return Plate(flat, Out(own), -far, 0);
                if (own.Surface is CylinderSurface side && side.TryRound(out var axis, out double radius) && way.Surface is PlaneSurface end)
                {
                    Vec3d ex = Vec3d.Cross(axis, Math.Abs(axis.X) < 0.9 ? Vec3d.UnitX : Vec3d.UnitY).Normalized(), ey = Vec3d.Cross(axis, ex);
                    var whole = Cylinder(new Frame3d(side.O - axis * wide, ex, ey), radius, 2 * wide);
                    var beyond = Plate(end, Out(way), 0, far);
                    // (A post's side has the body inside it, a bore's outside.)
                    var uv = side.Inverse(at, new Vec2d(0, 0));
                    var foot = side.O + axis * Vec3d.Dot(at - side.O, axis);
                    return Vec3d.Dot(own.Outward(uv.X, uv.Y), at - foot) > 0 ? Boolean(BooleanOp.Intersect, whole, new[] { beyond }) : Boolean(BooleanOp.Subtract, beyond, new[] { whole });
                }
                return null;
            }
            List<BrepShape>? corners = null;
            foreach (double far in new[] { size, 0.75 * size, 0.5 * size, 1.5 * size })
            {
                try
                {
                    var carried = new BrepShape?[runs.Count];
                    bool none = false;
                    for (int g = 0; g < runs.Count && !none; g++)
                    {
                        if (needs[g].Count == 0) continue;
                        var pads = new List<Shape>();
                        foreach (var (own, way, at) in needs[g].DistinctBy(x => (x.Own, x.Way)))
                        {
                            if (Pad(own, way, at, far) is not { } pad) { none = true; break; }
                            pads.Add(pad);
                        }
                        if (none) break;
                        var longer = S(Boolean(BooleanOp.Union, body, pads));
                        // The run's edges there: the edges that pass through the middle of one of the run's edges
                        // as it was (the run's two faces are where they were; the edge has only grown).
                        var there = longer.Edges();
                        var numbers = new List<int>();
                        for (int i = 0; i < there.Count; i++)
                        {
                            var x = there[i];
                            if (x.IsDegenerate || x.Curve == null || !HasCorner(longer, x)) continue;
                            foreach (var e in runs[g])
                            {
                                var middle = e.Curve!.At(0.5 * (e.T0 + e.T1));
                                if (!Brep.Bounds.Of(x).Contains(middle, 1e-6 * (1 + extent))) continue;
                                double t = Math.Clamp(x.Curve.ParamOf(middle, 0.5 * (x.T0 + x.T1)), x.T0, x.T1);
                                if (Vec3d.Distance(x.Curve.At(t), middle) <= 1e-6 * (1 + extent)) { numbers.Add(i); break; }
                            }
                        }
                        if (numbers.Count == 0) throw new KernelException("a run was not found again on the body with its face carried on");
                        var filled = S(Blended(longer, numbers, size, false, null, twoGoes: false));
                        carried[g] = S(Boolean(BooleanOp.Subtract, filled, new[] { longer }));
                    }
                    if (none) return null;
                    var pieces = new List<BrepShape>();
                    bool cutShort = false;
                    foreach (var (g, h) in mitred)
                    {
                        var piece = S(Boolean(BooleanOp.Intersect, carried[g]!, new[] { carried[h]! }));
                        // A piece that reaches as far out as a pad goes was cut short there.
                        foreach (var (_, way, _) in needs[g].Concat(needs[h]))
                        {
                            if (way.Surface is not PlaneSurface end) continue;
                            var n = Out(way);
                            foreach (var e in piece.Edges())
                            {
                                if (e.IsDegenerate || e.Curve == null) continue;
                                foreach (double part in new[] { 0.0, 0.25, 0.5, 0.75, 1.0 })
                                    if (Vec3d.Dot(e.Curve.At(e.T0 + part * (e.T1 - e.T0)) - end.O, n) > far - 1e-6 * (1 + extent)) cutShort = true;
                            }
                        }
                        pieces.Add(piece);
                    }
                    if (cutShort) continue;
                    corners = pieces;
                    break;
                }
                catch (KernelException) { }
            }
            StageClock.Mark("mitre: runs carried on, corner pieces");
            if (corners == null) return null;
            // 4. Joined.
            var on = alone[0];
            for (int g = 1; g < runs.Count; g++) on = S(Boolean(BooleanOp.Union, on, new[] { wedges[g] }));
            foreach (var piece in corners)
            {
                added += MassProperties(piece).Volume;
                on = S(Boolean(BooleanOp.Union, on, new[] { piece }));
            }
            StageClock.Mark("mitre: joined");
            double together = MassProperties(on).Volume - before;
            return on.Solids.Count == body.Solids.Count && Math.Abs(together - added) <= 2e-6 * Math.Abs(added) && IsValid(on, out _) ? on : null;
        }
        catch (KernelException) { return null; }
    }

    /// <summary>
    /// A chamfer of picked edges that fall into groups with no corner in common, each group made by itself, one
    /// after another: the hole's rim on a block's top and two edges of a part joined on far below it
    /// (the list's 144.3). Taken together the exact way stops at the rim (an arc that ends on a wall has no
    /// form there) and the rolled way, which makes the rim, is not tried because the other two edges share a
    /// corner and cannot be rolled one after another. Each group alone is something the kernel makes.
    /// </summary>
    /// <remarks>
    /// Groups that are apart do not know of each other, and that is measured, not assumed: what the chamfers
    /// take off together must be what each group takes off the untouched body, added up, to a millionth of
    /// it. Where one group's chamfer reaches another's (an end cut differently, a strip of a shared face taken
    /// twice) the sums differ and nothing is made: null, and what was said before stands. Null also where there
    /// is only one group, where a group's edges are no longer there as they were once an earlier group is made,
    /// or where a group cannot be made by itself. Held against the flats summed without the kernel:
    /// ApartTests.ByTheRule.
    /// </remarks>
    private BrepShape? GroupByGroup(BrepShape body, IReadOnlyList<int> edges, double size)
    {
        var all = body.Edges();
        var picked = edges.Distinct().Where(i => i >= 0 && i < all.Count).Select(i => all[i]).Where(e => HasCorner(body, e)).ToList();
        // The groups: edges joined through corners they share.
        var groups = new List<List<Edge>>();
        foreach (var e in picked)
        {
            var touching = groups.Where(g => g.Any(x => ReferenceEquals(x.V0, e.V0) || ReferenceEquals(x.V0, e.V1) || ReferenceEquals(x.V1, e.V0) || ReferenceEquals(x.V1, e.V1))).ToList();
            var joined = new List<Edge> { e };
            foreach (var g in touching) { joined.AddRange(g); groups.Remove(g); }
            groups.Add(joined);
        }
        if (groups.Count < 2) return null;
        // (An edge of the body as it was, found again in the body as it is now: the same curve between the same
        // two points. An earlier chamfer that came near it has cut it or moved an end, and it is not found.)
        static bool Same(Edge now, Edge was) =>
            ReferenceEquals(now, was) || (now.Curve != null && was.Curve != null && now.Curve.GetType() == was.Curve.GetType()
                && ((Vec3d.Distance(now.V0.P, was.V0.P) < 1e-9 && Vec3d.Distance(now.V1.P, was.V1.P) < 1e-9) || (Vec3d.Distance(now.V0.P, was.V1.P) < 1e-9 && Vec3d.Distance(now.V1.P, was.V0.P) < 1e-9))
                && Vec3d.Distance(now.At(0.5 * (now.T0 + now.T1)), was.At(0.5 * (was.T0 + was.T1))) < 1e-9);
        double before = MassProperties(body).Volume, alone = 0;
        var on = body;
        try
        {
            foreach (var g in groups)
            {
                var first = S(Blended(body, g.Select(e => all.FindIndex(x => ReferenceEquals(x, e))).ToList(), size, false, null, twoGoes: false));
                alone += before - MassProperties(first).Volume;
                if (ReferenceEquals(on, body)) { on = first; continue; }
                var now = on.Edges();
                var numbers = g.Select(e => now.FindIndex(x => Same(x, e))).ToList();
                if (numbers.Any(i => i < 0)) return null;
                on = S(Blended(on, numbers, size, false, null, twoGoes: false));
            }
        }
        catch (KernelException) { return null; }
        double together = before - MassProperties(on).Volume;
        return Math.Abs(together - alone) <= 1e-6 * Math.Abs(alone) && IsValid(on, out _) ? on : null;
    }

    /// <summary>The faces of a shape that the numbers name, or an error that says which number is wrong.</summary>
    private static List<Face> Picked(BrepShape body, IReadOnlyList<int> numbers, string what)
    {
        var all = body.Faces.ToList();
        foreach (int i in numbers)
            if (i < 0 || i >= all.Count) throw new KernelException($"{what}: there is no face {i} (the body has {all.Count}).");
        return numbers.Distinct().Select(i => all[i]).ToList();
    }

    /// <summary>
    /// Hollows the body out (see <see cref="Retarget"/>): a copy of it with every face moved inward by the wall's
    /// thickness, and the faces to be opened moved outward instead so that the copy sticks out through them, is cut
    /// from the body. A negative thickness grows the wall outward (see <see cref="Outside"/>).
    /// </summary>
    public Shape Shell(Shape shape, IReadOnlyList<int> openFaces, double thickness)
    {
        var body = S(shape);
        var open = Picked(body, openFaces, "Shell");
        if (thickness == 0 || !double.IsFinite(thickness)) throw new KernelException("Shell: the thickness must not be zero.");
        try
        {
            if (thickness < 0) return Outside(body, open, -thickness);
            KernelException declined;
            try
            {
                var made = (BrepShape)Boolean(BooleanOp.Subtract, body, new[] { Inside(body, open, thickness, null) });
                // (What comes back has to draw as a closed body, as on the other two ways.)
                if (ThinWalls.DrawsClosed(MeshToJudge(made, TessellationOptions.Default))) return made;
                declined = new KernelException($"The {Name} cannot make this shell yet: with its faces moved in, the body did not come out closed.");
            }
            catch (KernelException e) { declined = e; }
            // The faces cannot all be moved in. Where the body is a round post with parts joined onto its side, it
            // is hollowed part by part (see JoinedOn), which is exact where it applies. Where part of the body is
            // too thin to hollow (a tube's wall, a rib), the thin part is left solid and the rest hollowed (see
            // ThinWalls). Where neither comes out, the first refusal stands; unless the body is too thin all over,
            // which is said.
            try { return JoinedOn.Shell(this, body, open, thickness); }
            catch (KernelException) { }
            try { return ThinWalls.Shell(this, Smoothed(body, open, thickness, out var opened, out _), opened, thickness, body); }
            catch (KernelException e) when (e.Message.StartsWith("Shell:")) { throw; }
            catch (KernelException) { }
            // Last, the faces to be opened moved out by less than the wall (see OpenedNearer).
            return OpenedNearer(body, open, thickness) ?? throw declined;
        }
        catch (Exception e) when (e is not KernelException) { throw new KernelException($"The {Name} could not hollow this body ({e.Message})", e); }
    }

    /// <summary>
    /// The shell that grows outward (v196): the body with every face but the open ones moved out by the wall, less the body
    /// itself. The hollow is the body as it was; at an open face the wall ends in that face's plane.
    /// </summary>
    /// <remarks>
    /// Outside corners stay sharp (the moved faces are carried on until they meet), as OpenCascade makes them. Before
    /// it is given out the shell is held to what it must be: it draws as a closed body, its volume is the grown body's
    /// less the body's, and the grown body's skin is nowhere nearer the body than the wall, but at the open faces.
    /// </remarks>
    private BrepShape Outside(BrepShape body, IReadOnlyList<Face> open, double wall)
    {
        var moved = new Dictionary<Face, Surface>(ReferenceEqualityComparer.Instance);
        foreach (var f in body.Faces)
            if (!open.Any(o => ReferenceEquals(o, f))) moved[f] = Retarget.Grown(f, wall * (f.Sense ? 1 : -1));
        if (moved.Count == 0) throw new KernelException("Shell: every face is opened, so there is no wall to make.");
        var became = new Dictionary<Face, Face>(ReferenceEqualityComparer.Instance);
        var grown = Retarget.Run(this, body, moved, null, became);
        var made = (BrepShape)Boolean(BooleanOp.Subtract, grown, new[] { body });
        double want = MassProperties(grown).Volume - MassProperties(body).Volume, got = MassProperties(made).Volume;
        var options = TessellationOptions.Default;
        bool right = want > 0 && Math.Abs(got - want) <= 1e-7 * want && IsValid(made, out _) && ThinWalls.DrawsClosed(MeshToJudge(made, options));
        if (right)
        {
            var before = MeshToJudge(body, options);
            var skin = new ProximitySet();
            for (int t = 0; t < before.TriangleCount; t++) { var (a, b, c) = before.Triangle(t); skin.AddTriangle(a, b, c); }
            var after = MeshToJudge(grown, options);
            var opened = open.Select(o => became[o]).ToList();
            var numbers = grown.Faces.Select((f, i) => (f, i)).Where(x => opened.Any(o => ReferenceEquals(o, x.f))).Select(x => x.i).ToHashSet();
            double least = wall - 2 * options.LinearDeflection - 1e-6 * (wall + before.Bounds().Diagonal);
            for (int t = 0; right && t < after.TriangleCount; t++)
            {
                if (numbers.Contains(after.TriangleFace[t])) continue;
                var (a, b, c) = after.Triangle(t);
                if (skin.Closest((a + b + c) / 3) is { } near && near.Distance < least) right = false;
            }
        }
        return right ? made : throw new KernelException($"The {Name} cannot make this outward shell yet: with its faces moved out, the body did not come out right.");
    }

    /// <summary>
    /// The shell with the faces to be opened moved out by half the wall, then a quarter, an eighth and a sixteenth,
    /// until it comes out; null where none does.
    /// </summary>
    /// <remarks>
    /// How far an open face goes out does not change the hollow. What of the inside lies beyond the open face lies
    /// outside the body and goes with it; the open face only has to go out far enough for the faces round it to cross
    /// it. A whole wall is mostly the room there is, but not always: the inside of a dome comes to its lowest point
    /// below the base the dome's height less the wall down, and where the wall is more than half the height that is
    /// less than the wall. Moved out a whole wall the base then passes below the inside altogether and the edge
    /// round it has nowhere to go. Tried only where every other way has declined, so that nothing made before is made
    /// differently now.
    /// </remarks>
    private BrepShape? OpenedNearer(BrepShape body, IReadOnlyList<Face> open, double thickness)
    {
        foreach (double share in new[] { 0.5, 0.25, 0.125, 0.0625 })
            try
            {
                var outBy = new Dictionary<Face, double>(ReferenceEqualityComparer.Instance);
                foreach (var f in open) outBy[f] = share * thickness;
                var made = (BrepShape)Boolean(BooleanOp.Subtract, body, new[] { Inside(body, open, thickness, outBy) });
                if (ThinWalls.DrawsClosed(MeshToJudge(made, TessellationOptions.Default))) return made;
            }
            catch (KernelException) { }
        return null;
    }

    /// <summary>
    /// The body with the rounds taken out of it that a wall of this thickness would shrink to nothing, and the faces
    /// to be opened as they are on that body; the body itself where there are none or they cannot be taken out.
    /// </summary>
    /// <remarks>
    /// Rounds on the body's edges that are no wider than the wall have no inside: moved in by the wall they shrink
    /// to nothing, and the faces either side of them meet in a sharp edge instead, just where they would if the
    /// edge had never been rounded. So those rounds are taken out first (the body before they were made), and the
    /// hollow is that body's faces moved in. The wall keeps its rounds outside: it is the body as given, less the
    /// hollow.
    /// </remarks>
    /// <param name="became">For each face of the body that is still there, the face it is on the body given back.</param>
    internal BrepShape Smoothed(BrepShape body, IReadOnlyList<Face> open, double thickness, out List<Face> opened, out Dictionary<Face, Face>? became)
    {
        opened = open.ToList();
        became = null;
        var away = body.Faces.Where(f => !open.Any(o => ReferenceEquals(o, f)) && Retarget.ShrinksAway(f, -thickness * (f.Sense ? 1 : -1))).ToList();
        if (away.Count == 0) return body;
        try
        {
            var now = new Dictionary<Face, Face>(ReferenceEqualityComparer.Instance);
            var within = Retarget.Run(this, body, new Dictionary<Face, Surface>(ReferenceEqualityComparer.Instance), away, now);
            opened = open.Select(o => now[o]).ToList();
            became = now;
            return within;
        }
        catch (KernelException) { return body; }
    }

    /// <summary>
    /// What a shell cuts out of a body: a copy of it with every face moved inward by the wall's thickness, and the
    /// faces to be opened moved outward instead so that the copy sticks out through them (see <see cref="Retarget"/>).
    /// Throws where the faces cannot be moved in together.
    /// </summary>
    /// <param name="outBy">
    /// How far each face to be opened is moved outward, where that is not the thickness: the face where a part was
    /// cut off the body it is joined onto is moved further, so that the part's inside reaches into that body's
    /// (see <see cref="JoinedOn"/>). Null for none.
    /// </param>
    /// <param name="budget">Given for a piece of a body that is being hollowed part by part: where its faces cannot be moved in together it is taken apart in its turn, as far as this allows, and failing that has its thin walls left solid.</param>
    /// <param name="spent">Told how many cuts are left of the budget afterwards.</param>
    internal BrepShape Inside(BrepShape body, IReadOnlyList<Face> open, double thickness, IReadOnlyDictionary<Face, double>? outBy, JoinedOn.Budget? budget = null, Action<int>? spent = null)
    {
        var within = Smoothed(body, open, thickness, out var opened, out var became);
        // (How far out, asked of the faces as they are now.)
        Func<Face, double>? far = null;
        var byNow = new Dictionary<Face, double>(ReferenceEqualityComparer.Instance);
        if (outBy != null)
        {
            foreach (var (face, distance) in outBy) byNow[became == null ? face : became[face]] = distance;
            far = f => byNow.TryGetValue(f, out double d) ? d : thickness;
        }
        KernelException declined;
        try
        {
            var moved = new Dictionary<Face, Surface>(ReferenceEqualityComparer.Instance);
            foreach (var f in within.Faces)
                moved[f] = Retarget.Grown(f, (opened.Any(o => ReferenceEquals(o, f)) ? far?.Invoke(f) ?? thickness : -thickness) * (f.Sense ? 1 : -1));
            return Retarget.Run(this, within, moved);
        }
        catch (KernelException e) { declined = e; }
        if (Lidded(within, opened, byNow, thickness) is { } through) return through;
        if (budget == null) throw declined;
        {
            // A piece of a body, see JoinedOn: taken apart in its turn; or with its thin walls left solid; or
            // nothing if it is thin all over, which is said in words that begin "Shell:". Where none of that
            // comes out, the first refusal stands.
            if (budget.Depth <= JoinedOn.Budget.Deepest && budget.Cuts > 0)
                try { return JoinedOn.Apart(this, body, open, thickness, outBy, budget); }
                catch (KernelException) { }
                finally { spent?.Invoke(budget.Cuts); }
            if (budget.Failed[0] >= JoinedOn.Budget.FailedMost) throw declined;
            try { return ThinWalls.Hollow(this, within, opened, thickness, far).Hollow; }
            catch (KernelException e) { if (e.Message.StartsWith("Shell:")) throw; budget.Failed[0]++; throw declined; }
        }
    }

    /// <summary>
    /// The inside of a body made the other way round at its flat open faces: each is moved in like the faces that
    /// stay, and the way out is added after, the moved face's own outline pushed out through the wall. Null where
    /// there is no flat face to open or it does not come out.
    /// </summary>
    /// <remarks>
    /// Moving an open face outward so that the inside "sticks out through it" works where the faces round it
    /// cross it. It does not where one of them runs into it smoothly: a block whose top edge is rounded, the top
    /// opened. The top goes up by the wall and the round's inside shrinks down and away from it; the two were
    /// touching along a line and now do not meet at all. What the hollow is there is plain enough: the round's
    /// inside ends where it has turned level, a wall below the old top, and from that line the opening goes
    /// straight up. That is the top moved <i>in</i> (the round's inside still touches it along a line, as outside)
    /// with a straight way out standing on it. Where the faces round the open face cross it, the way out is the
    /// same prism their insides carried on would bound, so both ways give the same hollow inside the body.
    /// (OpenCascade refuses such a shell.)
    /// </remarks>
    /// <param name="outBy">The open faces that have a distance of their own to go out by (a piece's cut faces: see <see cref="JoinedOn"/>); those are moved out as before.</param>
    private BrepShape? Lidded(BrepShape within, List<Face> opened, Dictionary<Face, double> outBy, double thickness)
    {
        var lids = opened.Where(f => f.Surface is PlaneSurface && !outBy.ContainsKey(f)).ToList();
        if (lids.Count == 0) return null;
        // Only where that is the whole story: each face round such an open face either runs into it smoothly all
        // along their edge (its inside then turns level a wall below, on the same line) or stands square to it
        // all the way up (a flat face, a cylinder or a pushed-out curve along the open face's own direction: its
        // inside carried on up is the prism's side). A face that leans there is neither. Its inside carried on
        // would lean too, and a straight way out would leave the wall beside it too thick or, worse, too thin.
        foreach (var lid in lids)
        {
            var first = lid.Loops[0].Coedges[0];
            var at = first.Pcurve.At(0.5 * (first.Edge.T0 + first.Edge.T1));
            var up = lid.Surface.Normal(at.X, at.Y).Normalized();
            foreach (var c in lid.Loops.SelectMany(l => l.Coedges))
            {
                if (c.Edge.IsDegenerate || c.Edge.Curve == null) continue;
                var beside = Rolling.Between(within, c.Edge).Where(x => !ReferenceEquals(x.F, lid)).ToList();
                if (beside.Count != 1) return null;
                var (face, on) = beside[0];
                if (opened.Contains(face)) continue;
                bool square = face.Surface switch
                {
                    PlaneSurface => Math.Abs(Vec3d.Dot(face.Surface.Normal(0, 0).Normalized(), up)) < 1e-9,
                    CylinderSurface round => Vec3d.Cross(round.C.Normalized(), up).Length < 1e-9,
                    ExtrusionSurface pushed => Vec3d.Cross(pushed.D.Normalized(), up).Length < 1e-9,
                    _ => false,
                };
                if (square) continue;
                foreach (double part in new[] { 0.1, 0.5, 0.9 })
                {
                    var uv = on.Pcurve.At(c.Edge.T0 + part * (c.Edge.T1 - c.Edge.T0));
                    if (Vec3d.Cross(face.Surface.Normal(uv.X, uv.Y).Normalized(), up).Length > 1e-7) return null;
                }
            }
        }
        try
        {
            var moved = new Dictionary<Face, Surface>(ReferenceEqualityComparer.Instance);
            foreach (var f in within.Faces)
                moved[f] = Retarget.Grown(f, (outBy.TryGetValue(f, out double far) ? far : opened.Contains(f) && !lids.Contains(f) ? thickness : -thickness) * (f.Sense ? 1 : -1));
            var became = new Dictionary<Face, Face>(ReferenceEqualityComparer.Instance);
            var copy = Retarget.Run(this, within, moved, null, became);
            var faces = copy.Faces.ToList();
            // (From the moved face out through the wall and as far again.)
            var ways = lids.Select(lid => Extrude(FaceProfile(copy, faces.IndexOf(became[lid])), 0, 2 * thickness)).ToList();
            return (BrepShape)Boolean(BooleanOp.Union, copy, ways);
        }
        catch (KernelException) { return null; }
    }

    /// <summary>Offset Face: the chosen faces moved along their outward normals, the faces round them following (see <see cref="Retarget"/>).</summary>
    public Shape OffsetFaces(Shape shape, IReadOnlyList<int> faces, double distance)
    {
        var body = S(shape);
        var moved = new Dictionary<Face, Surface>(ReferenceEqualityComparer.Instance);
        try
        {
            var picked = Picked(body, faces, "Offset Face");
            if (picked.Count == 0 || distance == 0) return body;
            BrepShape Moved(IEnumerable<Face> which)
            {
                moved.Clear();
                foreach (var f in which) moved[f] = Retarget.Grown(f, distance * (f.Sense ? 1 : -1));
                return Retarget.Run(this, body, moved);
            }
            // The rounds beside a flat face go with it and keep their radius, the faces beyond them stay (v197): first of all
            // the ways, so that a side moved in by a little is the same kind of body as one moved in by a lot or out.
            // (Moved alone, in by less than the radius, it cut into the rounds; by more, it could not be moved.)
            if (Retarget.WithRounds(body, picked, distance) is { } carried)
                try { return Retarget.Run(this, body, carried.Moved, null, null, carried.By); }
                catch (KernelException) { }
            try { return Moved(picked); }
            catch (KernelException)
            {
                // Faces that run smoothly into others cannot always be moved without them: then all of them go (v197).
                var run = Retarget.SmoothRun(body, picked);
                if (run.Count > picked.Count)
                    try { return Moved(run); }
                    catch (KernelException) { }
                if (distance < 0)
                {
                    moved.Clear();
                    foreach (var f in picked) if (f.Surface is PlaneSurface) moved[f] = Retarget.Grown(f, distance * (f.Sense ? 1 : -1));
                    if (moved.Count == picked.Count && Retarget.CutIn(this, body, moved) is { } cut) return cut;
                }
                throw;
            }
        }
        catch (Exception e) when (e is not KernelException) { throw new KernelException($"The {Name} could not move these faces ({e.Message})", e); }
    }

    /// <summary>Draft: the chosen faces tilted about the neutral plane (see <see cref="Retarget.Drafted"/>).</summary>
    public Shape Draft(Shape shape, IReadOnlyList<int> faces, Vec3d pullDirection, Plane3d neutralPlane, double angle)
    {
        var body = S(shape);
        if (!(Math.Abs(angle) < Math.PI / 2 - 1e-6)) throw new KernelException("Draft: the angle must be less than a right angle.");
        var moved = new Dictionary<Face, Surface>(ReferenceEqualityComparer.Instance);
        try
        {
            foreach (var f in Picked(body, faces, "Draft")) moved[f] = Retarget.Drafted(f, pullDirection, neutralPlane, angle);
            if (moved.Count == 0 || angle == 0) return body;
            try { return Retarget.Run(this, body, moved); }
            catch (KernelException) when (Retarget.CutIn(this, body, moved) is { } cut) { return cut; }
        }
        catch (Exception e) when (e is not KernelException) { throw new KernelException($"The {Name} could not draft these faces ({e.Message})", e); }
    }

    /// <summary>
    /// Cuts the shape with a plane (see <see cref="PlaneSplit"/>). The result is checked before it is given out: both
    /// parts have to be proper closed solids and their volumes have to add up to the original's. A case the split
    /// does not cover, or a result that fails the check, is a <see cref="KernelException"/>.
    /// </summary>
    public (Shape? Positive, Shape? Negative) Split(Shape shape, Plane3d plane)
    {
        var s = S(shape);
        List<Solid> above, below;
        try { (above, below) = PlaneSplit.Run(s, plane.Normal, plane.D); }
        catch (Exception e) when (e is not KernelException) { throw new KernelException($"The {Name} could not split this body ({e.Message})", e); }
        // All on one side: the shape itself, untouched.
        if (below.Count == 0) return (s, null);
        if (above.Count == 0) return (null, s);
        BrepShape p = New(above), q = New(below);
        foreach (var part in new[] { p, q })
            if (Validity.Check(part) is { } problem) throw new KernelException($"The {Name}'s split did not come out right ({problem})");
        double whole = MassProps.Compute(s).Volume, sum = MassProps.Compute(p).Volume + MassProps.Compute(q).Volume;
        if (Math.Abs(sum - whole) > 1e-9 * Math.Abs(whole) + FittedSlack(p, q)) throw new KernelException($"The {Name}'s split did not come out right (the parts' volumes do not add up).");
        return (p, q);
    }

    /// <summary>Any matrix that can be undone: moves, turns, mirrors, equal and unequal scales, shears. All exact.</summary>
    public Shape Transform(Shape shape, Mat4d matrix)
    {
        double det = BrepShape.Det3(matrix);
        if (!(Math.Abs(det) > 1e-300) || double.IsNaN(det)) throw new KernelException("Transform: the matrix flattens the shape.");
        return S(shape).Transformed(matrix);
    }

    public IReadOnlyList<Shape> Solids(Shape shape) => S(shape).Solids.Select(s => (Shape)New(new[] { s })).ToList();
    public Shape Compound(IReadOnlyList<Shape> shapes) => New(shapes.SelectMany(s => S(s).Solids));

    private const string NotFlat = "TarazedCad.FaceProfile.NotFlat";
    /// <summary>Whether a refusal says that the face asked about is not flat (it has no profile, whoever is asked), not that this kernel cannot give its profile yet.</summary>
    internal static bool FaceIsNotFlat(KernelException refusal) => refusal.Data.Contains(NotFlat);

    /// <summary>
    /// The boundary of a planar face as a sketch profile on a frame whose normal points out of the solid, the outer
    /// loop counter-clockwise.
    /// </summary>
    public PlanarProfile FaceProfile(Shape shape, int face)
    {
        var faces = S(shape).Faces.ToList();
        if (face < 0 || face >= faces.Count) throw new KernelException("Face profile: no such face.");
        var f = faces[face];
        if (f.Surface is not PlaneSurface p)
        {
            var refusal = new KernelException("Face profile: the face is not planar.");
            refusal.Data[NotFlat] = true;
            throw refusal;
        }
        // A frame on the plane with Z out of the solid; seen from outside, the loops as stored run counter-clockwise
        // when the outside is the natural side, clockwise otherwise (then they are walked backwards).
        var normal = Vec3d.Cross(p.X, p.Y);
        var frame = f.Sense ? new Frame3d(p.O, p.X, Vec3d.Cross(normal, p.X)) : new Frame3d(p.O, p.X, Vec3d.Cross(p.X, normal));
        var loops = f.Loops.Select(l => new Loop2d((f.Sense ? l : l.Reversed()).Coedges.Select(c => Flat(frame, c)).ToList())).ToList();
        return new PlanarProfile(frame, new Region2d(loops[0], loops.Skip(1).ToList()));
    }

    /// <summary>One coedge as a sketch segment on the frame, running the way the coedge runs.</summary>
    private static Curve2d Flat(Frame3d frame, Coedge c)
    {
        var e = c.Edge;
        Curve2d seg;
        switch (e.Curve)
        {
            case Line3:
                seg = new LineSeg2d(frame.ToLocal(e.At(e.T0)), frame.ToLocal(e.At(e.T1)));
                break;
            case Ellipse3 el when el.IsCircle(out var r):
                {
                    var centre = frame.ToLocal(el.O);
                    var start = frame.ToLocal(e.At(e.T0));
                    // Seen on the frame the circle runs counter-clockwise when its own normal agrees with the frame's.
                    bool ccw = Vec3d.Dot(Vec3d.Cross(el.A, el.B), frame.ZDir) > 0;
                    double a0 = (start - centre).Angle, sweep = (e.T1 - e.T0) * (ccw ? 1 : -1);
                    seg = ReferenceEquals(e.V0, e.V1) && Math.Abs(Math.Abs(sweep) - MathX.TwoPi) < 1e-9
                        ? new CircleSeg2d(centre, r, a0, !ccw)
                        : new ArcSeg2d(centre, r, a0, sweep);
                    break;
                }
            case Ellipse3 el:
                {
                    if (Math.Abs(Vec3d.Dot(el.A, el.B)) > 1e-9 * el.A.Length * el.B.Length) throw new KernelException("Face profile: a sheared ellipse cannot be a sketch segment yet.");
                    var a2 = new Vec2d(Vec3d.Dot(el.A, frame.XDir), Vec3d.Dot(el.A, frame.YDir));
                    bool ccw = Vec3d.Dot(Vec3d.Cross(el.A, el.B), frame.ZDir) > 0;
                    // With the minor axis a quarter turn counter-clockwise from the major, the sketch parameter equals
                    // the curve's own when that is how B lies, and its negative otherwise.
                    seg = new EllipseSeg2d(frame.ToLocal(el.O), el.A.Length, el.B.Length, a2.Angle, ccw ? e.T0 : -e.T0, (e.T1 - e.T0) * (ccw ? 1 : -1));
                    break;
                }
            case BSpline3 b:
                seg = new SplineSeg2d(b.Poles.Select(frame.ToLocal).ToList(), b.Degree, b.Knots.ToList(), b.Weights?.ToList());
                break;
            default: throw new KernelException("Face profile: unsupported edge.");
        }
        return c.Forward ? seg : seg.Reversed();
    }

    // ---- query ----
    public ShapeMesh Tessellate(Shape shape, TessellationOptions options) => Tessellator.Run(S(shape), options, toDraw: true);

    /// <summary>
    /// A body's mesh for the kernel's own use: to see whether a body it made draws closed, passes through
    /// itself, is thinner than it should be. The mesh as it has always been drawn, without what v155 does for a
    /// mesh that is to be shown (see Tessellator.Run, toDraw): several of these readings stand in for a
    /// judgement of the body, and a mesh that closes more often would change what is made and what is said.
    /// </summary>
    internal ShapeMesh MeshToJudge(Shape shape, TessellationOptions options) => Tessellator.Run(S(shape), options);
    public MassProperties MassProperties(Shape shape) => MassProps.Compute(S(shape));
    public Box3d Bounds(Shape shape) => Brep.Bounds.Of(S(shape));
    public bool IsValid(Shape shape, out string? problem) => (problem = Validity.Check(S(shape))) == null;
    public int FaceCount(Shape shape) => S(shape).Faces.Count();
    public int EdgeCount(Shape shape) => S(shape).Edges().Count;

    // ---- exchange ----
    /// <summary>
    /// A solid with flat faces from a closed triangle mesh (see Facets.cs): triangles in one plane that hang together
    /// become one face. Checked before it is given out.
    /// </summary>
    public Shape FromMesh(ShapeMesh mesh)
    {
        BrepShape made;
        try { made = New(Facets.Solids(mesh)); }
        catch (Exception e) when (e is not KernelException) { throw new KernelException($"The {Name} could not make a solid of this mesh ({e.Message})", e); }
        if (Problem(made) is { } problem) throw new KernelException($"The {Name}'s solid from this mesh did not come out right ({problem})");
        return made;
    }
    public byte[] Serialize(Shape shape) => BrepFile.Write(S(shape), compress: true);
    public Shape Deserialize(byte[] data) => BrepFile.Read(this, data);

    /// <summary>
    /// The shape in OpenCascade's BRep text format, faces and edges in the same order, for handing it to the
    /// OpenCascade kernel (<see cref="IGeometryKernel.Deserialize"/> there takes this text).
    /// </summary>
    public byte[] ToOpenCascade(Shape shape) => System.Text.Encoding.ASCII.GetBytes(OcctText.Write(S(shape)));
    /// <summary>
    /// Reads a STEP file. Each solid is built exactly (and repaired where the file needs it, see StepIn.cs); one that
    /// cannot be comes as a mesh only, with the reason in the document's warnings.
    /// </summary>
    public ImportedDocument ImportStep(string path, TessellationOptions tessellation) => StepIn.Read(this, path, tessellation, out _);

    /// <summary>The same, also saying how many solids were built exactly and how many came as meshes only.</summary>
    internal ImportedDocument ImportStep(string path, TessellationOptions tessellation, out StepIn.Outcome outcome) => StepIn.Read(this, path, tessellation, out outcome);

    /// <summary>Writes each item as a part of its own, placed by its transform (applied to the geometry).</summary>
    public void ExportStep(string path, IReadOnlyList<ExportItem> items)
    {
        if (items == null || items.Count == 0) throw new KernelException("STEP export: there is nothing to export.");
        StepExport.Write(path, items.Select(i => { var n = new ExportNode { Name = i.Name }; n.Bodies.Add(i); return n; }).ToList(), S);
    }

    /// <summary>
    /// Writes the component tree: a product per component, sub-components placed in their parents, components with
    /// equal content written once, body names and colours on the solids and face colours on the faces.
    /// </summary>
    public void ExportStep(string path, ExportNode root)
    {
        if (root == null) throw new KernelException("STEP export: there is nothing to export.");
        StepExport.Write(path, new[] { root.Normalized() }, S);
    }

    public void Dispose() { }
}

/// <summary>Checks that a shape is a properly closed, consistently oriented solid whose curves lie on its surfaces.</summary>
internal static class Validity
{
    /// <summary>
    /// Whether a point is near a curve given by points along it: within one of the stretches between two of them,
    /// that is, no further from either end of it than one and a half times the stretch's length. (A point of the
    /// curve between two of its sample points is no further from either than the curve is long between them, and
    /// that is the straight distance and a little: a hundredth more on a sixteenth of a circle.)
    /// </summary>
    internal static bool NearAStretch(Vec3d[] along, Vec3d p, double slack)
    {
        for (int k = 0; k + 1 < along.Length; k++)
        {
            double stretch = 1.5 * Vec3d.Distance(along[k], along[k + 1]) + slack;
            if (Vec3d.Distance(p, along[k]) <= stretch && Vec3d.Distance(p, along[k + 1]) <= stretch) return true;
        }
        return false;
    }

    /// <summary>How far apart on the surface two nearby places in its (u, v) plane are, by the surface's own directions at the first.</summary>
    private static double UvStep(Surface s, Vec2d a, Vec2d b)
    {
        s.Eval(a.X, a.Y, out _, out var su, out var sv);
        return (su * (b.X - a.X) + sv * (b.Y - a.Y)).Length;
    }


    /// <summary>Null when the shape is valid, else the first problem found.</summary>
    /// <param name="measure">Also measure each solid's volume, to see that it is not inside out. (The slowest part by
    /// far on a body with many curved edges; a caller that learns the same from the body's mesh passes false.)</param>
    public static string? Check(BrepShape shape, bool measure = true)
    {
        if (shape.Solids.Count == 0) return "The shape is empty.";
        double size = Math.Max(1, Bounds.Of(shape).Diagonal), tol = 1e-7 * size;
        int si = 0;
        foreach (var solid in shape.Solids)
        {
            si++;
            // Every edge must be used exactly twice, once each way as seen from outside: that is what makes the skin
            // closed and gives it one consistent outside.
            var uses = new Dictionary<Edge, (int Along, int Against)>(ReferenceEqualityComparer.Instance);
            int fi = 0;
            foreach (var f in solid.Faces)
            {
                fi++;
                if (f.Loops.Count == 0) return $"Solid {si}, face {fi}: no boundary.";
                for (int li = 0; li < f.Loops.Count; li++)
                {
                    var l = f.Loops[li];
                    double area = l.UvArea();
                    if (li == 0 ? !(area > 0) : !(area < 0)) return $"Solid {si}, face {fi}: loop {li + 1} runs the wrong way round.";
                    for (int ci = 0; ci < l.Coedges.Count; ci++)
                    {
                        var c = l.Coedges[ci]; var next = l.Coedges[(ci + 1) % l.Coedges.Count];
                        var e = c.Edge;
                        if (!ReferenceEquals(c.End, next.Start)) return $"Solid {si}, face {fi}: loop {li + 1} is not closed.";
                        // (An edge read from a file whose faces do not quite meet is allowed the gap that was measured
                        // on it: see Edge.Slack. Every other edge has none.)
                        double loose = Math.Max(tol, e.Slack);
                        // The loop is also continuous in the (u, v) plane (compared as points in space).
                        if (Vec3d.Distance(f.Surface.At(c.UvEnd.X, c.UvEnd.Y), f.Surface.At(next.UvStart.X, next.UvStart.Y)) > Math.Max(loose, next.Edge.Slack))
                            return $"Solid {si}, face {fi}: loop {li + 1} has a gap.";
                        // (And in (u, v) itself, not a turn apart at a seam. Apart in those numbers by more than a
                        // millionth is still no jump where it is no distance on the surface: a surface from another
                        // program may count 75 across half a millimetre.)
                        if (Vec2d.Distance(c.UvEnd, next.UvStart) > 1e-6 * Math.Max(1, Math.Max(c.UvEnd.Length, next.UvStart.Length))
                            && UvStep(f.Surface, c.UvEnd, next.UvStart) > Math.Max(loose, next.Edge.Slack))
                            return $"Solid {si}, face {fi}: loop {li + 1} jumps in the parameter plane.";
                        // Into and out of a pole edge (a ball's pole, a cone's tip) the loop joins in (u, v) itself:
                        // there a step along u is no distance on the surface, so the rule above lets any jump pass,
                        // but a loop that arrives at the pole at one u and leaves it at another is not closed on the
                        // map, and nothing that walks round the face on the map can get past the pole.
                        if ((c.Edge.IsDegenerate != next.Edge.IsDegenerate)
                            && Vec2d.Distance(c.UvEnd, next.UvStart) > 1e-6 * Math.Max(1, Math.Max(c.UvEnd.Length, next.UvStart.Length)))
                            return $"Solid {si}, face {fi}: loop {li + 1} does not join its pole edge on the surface's map (it comes to {c.UvEnd} and goes on from {next.UvStart}).";
                        // The edge's curve, its vertices and its pcurve on this face agree.
                        for (int k = 0; k <= 4; k++)
                        {
                            double t = e.T0 + (e.T1 - e.T0) * k / 4;
                            var uv = c.Pcurve.At(t);
                            if (Vec3d.Distance(f.Surface.At(uv.X, uv.Y), e.At(t)) > loose) return $"Solid {si}, face {fi}: an edge does not lie on the face's surface.";
                        }
                        if (e.IsDegenerate) continue;
                        if (Vec3d.Distance(e.At(e.T0), e.V0.P) > loose || Vec3d.Distance(e.At(e.T1), e.V1.P) > loose) return $"Solid {si}, face {fi}: an edge does not end at its vertices.";
                        uses.TryGetValue(e, out var u);
                        // Seen from outside the loop runs as stored on a face whose outside is its natural side, the
                        // other way otherwise.
                        if (c.Forward == f.Sense) u.Along++; else u.Against++;
                        uses[e] = u;
                    }
                }
            }
            foreach (var (_, u) in uses)
                if (u.Along != 1 || u.Against != 1)
                    return u.Along + u.Against != 2 ? $"Solid {si}: an edge is used by {u.Along + u.Against} faces instead of 2 (the skin is not closed)." : $"Solid {si}: two neighbouring faces disagree about which side is outside.";
            // Corners are where edges end, and nowhere else: two corners at one place would be one corner that the
            // skin is not joined at, and a corner part way along an edge would be an edge that should have been
            // divided there (the faces round it then touch or cross without the skin knowing).
            var corners = uses.Keys.SelectMany(e => new[] { e.V0, e.V1 }).Distinct(ReferenceEqualityComparer.Instance).Cast<Vertex>().ToList();
            // The corners are sorted into the cells of a grid, so that each is compared with those near it only, and
            // each edge with the corners in the cells it passes: a body made from a mesh has tens of thousands of
            // corners, and comparing every one with every other and with every edge takes minutes.
            var extent = Box3d.Empty;
            foreach (var v in corners) extent.Add(v.P);
            double cell = Math.Max(4 * tol, extent.Diagonal / Math.Max(1, Math.Cbrt(corners.Count)));
            (int, int, int) CellOf(Vec3d p) => ((int)Math.Floor((p.X - extent.Min.X) / cell), (int)Math.Floor((p.Y - extent.Min.Y) / cell), (int)Math.Floor((p.Z - extent.Min.Z) / cell));
            var grid = new Dictionary<(int, int, int), List<Vertex>>();
            foreach (var v in corners)
            {
                var (cx, cy, cz) = CellOf(v.P);
                // (A cell is wider than the distance looked for, so two corners that close are in the same cell or in
                // cells next to each other.)
                for (int dx = -1; dx <= 1; dx++)
                    for (int dy = -1; dy <= 1; dy++)
                        for (int dz = -1; dz <= 1; dz++)
                            if (grid.TryGetValue((cx + dx, cy + dy, cz + dz), out var near))
                                foreach (var other in near)
                                    if (Vec3d.Distance(v.P, other.P) <= tol) return $"Solid {si}: two corners at one place are not joined.";
                if (!grid.TryGetValue((cx, cy, cz), out var here)) grid[(cx, cy, cz)] = here = new List<Vertex>(2);
                here.Add(v);
            }
            foreach (var e in uses.Keys)
            {
                var reach = Box3d.Empty;
                var along = new Vec3d[17];
                for (int k = 0; k <= 16; k++) reach.Add(along[k] = e.At(e.T0 + (e.T1 - e.T0) * k / 16));
                double pad = Vec3d.Distance(reach.Min, reach.Max) / 8 + tol, middle = 0.5 * (e.T0 + e.T1);
                bool straight = e.Curve is Line3;
                // (And, for the corners that are, in the box of one of the short stretches the edge is drawn in to
                // a third of a radian each: sixteen stretches of a thread's edge are each a good part of a turn,
                // and every corner of the thread beside it is near one of them.)
                Stretches? fine = null;
                string? Tried(Vertex v)
                {
                    if (ReferenceEquals(v, e.V0) || ReferenceEquals(v, e.V1)) return null;
                    if (v.P.X < reach.Min.X - pad || v.P.X > reach.Max.X + pad || v.P.Y < reach.Min.Y - pad || v.P.Y > reach.Max.Y + pad || v.P.Z < reach.Min.Z - pad || v.P.Z > reach.Max.Z + pad) return null;
                    // A curved edge's box is mostly empty (a helix's holds the whole shaft): the corner must also be
                    // near one of the edge's sixteen stretches, each of which stays within its own length of both its
                    // ends, before the nearest point of the curve is looked for.
                    if (!straight && !NearAStretch(along, v.P, tol)) return null;
                    if (!straight && !(fine ??= new Stretches(e.Curve!, e.T0, e.T1, size)).Near(v.P, tol)) return null;
                    double t = e.Curve!.ParamOf(v.P, middle);
                    return t > e.T0 && t < e.T1 && Vec3d.Distance(e.At(t), v.P) <= tol ? $"Solid {si}: a corner lies on an edge that is not divided there." : null;
                }
                var pads = new Vec3d(pad, pad, pad);
                var (x0, y0, z0) = CellOf(reach.Min - pads); var (x1, y1, z1) = CellOf(reach.Max + pads);
                // (An edge that passes more cells than there are corners is tried against the corners as they come.)
                if ((double)(x1 - x0 + 1) * (y1 - y0 + 1) * (z1 - z0 + 1) > corners.Count)
                {
                    foreach (var v in corners) if (Tried(v) is { } found) return found;
                    continue;
                }
                for (int x = x0; x <= x1; x++)
                    for (int y = y0; y <= y1; y++)
                        for (int z = z0; z <= z1; z++)
                            if (grid.TryGetValue((x, y, z), out var there))
                                foreach (var v in there) if (Tried(v) is { } found) return found;
            }
            // (The shape is measured once, as a whole, and the measurement kept with it: that gives each solid's volume.)
            if (!measure) continue;
            MassProps.Compute(shape);
            if (!(shape.SolidVolumes![si - 1] > 0)) return $"Solid {si}: it is inside out (negative volume).";
        }
        return null;
    }
}
