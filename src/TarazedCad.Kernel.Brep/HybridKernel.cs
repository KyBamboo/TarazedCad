using System.IO.Compression;
using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace TarazedCad.Kernel.Brep;

/// <summary>A shape of the <see cref="HybridKernel"/>: an Tarazed shape, an OpenCascade shape, or an Tarazed shape with its OpenCascade copy.</summary>
public sealed class HybridShape : Shape
{
    private readonly HybridKernel _kernel;
    /// <summary>The shape in the Tarazed kernel; null once OpenCascade has made or changed it.</summary>
    internal BrepShape? Native { get; }
    /// <summary>The shape in the other kernel: the only form of a shape it made, or the copy handed over when it was first needed.</summary>
    internal Shape? Foreign { get; set; }

    internal HybridShape(HybridKernel kernel, BrepShape? native, Shape? foreign) { _kernel = kernel; Native = native; Foreign = foreign; }
    public override IGeometryKernel Kernel => _kernel;
    /// <summary>True while the shape is still the Tarazed kernel's own (nothing OpenCascade made went into it).</summary>
    public bool IsNative => Native != null;
    // The two kernels' keys are of different kinds, so each is marked with where it came from.
    public override string? CacheKey => Native != null ? "a:" + Native.CacheKey : Foreign?.CacheKey is { } k ? "o:" + k : null;
    public override void Dispose() { Foreign?.Dispose(); base.Dispose(); }
}

/// <summary>
/// The Tarazed kernel with OpenCascade behind it, for the time the Tarazed kernel is being built up: every operation the
/// Tarazed kernel has runs there; for the others the shapes are handed to OpenCascade, and what comes back stays an
/// OpenCascade shape from then on. As operations are added to the Tarazed kernel, fewer shapes cross over, until
/// OpenCascade is not needed.
/// </summary>
/// <remarks>
/// Handing over keeps the numbering of faces and edges, so a face picked on an Tarazed shape is the same face when
/// OpenCascade fillets or shells the handed-over copy. Any matrix is applied by the Tarazed kernel, exactly: a body scaled
/// unequally or sheared keeps its faces and edges, each on the surface it has become (a ball an ellipsoid, a cylinder
/// an ellipse swept along a line). Where such a body has to go to OpenCascade later, the surfaces OpenCascade has no
/// name for go over as spline surfaces within 2e-9 mm (OcctText). OpenCascade itself turns every face of such a body
/// into a weighted spline.
/// </remarks>
public sealed class HybridKernel : IGeometryKernel, ICylinderWrapKernel
{
    private readonly BrepKernel _tarazed = new();
    private readonly IGeometryKernel _other;

    /// <param name="openCascade">The OpenCascade kernel (it must read OpenCascade's BRep text in Deserialize). Disposed with this kernel.</param>
    public HybridKernel(IGeometryKernel openCascade) { _other = openCascade; }

    public string Name => "Tarazed B-rep kernel with OpenCascade";
    public KernelCaps Capabilities => _other.Capabilities | _tarazed.Capabilities;
    public IReadOnlyList<string> TakeNotes() => _other.TakeNotes();

    private HybridShape H(Shape s) => s as HybridShape ?? throw new KernelException(s == null ? "Shape is null." : "The shape belongs to a different geometry kernel.");
    private Shape Tarazed(Shape s) => new HybridShape(this, (BrepShape)s, null);
    private Shape Other(Shape s) => new HybridShape(this, null, s);

    /// <summary>OpenCascade's answer to an operation on a body, refused if it is inside out.</summary>
    /// <remarks>
    /// OpenCascade can hand back a body it calls valid whose volume is negative: asked to round an edge of an
    /// Tarazed-made body that ends on a round wall, it returned one of minus 185,000 mm³ for a body of plus 324,000,
    /// and that was shown, and exported, as the result. A body that is inside out is not an answer; saying so
    /// leaves the feature marked as failed with the reason, in place of a wrong shape that looks finished.
    /// </remarks>
    private Shape Sound(string operation, Shape theirs)
    {
        double volume;
        try { volume = _other.MassProperties(theirs).Volume; }
        catch (KernelException) { return Other(theirs); }
        if (volume < 0) throw new KernelException($"{operation}: OpenCascade's result did not come out right (the body is inside out: its volume is {volume:0.###} mm³).");
        return Other(theirs);
    }

    /// <summary>The shape as OpenCascade has it, handing the Tarazed shape over the first time.</summary>
    private Shape O(Shape s)
    {
        var h = H(s);
        return h.Foreign ??= _other.Deserialize(_tarazed.ToOpenCascade(h.Native!));
    }

    /// <summary>
    /// With the environment variable TARAZEDCAD_KERNEL_TRACE set, every join, cut, intersect, split, fillet, chamfer
    /// and helical sweep of Tarazed shapes is reported on the console: done by the Tarazed kernel and how long it took, or handed to
    /// OpenCascade and why. Traced or not, each is counted (<see cref="KernelTally"/>).
    /// </summary>
    private static readonly bool Tracing = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("TARAZEDCAD_KERNEL_TRACE"));
    /// <param name="began">When the operation started (Stopwatch.GetTimestamp).</param>
    private static void Trace(string operation, KernelException? declined, long began)
    {
        KernelTally.Count(operation, declined == null ? KernelTally.ByTarazed : KernelTally.HandedOver, declined?.Message);
        if (!Tracing) return;
        string took = $"{System.Diagnostics.Stopwatch.GetElapsedTime(began).TotalMilliseconds:F0} ms";
        Console.WriteLine(declined == null ? $"Tarazed kernel: {operation} done ({took})." : $"Tarazed kernel: {operation} handed to OpenCascade after {took} ({declined.Message.Split('\n')[0]})");
    }

    /// <summary>Runs the Tarazed kernel's operation; if it declines (a case it does not cover), OpenCascade's.</summary>
    private Shape Prefer(string operation, Func<Shape> tarazed, Func<Shape> other)
    {
        try { var made = Tarazed(tarazed()); KernelTally.Count(operation, KernelTally.ByTarazed); return made; }
        catch (KernelException declined) { KernelTally.Count(operation, KernelTally.HandedOver, declined.Message); return Other(other()); }
    }

    /// <summary>Counts an operation that goes to OpenCascade without the Tarazed kernel being asked: a body in it is OpenCascade's already.</summary>
    private static void Theirs(string operation) => KernelTally.Count(operation, KernelTally.AlreadyOpenCascade);

    // ---- primitives ----
    public Shape Box(Frame3d frame, double sx, double sy, double sz) => Prefer("Box", () => _tarazed.Box(frame, sx, sy, sz), () => _other.Box(frame, sx, sy, sz));
    public Shape Cylinder(Frame3d frame, double radius, double height) => Prefer("Cylinder", () => _tarazed.Cylinder(frame, radius, height), () => _other.Cylinder(frame, radius, height));
    public Shape Cone(Frame3d frame, double r1, double r2, double height) => Prefer("Cone", () => _tarazed.Cone(frame, r1, r2, height), () => _other.Cone(frame, r1, r2, height));
    public Shape Sphere(Vec3d center, double radius) => Prefer("Sphere", () => _tarazed.Sphere(center, radius), () => _other.Sphere(center, radius));
    public Shape Torus(Frame3d frame, double majorRadius, double minorRadius) => Prefer("Torus", () => _tarazed.Torus(frame, majorRadius, minorRadius), () => _other.Torus(frame, majorRadius, minorRadius));

    // ---- sketch-based features ----
    // Straight or tapered, by the Tarazed kernel. A taper that does not fit the outline (a side shrinks to nothing, a
    // circle is drawn in to its centre, two parts run into each other) is refused there and then, in the Tarazed
    // kernel's words: OpenCascade would answer some of those with a body turned through itself (Taper.cs).
    public Shape Extrude(PlanarProfile profile, double start, double end, double taperAngle = 0)
    {
        try { var made = Tarazed(_tarazed.Extrude(profile, start, end, taperAngle)); KernelTally.Count("Extrude", KernelTally.ByTarazed); return made; }
        catch (KernelException refusal) when (!Taper.DoesNotFit(refusal))
        {
            KernelTally.Count("Extrude", KernelTally.HandedOver, refusal.Message);
            return Other(_other.Extrude(profile, start, end, taperAngle));
        }
    }
    public Shape Revolve(PlanarProfile profile, Axis3d axis, double angle) => Prefer("Revolve", () => _tarazed.Revolve(profile, axis, angle), () => _other.Revolve(profile, axis, angle));
    // By the Tarazed kernel along lines, arcs, ellipses and splines, round sharp corners between lines, with a twist
    // or a changing size (which rest round each corner), round a corner next to an arc or curve (the bars cut and
    // joined there), and round closed paths, with a seam where the profile comes back other than it set out; what
    // it declines by OpenCascade. But not a sweep that has no proper body (PathSweeps.HasNoBody: the profile kept
    // in its direction through its own plane, a bend tighter than the profile reaches, cuts at corners that cross,
    // a body through itself): OpenCascade's is a skin that passes through itself, and the refusal is the answer.
    public Shape Sweep(PlanarProfile profile, Path3d path, SweepOptions options)
    {
        long began = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            var made = Tarazed(_tarazed.Sweep(profile, path, options));
            Trace("Sweep", null, began);
            return made;
        }
        catch (KernelException declined) when (!PathSweeps.HasNoBody(declined))
        {
            Trace("Sweep", declined, began);
            return Other(_other.Sweep(profile, path, options));
        }
    }
    // A profile of straight sides, by the Tarazed kernel; one with arcs in it by OpenCascade. A profile whose turns would
    // run into each other is refused there and then (OpenCascade makes a body that passes through itself).
    public Shape HelicalSweep(PlanarProfile profile, Axis3d axis, double pitch, double turns, bool leftHanded = false)
    {
        long began = System.Diagnostics.Stopwatch.GetTimestamp();
        try { var done = Tarazed(_tarazed.HelicalSweep(profile, axis, pitch, turns, leftHanded)); Trace("Helical sweep", null, began); return done; }
        catch (KernelException refusal) when (!Helical.DoesNotFit(refusal))
        {
            Trace("Helical sweep", refusal, began);
            return Other(_other.HelicalSweep(profile, axis, pitch, turns, leftHanded));
        }
    }
    // By the Tarazed kernel, through like outlines and unlike ones, open or closed into a ring; what it declines (a
    // section edge-on to the next, a loft that would pass through itself) by OpenCascade.
    public Shape Loft(IReadOnlyList<PlanarProfile> sections, LoftOptions options)
    {
        long began = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            var made = Tarazed(_tarazed.Loft(sections, options));
            Trace("Loft", null, began);
            return made;
        }
        catch (KernelException declined)
        {
            Trace("Loft", declined, began);
            return Other(_other.Loft(sections, options));
        }
    }

    // ---- modify ----
    public Shape Boolean(BooleanOp op, Shape target, IReadOnlyList<Shape> tools)
    {
        // Bodies that are all still Tarazed shapes are combined by the Tarazed kernel where it can; what it does not cover
        // yet (it says so) goes to OpenCascade.
        if (H(target).Native is { } native && tools.All(t => H(t).Native != null))
        {
            long began = System.Diagnostics.Stopwatch.GetTimestamp();
            try { var done = Tarazed(_tarazed.Boolean(op, native, tools.Select(t => (Shape)H(t).Native!).ToList())); Trace(op.ToString(), null, began); return done; }
            // (Bodies with nothing in common have no intersection, and OpenCascade says the same: it is not
            // handed both bodies to be told so.)
            catch (KernelException e) when (!(op == BooleanOp.Intersect && BrepKernel.CameToNothing(e)))
            {
                Trace(op.ToString(), e, began);
            }
        }
        else Theirs(op.ToString());
        return Sound(op.ToString(), _other.Boolean(op, O(target), tools.Select(O).ToList()));
    }
    public Shape Fillet(Shape shape, IReadOnlyList<int> edges, double radius)
    {
        // Rounded by the Tarazed kernel where it can; what it does not cover, or finds does not fit, goes to
        // OpenCascade (see Handed for what is made of its answer).
        // (All but two refusals: a rim's round bigger than the rim cannot be made by anyone, see Blend.ToTheMiddle,
        // and edges along which the faces run into each other smoothly have nothing to round, see Blend.Never.)
        KernelException? said = null;
        if (H(shape).Native is { } native)
        {
            long began = System.Diagnostics.Stopwatch.GetTimestamp();
            try { var done = Tarazed(_tarazed.Fillet(native, edges, radius)); Trace("Fillet", null, began); return done; }
            catch (KernelException e) when (!Blend.CannotBe(e))
            {
                Trace("Fillet", e, began);
                said = e;
            }
        }
        else Theirs("Fillet");
        return Handed("Fillet", shape, said, theirs => _other.Fillet(theirs, edges, radius));
    }
    public Shape Chamfer(Shape shape, IReadOnlyList<int> edges, double distance, double? distance2 = null)
    {
        KernelException? said = null;
        if (H(shape).Native is { } native)
        {
            long began = System.Diagnostics.Stopwatch.GetTimestamp();
            try { var done = Tarazed(_tarazed.Chamfer(native, edges, distance, distance2)); Trace("Chamfer", null, began); return done; }
            catch (KernelException e) when (!Blend.CannotBe(e)) { Trace("Chamfer", e, began); said = e; }
        }
        else Theirs("Chamfer");
        return Handed("Chamfer", shape, said, theirs => _other.Chamfer(theirs, edges, distance, distance2));
    }

    /// <summary>
    /// OpenCascade's round or chamfer of a body, after the Tarazed kernel declined it with <paramref name="said"/>
    /// (null: the body was OpenCascade's to begin with).
    /// </summary>
    /// <remarks>
    /// Two things were found by giving OpenCascade every round and chamfer of the blend survey that the Tarazed kernel
    /// declines (839 of them). It hands back a body that its own check calls faulty for 29: a thread rounded along
    /// three of its edges came back a fifth smaller, a knob with all its edges rounded 355 mm³ larger. Such a body
    /// was shown as the result; now it is refused, where the body given was sound by the same check. And where it
    /// fails as well, its reason is always the same one ("the radius is too large for the selected edges or the
    /// edge geometry is not supported"): where the Tarazed kernel's own refusal says what does not fit, that is
    /// given, being the one that tells the user what to change.
    /// </remarks>
    private Shape Handed(string operation, Shape shape, KernelException? said, Func<Shape, Shape> blend)
    {
        // ("The fillet does not fit: …" is about the body; "The Tarazed kernel cannot round here yet: …" is not.)
        bool telling = said != null && said.Message.Contains("does not fit");
        var given = O(shape);
        Shape theirs;
        try { theirs = blend(given); }
        catch (KernelException) when (telling) { throw said!; }
        bool faulty;
        try { faulty = !_other.IsValid(theirs, out _) && _other.IsValid(given, out _); }
        catch (KernelException) { faulty = false; }
        if (faulty) throw telling ? said! : new KernelException($"{operation}: OpenCascade's result did not come out right (the body it made has faults by its own check).");
        // Nor is a skin that is not closed. (Ten of the survey's: OpenCascade hands back the faces of the rounded
        // body with some missing, measures a volume for them and calls them valid.)
        if (_other is ICountsSolids counting)
        {
            int before, after;
            try { before = counting.SolidCount(given); after = counting.SolidCount(theirs); }
            catch (KernelException) { before = after = 0; }
            if (after != before) throw telling ? said! : new KernelException($"{operation}: OpenCascade's result did not come out right ({(after == 0 ? "its faces do not close into a body" : $"it is {after} bodies where there {(before == 1 ? "was" : "were")} {before}")}).");
        }
        try { return Sound(operation, theirs); }
        catch (KernelException) when (telling) { throw said!; }
    }
    // Shell, Offset Face and Draft: by the Tarazed kernel where the body keeps its make-up (the same faces, edges and
    // corners, only moved) and its edges are straight or circles; anything else goes to OpenCascade.
    public Shape Shell(Shape shape, IReadOnlyList<int> openFaces, double thickness)
    {
        KernelException? said = null;
        // (A wall thicker than any part of the body leaves nothing to hollow: said at once, not handed over.)
        if (Tried("Shell", shape, native => _tarazed.Shell(native, openFaces, thickness), e => said = e, ThinWalls.NothingToHollow) is { } own) return own;
        try { return Sound("Shell", _other.Shell(O(shape), openFaces, thickness)); }
        // (Where OpenCascade cannot either, and what the Tarazed kernel said was about the body and not about itself,
        // "no part of this body is more than twice the thickness through", that is the more telling of the two.)
        catch (KernelException) when (said != null && said.Message.StartsWith("Shell:")) { throw said; }
    }
    public Shape OffsetFaces(Shape shape, IReadOnlyList<int> faces, double distance) =>
        Tried("Offset Face", shape, native => _tarazed.OffsetFaces(native, faces, distance)) ?? Sound("Offset Face", _other.OffsetFaces(O(shape), faces, distance));
    public Shape Draft(Shape shape, IReadOnlyList<int> faces, Vec3d pullDirection, Plane3d neutralPlane, double angle) =>
        Tried("Draft", shape, native => _tarazed.Draft(native, faces, pullDirection, neutralPlane, angle)) ?? Sound("Draft", _other.Draft(O(shape), faces, pullDirection, neutralPlane, angle));

    /// <summary>The Tarazed kernel's own attempt at an operation on a shape that is still its own: the result, or null when the shape is not its own or it declines (which is traced).</summary>
    /// <param name="forGood">Which of its refusals are about the body and not about the Tarazed kernel: those are the answer, and go straight back to the caller.</param>
    private Shape? Tried(string operation, Shape shape, Func<Shape, Shape> tarazed, Action<KernelException>? declined = null, Func<KernelException, bool>? forGood = null)
    {
        if (H(shape).Native is not { } native) { Theirs(operation); return null; }
        long began = System.Diagnostics.Stopwatch.GetTimestamp();
        try { var done = Tarazed(tarazed(native)); Trace(operation, null, began); return done; }
        catch (KernelException e) when (forGood == null || !forGood(e)) { Trace(operation, e, began); declined?.Invoke(e); return null; }
    }

    // Any matrix that can be undone, by the Tarazed kernel on its own shapes: moves, turns, mirrors, equal and unequal
    // scales, shears.
    public Shape Transform(Shape shape, Mat4d matrix)
    {
        var h = H(shape);
        KernelTally.Count("Transform", h.Native != null ? KernelTally.ByTarazed : KernelTally.AlreadyOpenCascade);
        return h.Native != null ? Tarazed(_tarazed.Transform(h.Native, matrix)) : Other(_other.Transform(h.Foreign!, matrix));
    }

    public (Shape? Positive, Shape? Negative) Split(Shape shape, Plane3d plane)
    {
        // The Tarazed kernel splits its own shapes; the cuts it does not cover yet (it says so) go to OpenCascade.
        if (H(shape).Native is { } native)
        {
            long began = System.Diagnostics.Stopwatch.GetTimestamp();
            try
            {
                var (a, b) = _tarazed.Split(native, plane);
                Trace("Split", null, began);
                return (a == null ? null : Tarazed(a), b == null ? null : Tarazed(b));
            }
            catch (KernelException e) { Trace("Split", e, began); }
        }
        else Theirs("Split");
        var (p, n) = _other.Split(O(shape), plane);
        return (p == null ? null : Other(p), n == null ? null : Other(n));
    }

    public IReadOnlyList<Shape> Solids(Shape shape)
    {
        var h = H(shape);
        return h.Native != null ? _tarazed.Solids(h.Native).Select(Tarazed).ToList() : _other.Solids(h.Foreign!).Select(Other).ToList();
    }

    public Shape Compound(IReadOnlyList<Shape> shapes) =>
        shapes.All(s => H(s).Native != null) ? Tarazed(_tarazed.Compound(shapes.Select(s => (Shape)H(s).Native!).ToList())) : Other(_other.Compound(shapes.Select(O).ToList()));

    public PlanarProfile FaceProfile(Shape shape, int face)
    {
        var h = H(shape);
        if (h.Native != null)
        {
            try { var profile = _tarazed.FaceProfile(h.Native, face); KernelTally.Count("Face profile", KernelTally.ByTarazed); return profile; }
            // (A face that is not flat has no profile, and OpenCascade says the same. It is not asked: asking
            // means handing it the whole body first, and features that try one face after another, Wall Infill
            // for one, ask this of every curved face. The tally showed it: the most frequent hand-over there was.)
            catch (KernelException declined) when (!BrepKernel.FaceIsNotFlat(declined)) { KernelTally.Count("Face profile", KernelTally.HandedOver, declined.Message); }
        }
        else Theirs("Face profile");
        return _other.FaceProfile(O(shape), face);
    }

    public Shape WrapOnCylinder(IReadOnlyList<Region2d> regions, Axis3d axis, Vec3d xRef, double refRadius, double r0, double r1) =>
        Prefer("Wrap on cylinder", () => _tarazed.WrapOnCylinder(regions, axis, xRef, refRadius, r0, r1),
            () => _other is ICylinderWrapKernel wrap ? wrap.WrapOnCylinder(regions, axis, xRef, refRadius, r0, r1) : throw new KernelException($"The {Name} cannot emboss on cylinders."));

    // ---- query: an Tarazed shape answers for itself ----
    public ShapeMesh Tessellate(Shape shape, TessellationOptions options) => H(shape).Native is { } n ? _tarazed.Tessellate(n, options) : _other.Tessellate(H(shape).Foreign!, options);
    public MassProperties MassProperties(Shape shape) => H(shape).Native is { } n ? _tarazed.MassProperties(n) : _other.MassProperties(H(shape).Foreign!);
    public Box3d Bounds(Shape shape) => H(shape).Native is { } n ? _tarazed.Bounds(n) : _other.Bounds(H(shape).Foreign!);
    public bool IsValid(Shape shape, out string? problem) => H(shape).Native is { } n ? _tarazed.IsValid(n, out problem) : _other.IsValid(H(shape).Foreign!, out problem);
    public int FaceCount(Shape shape) => H(shape).Native is { } n ? _tarazed.FaceCount(n) : _other.FaceCount(H(shape).Foreign!);
    public int EdgeCount(Shape shape) => H(shape).Native is { } n ? _tarazed.EdgeCount(n) : _other.EdgeCount(H(shape).Foreign!);

    // ---- exchange ----
    public Shape FromMesh(ShapeMesh mesh) => Prefer("Solid from mesh", () => _tarazed.FromMesh(mesh), () => _other.FromMesh(mesh));
    public byte[] Serialize(Shape shape) => H(shape).Native is { } n ? _tarazed.Serialize(n) : _other.Serialize(H(shape).Foreign!);

    public Shape Deserialize(byte[] data) => IsTarazedData(data) ? Tarazed(_tarazed.Deserialize(data)) : Other(_other.Deserialize(data));

    /// <summary>True for data the Tarazed kernel saved: (gzipped) JSON that starts with its "apexbrep" marker.</summary>
    private static bool IsTarazedData(byte[] data)
    {
        if (data == null || data.Length < 3) return false;
        var head = new byte[16];
        int n;
        try
        {
            if (data[0] == 0x1F && data[1] == 0x8B)
            {
                using var gz = new GZipStream(new MemoryStream(data), CompressionMode.Decompress);
                n = gz.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
            }
            else { n = Math.Min(head.Length, data.Length); Array.Copy(data, head, n); }
        }
        catch (Exception e) when (e is InvalidDataException or IOException) { return false; }
        return System.Text.Encoding.ASCII.GetString(head, 0, n).StartsWith("{\"apexbrep\"", StringComparison.Ordinal);
    }

    // STEP import: by the Tarazed kernel when it can build every solid of the file exactly. When it can build some
    // and not others, OpenCascade reads the file as well and supplies the others, body for body (see Mixed). When
    // it can build none, or OpenCascade finds bodies in the file that the Tarazed kernel has none for, OpenCascade's
    // reading is the result.
    public ImportedDocument ImportStep(string path, TessellationOptions tessellation)
    {
        long began = System.Diagnostics.Stopwatch.GetTimestamp();
        KernelException declined;
        ImportedDocument? own = null;
        try
        {
            own = _tarazed.ImportStep(path, tessellation, out var outcome);
            if (outcome.MeshOnly == 0 && outcome.Exact > 0)
            {
                foreach (var (node, _) in own.Walk())
                    foreach (var b in node.Bodies)
                        if (b.Shape != null) b.Shape = Tarazed(b.Shape);
                Trace("STEP import", null, began);
                return own;
            }
            declined = new KernelException(outcome.Exact + outcome.MeshOnly == 0 ? "no solids found in the file" :
                $"{outcome.MeshOnly} of {outcome.Exact + outcome.MeshOnly} solids not built: " + (own.Warnings.FirstOrDefault(w => w.Contains("is read as a mesh only")) ?? ""));
            if (outcome.Exact == 0) own = null;
        }
        catch (KernelException e) { declined = e; own = null; }
        var doc = _other.ImportStep(path, tessellation);
        if (own != null && Mixed(own, doc, tessellation) is { } taken)
        {
            KernelTally.Count("STEP import", KernelTally.InPart, declined.Message);
            if (Tracing) Console.WriteLine($"Tarazed kernel: STEP import done in part ({System.Diagnostics.Stopwatch.GetElapsedTime(began).TotalMilliseconds:F0} ms): {taken.Swapped} of its bodies from OpenCascade, {taken.Kept} left as meshes ({declined.Message.Split('\n')[0]})");
            return own;
        }
        Trace("STEP import", declined, began);
        foreach (var (node, _) in doc.Walk())
            foreach (var b in node.Bodies)
                if (b.Shape != null) b.Shape = Other(b.Shape);
        return doc;
    }

    /// <summary>
    /// Makes one document of two readings of the same file: the Tarazed kernel's, with each body it could not build
    /// (it has only a mesh of it) replaced by OpenCascade's reading of that body, or left as its mesh if
    /// OpenCascade has no such body. Returns how many were replaced and how many left, or null when the two
    /// readings cannot be put together, in which case nothing has been changed.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The two readers go through a file each in its own way and give no numbers to tell one body from the next by,
    /// so bodies are matched by where they are: the box of a body's display mesh, in the file's own space. Every
    /// body the Tarazed kernel could not build that has one of OpenCascade's in its place (and only one, that no
    /// other claims) is replaced by it.
    /// </para>
    /// <para>
    /// The two need not find the same number of bodies. What the Tarazed kernel could not build and OpenCascade does
    /// not have either stays as the Tarazed kernel read it, a mesh to look at: typically a surface that is not a
    /// solid at all (a winding drawn as sheets, a label), which this program's use of OpenCascade leaves out
    /// of a file altogether. That is more of the file than OpenCascade's reading alone would show. But every
    /// body OpenCascade does find has to be one of the Tarazed kernel's: if it finds one more, the Tarazed kernel's
    /// reading is missing something, and OpenCascade's is used whole.
    /// </para>
    /// </remarks>
    private (int Swapped, int Kept)? Mixed(ImportedDocument own, ImportedDocument theirs, TessellationOptions tessellation)
    {
        static Box3d BoxOf(ImportedBody b, Mat4d world)
        {
            var box = Box3d.Empty;
            foreach (var p in b.Mesh.Positions) box.Add(world.TransformPoint(p));
            return box;
        }
        var mine = own.Walk().SelectMany(n => n.Node.Bodies.Select(b => (Body: b, n.World))).ToList();
        var other = theirs.Walk().SelectMany(n => n.Node.Bodies.Select(b => (Body: b, n.World, Box: BoxOf(b, n.World)))).ToList();
        if (mine.Count < other.Count) return null;
        var used = new HashSet<int>();
        var swaps = new List<(ImportedBody Into, int From, Mat4d World)>();
        int kept = 0;
        // The bodies the Tarazed kernel built take their counterparts out of the running first, so that a body it
        // could not build is not given the counterpart of one it could.
        foreach (bool built in new[] { true, false })
            foreach (var (body, world) in mine)
            {
                if ((body.Shape != null) != built) continue;
                var box = BoxOf(body, world);
                if (box.IsEmpty) { if (!built) kept++; continue; }
                // As near as two meshes of the same body are to each other: each is within its deflection of the body.
                double within = Math.Max(1e-3 * box.Diagonal, 4 * (tessellation.Relative ? tessellation.LinearDeflection * box.Diagonal : tessellation.LinearDeflection));
                int best = -1; double bestOff = double.MaxValue; int near = 0;
                for (int i = 0; i < other.Count; i++)
                {
                    if (used.Contains(i) || other[i].Box.IsEmpty) continue;
                    double off = Math.Max(Vec3d.Distance(other[i].Box.Min, box.Min), Vec3d.Distance(other[i].Box.Max, box.Max));
                    if (off > within) continue;
                    near++;
                    if (off < bestOff) { bestOff = off; best = i; }
                }
                // (None of OpenCascade's in its place: a body it could not build stays the mesh it is.)
                if (best < 0) { if (!built) kept++; continue; }
                // (Several of OpenCascade's in the same place as one it could not build: no telling which is meant.)
                if (!built && near > 1) return null;
                used.Add(best);
                if (!built) swaps.Add((body, best, world));
            }
        // Something OpenCascade found that the Tarazed kernel has no body for: its reading is not the whole file.
        for (int i = 0; i < other.Count; i++)
            if (!used.Contains(i) && !other[i].Box.IsEmpty) return null;
        if (swaps.Count == 0 && kept == 0) return null;
        foreach (var (into, from, world) in swaps)
        {
            var (body, theirWorld, _) = other[from];
            // Into the place the Tarazed kernel's reading has the body at (the two may nest the file's parts differently).
            var move = world.Inverse() * theirWorld;
            bool moved = !move.ApproxEquals(Mat4d.Identity, 1e-12);
            into.Mesh = moved ? body.Mesh.Transformed(move) : body.Mesh;
            into.Shape = body.Shape == null ? null : Other(moved ? _other.Transform(body.Shape, move) : body.Shape);
            if (string.IsNullOrEmpty(into.Name)) into.Name = body.Name;
            into.Color ??= body.Color;
        }
        foreach (var (body, _) in mine)
            if (body.Shape != null && body.Shape is not HybridShape) body.Shape = Tarazed(body.Shape);
        // (What the Tarazed kernel said of them holds, but those OpenCascade supplied are no longer the meshes it says they are.)
        if (kept == 0)
            for (int i = 0; i < own.Warnings.Count; i++)
                own.Warnings[i] = own.Warnings[i].Replace(" is read as a mesh only: ", " is read by OpenCascade: ");
        if (swaps.Count > 0) own.Warnings.Add($"{swaps.Count} of the file's {mine.Count} bodies were read by OpenCascade, the others by the Tarazed kernel.");
        if (kept > 0) own.Warnings.Add($"{kept} of the file's {mine.Count} bodies are shown as meshes only: the Tarazed kernel does not build them and OpenCascade does not find them in the file.");
        return (swaps.Count, kept);
    }

    // STEP export: a design made only of Tarazed shapes is written by the Tarazed kernel; one with any OpenCascade shape in
    // it is written by OpenCascade (the Tarazed shapes handed over).
    public void ExportStep(string path, IReadOnlyList<ExportItem> items)
    {
        bool own = items != null && items.Count > 0 && items.All(i => H(i.Shape).Native != null);
        KernelTally.Count("STEP export", own ? KernelTally.ByTarazed : KernelTally.AlreadyOpenCascade);
        if (own)
            _tarazed.ExportStep(path, items!.Select(i => i with { Shape = H(i.Shape).Native! }).ToList());
        else
            _other.ExportStep(path, (items ?? Array.Empty<ExportItem>()).Select(i => i with { Shape = O(i.Shape) }).ToList());
    }

    public void ExportStep(string path, ExportNode root)
    {
        if (root == null) throw new KernelException("STEP export: there is nothing to export.");
        bool allTarazed = root.BodyCount > 0 && root.Flatten().All(b => H(b.Shape).Native != null);
        ExportNode Copy(ExportNode n)
        {
            var c = new ExportNode { Name = n.Name, Transform = n.Transform };
            foreach (var b in n.Bodies) c.Bodies.Add(b with { Shape = allTarazed ? H(b.Shape).Native! : O(b.Shape) });
            foreach (var k in n.Children) c.Children.Add(Copy(k));
            return c;
        }
        KernelTally.Count("STEP export", allTarazed ? KernelTally.ByTarazed : KernelTally.AlreadyOpenCascade);
        if (allTarazed) _tarazed.ExportStep(path, Copy(root)); else _other.ExportStep(path, Copy(root));
    }

    public void Dispose() { KernelTally.Save(); _tarazed.Dispose(); _other.Dispose(); }
}
