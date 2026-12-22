using TarazedCad.Geometry;
using TarazedCad.Imaging;
using TarazedCad.Mathematics;
using TarazedCad.Step;
using TarazedCad.Step.Parsing;
using TarazedCad.Step.Reading;

namespace TarazedCad.Kernel.Brep;

// STEP import: the solids of a STEP file as exact solids of this kernel, repaired where the file needs it.
//
// The STEP reader (TarazedCad.Step) does everything that is not geometry: it parses the file, reads units, names and
// colours and rebuilds the assembly tree. Each solid it finds is handed to this file, which builds it.
//
// A STEP solid is described the way this kernel describes one (faces cut out of surfaces by loops of edges that lie
// on curves), so most of the work is a translation, entity for entity. What makes it more than that:
//
//  1. STEP gives an edge only its curve in space. This kernel also wants to know where the edge runs in each face's
//     own (u, v) plane, so that is worked out here, edge after edge round each loop, each one starting where the one
//     before ended.
//
//  2. A surface that closes on itself (a cylinder's side) has to be cut open along a seam, and where it shrinks to
//     a point (the tip of a cone, the poles of a ball) the loop needs a collapsed edge. Some programs write seams,
//     some do not: a cylinder's side is then just two circles, a ball no boundary at all. Seams and collapsed edges
//     are added here where the file has none (see Seamed and Whole), dividing an edge of the file where the seam
//     has to meet it.
//
//  3. Files are not always careful. Repairs made here, each only where it is needed:
//       * corners written twice at one place are joined, and edges written twice (once per face, a skin that was
//         never "sewn") are made one;
//       * a corner that is not quite where its faces meet is moved there (files written with few digits);
//       * an edge whose curve does not lie on both its faces, or does not end at its corners, is drawn again as the
//         line in which the two faces really meet (StepHeal.cs), as a straight line or circle where it is one;
//       * loops that run the wrong way round, faces that face inwards and whole solids that are inside out are
//         turned to agree with their neighbours.
//
// What comes out is checked like every other solid of this kernel (Validity.Check): closed, consistently facing
// outward, every edge on both its faces to within a ten-millionth of the solid's size. A solid that cannot be brought
// to that is not passed on as exact: it is read as a mesh only, and the reason is put in the document's warnings.
//
// Not covered, and read as a mesh: faceted solids (flat polygons without surfaces), open shells that do not close
// into a solid, surface kinds this kernel does not have (offset surfaces, self-crossing rings, spline surfaces closed
// both ways round), and files whose faces really do not meet where their edges are (a gap wider than a
// ten-thousandth of the solid's size).

/// <summary>Reads STEP files into exact solids of the Tarazed kernel.</summary>
internal static class StepIn
{
    /// <summary>
    /// Whether a solid declined only because a corner or an edge is further from its faces than an ordinary reading
    /// keeps (a twentieth of a millimetre) is read a second time allowing up to StepSolid.Loosest, and built if that
    /// passes the check, with a note on the body. On by default since v191 (2026-12-20): the author ruled that such a part
    /// is better a solid with the mark ("built loosely: ... volume uncertain by about ...") than a mesh that can only be
    /// looked at and placed (it was off, the reading kept ready, from 2026-12-17). The environment variable
    /// TARAZEDCAD_STEP_LOOSE=0 turns it off for a run.
    /// </summary>
    public static bool LooseSolids { get; set; } = Environment.GetEnvironmentVariable("TARAZEDCAD_STEP_LOOSE") != "0";

    /// <summary>
    /// The note on a body built loosely: the widest gap kept (mm, to two figures, as the warning on loose edges gives
    /// it) and how far its measured volume and its drawing disagree (a fraction), rounded up to a tenth of a per cent
    /// so as not to promise more than the file holds.
    /// </summary>
    internal static string LooseNote(double gap, double off)
    {
        double pct = Math.Max(0.1, Math.Ceiling(off * 1000) / 10);
        return FormattableString.Invariant($"built loosely: the file's edges are up to {gap:G2} mm off its faces; volume uncertain by about {pct:0.#} %");
    }

    /// <summary>What reading one file came to.</summary>
    /// <param name="Exact">Solids built exactly.</param>
    /// <param name="MeshOnly">Solids that could only be read as meshes (each with a warning in the document).</param>
    /// <param name="LooseEdges">Edges of the exact solids that are kept beside their faces (see StepHeal.cs), all solids together.</param>
    /// <param name="WidestGap">The widest gap among them, in mm.</param>
    /// <param name="Sheets">Open shells of surface models shown as meshes beside the solids built from the same models' closed shells.</param>
    public sealed record Outcome(int Exact, int MeshOnly, int LooseEdges = 0, double WidestGap = 0, int Sheets = 0);

    /// <summary>
    /// Reads the file: bodies whose solid could be built come with their exact shape and the kernel's own mesh of it,
    /// the others with a mesh made straight from the file and no shape.
    /// </summary>
    public static ImportedDocument Read(BrepKernel kernel, string path, TessellationOptions? options, out Outcome outcome)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new KernelException("STEP import: no file name given.");
        if (!File.Exists(path)) throw new KernelException($"STEP import: the file '{path}' does not exist.");
        int exact = 0, meshOnly = 0, looseEdges = 0, sheetsShown = 0;
        double widest = 0;
        object gate = new();
        System.Collections.Concurrent.ConcurrentDictionary<string, int> repairs = new();

        // Solids built loosely (see LooseSolids): the faces' surfaces of each, and the widest gap it keeps.
        var loose = new List<(HashSet<object> Surfaces, double Gap, double Off)>();
        // One solid (or one skin of a solid that is several bodies), built, with the looks of its faces.
        (BrepShape Shape, ShapeMesh Mesh, List<(ColorRgba? Color, string Name)> Looks) One(SolidSource source, IReadOnlySet<int>? only, bool whole)
        {
            var solid = new StepSolid(kernel, source, only, whole);
            BrepShape shape; ShapeMesh mesh;
            try { (shape, mesh) = solid.Build(); }
            catch (KernelException strict) when (LooseSolids && solid.DeclinedForGaps)
            {
                // A second reading that keeps gaps up to StepSolid.Loosest. If that fails as well, the reason given
                // is the ordinary reading's.
                var wider = new StepSolid(kernel, source, only, whole, StepSolid.Loosest);
                try { (shape, mesh) = wider.Build(); }
                catch (KernelException) { throw strict; }
                solid = wider;
                // How far the solid's measure and its drawing disagree: the file says no more than that about its
                // volume (v143: 0.34 % on the one file that needed this).
                double exact = MassProps.Compute(shape).Volume, drawn = mesh.Volume();
                double off = exact != 0 ? Math.Abs(exact - drawn) / Math.Abs(exact) : 0;
                lock (gate) loose.Add((shape.Solids.SelectMany(x => x.Faces).Select(f => (object)f.Surface).ToHashSet(ReferenceEqualityComparer.Instance), wider.WidestGap, off));
            }
            foreach (var (what, count) in solid.Repairs) repairs.AddOrUpdate(what, count, (_, n) => n + count);
            if (solid.LooseEdges > 0) lock (gate) { looseEdges += solid.LooseEdges; widest = Math.Max(widest, solid.WidestGap); }
            return (shape, mesh, solid.FaceLooks);
        }

        // Called by the reader for each solid, from several threads at once.
        IReadOnlyList<(Shape Shape, ShapeMesh Mesh)>? Make(SolidSource source, out string? why, out IReadOnlyList<long>? sheets)
        {
            sheets = null;
            try
            {
                List<(BrepShape Shape, ShapeMesh Mesh, List<(ColorRgba? Color, string Name)> Looks)> bodies;
                // (All the solid's faces; or, of a surface model that is solids and sheets together, the faces of
                // its closed shells, the sheets being left to be drawn as they are.)
                IReadOnlySet<int>? faces = null;
                IReadOnlyList<long>? beside = null;
                try { bodies = new() { One(source, null, whole: true) }; }
                catch (SheetsBeside open)
                {
                    faces = open.Closed; beside = open.Sheets;
                    try { bodies = new() { One(source, faces, whole: true) }; }
                    catch (SeveralBodies several) { bodies = Apart(several); }
                }
                catch (SeveralBodies several) { bodies = Apart(several); }
                List<(BrepShape Shape, ShapeMesh Mesh, List<(ColorRgba? Color, string Name)> Looks)> Apart(SeveralBodies several)
                {
                    // Skins that touch: bodies of their own, each built by itself. All of them or none: a body left
                    // out would leave the others looking like the whole of what the file holds.
                    var skins = new (BrepShape Shape, ShapeMesh Mesh, List<(ColorRgba? Color, string Name)> Looks)[several.Skins.Count];
                    var failed = new string?[skins.Length];
                    Parallel.For(0, skins.Length, i =>
                    {
                        try { skins[i] = One(source, several.Skins[i], whole: false); }
                        catch (Exception e) when (e is not OperationCanceledException) { failed[i] = e is KernelException or SeveralBodies ? e.Message : $"it could not be built ({e.GetType().Name}: {e.Message})"; }
                    });
                    int bad = failed.Count(f => f != null);
                    if (bad > 0) throw new KernelException($"it is {skins.Length} bodies written as one solid, and {bad} of them cannot be built (the first: {failed.First(f => f != null)})");
                    var apart = StepSolid.Nested(kernel, skins, source.Options, source.Solid.Is("SHELL_BASED_SURFACE_MODEL"), out int setIn);
                    if (setIn > 0) repairs.AddOrUpdate("closed shells of a surface model that lie in another read as parts of their own", setIn, (_, m) => m + setIn);
                    repairs.AddOrUpdate("bodies written as one solid read as bodies of their own", apart.Count, (_, n) => n + apart.Count);
                    return apart;
                }
                foreach (var (_, mesh, looks) in bodies)
                    // The mesh's faces are the shape's faces in order: each takes its STEP face's colour and name.
                    for (int i = 0; i < mesh.Faces.Count && i < looks.Count; i++)
                    {
                        mesh.Faces[i].Color = looks[i].Color;
                        if (!string.IsNullOrEmpty(looks[i].Name)) mesh.Faces[i].Name = looks[i].Name;
                    }
                Interlocked.Add(ref exact, bodies.Count);
                if (beside != null) Interlocked.Add(ref sheetsShown, beside.Count);
                why = null; sheets = beside;
                return bodies.Select(b => ((Shape)b.Shape, b.Mesh)).ToList();
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception e)
            {
                // A KernelException is a reason given on purpose; anything else is a file this code did not expect.
                Interlocked.Increment(ref meshOnly);
                why = e is KernelException or SeveralBodies or SheetsBeside ? e.Message : $"it could not be built ({e.GetType().Name}: {e.Message})";
                return null;
            }
        }

        ImportedDocument doc;
        try { doc = StepReader.ReadWith(Make, path, options ?? TessellationOptions.Default); }
        catch (Exception e) when (e is IOException or InvalidDataException or FormatException) { throw new KernelException("STEP import: " + e.Message); }
        // (A solid of which there was nothing to draw is not in the document, and is not one that was read as a mesh.)
        meshOnly -= doc.Warnings.Count(w => w.Contains(StepReader.LeftOut));
        if (!repairs.IsEmpty)
            doc.Warnings.Add("Repaired while reading: " + string.Join(", ", repairs.OrderBy(r => r.Key, StringComparer.Ordinal).Select(r => $"{r.Value} {r.Key}")) + ".");
        if (looseEdges > 0)
            doc.Warnings.Add($"{looseEdges} edge{(looseEdges == 1 ? " is" : "s are")} kept where the file has {(looseEdges == 1 ? "it" : "them")} although the faces do not quite meet there (a gap of up to {widest:G2} mm).");
        // The bodies built loosely: each carries its note (a body made of several skins is loose when any skin is).
        if (loose.Count > 0)
        {
            int marked = 0;
            foreach (var (node, _) in doc.Walk())
                foreach (var b in node.Bodies)
                {
                    if (b.Shape is not BrepShape shape) continue;
                    var faces = shape.Solids.SelectMany(x => x.Faces).Select(f => (object)f.Surface).ToList();
                    var hit = loose.Where(l => faces.Any(l.Surfaces.Contains)).ToList();
                    if (hit.Count == 0) continue;
                    b.Note = LooseNote(hit.Max(h => h.Gap), hit.Max(h => h.Off));
                    marked++;
                }
            // (First among the warnings: the insert's feature shows only the first few.)
            doc.Warnings.Insert(0, $"{marked} bod{(marked == 1 ? "y was" : "ies were")} built loosely: " + LooseNote(loose.Max(l => l.Gap), loose.Max(l => l.Off)).Split(": ", 2)[1]);
        }
        outcome = new Outcome(exact, meshOnly, looseEdges, widest, sheetsShown);
        return doc;
    }
}

/// <summary>
/// Raised for a "solid" of a file whose skins touch one another, or do not lie as the outside of a body and the
/// hollows in it do: they are bodies of their own, written as one. Which
/// of the solid's faces make each skin is passed along (the faces by their number in the order the file lists them),
/// for each to be built by itself.
/// </summary>
internal sealed class SeveralBodies : Exception
{
    public IReadOnlyList<IReadOnlySet<int>> Skins { get; }
    public SeveralBodies(IReadOnlyList<IReadOnlySet<int>> skins, bool touching)
        : base(touching ? "it is several bodies written as one solid (a corner of one of its skins lies on an edge of another: they touch)"
            : "it is several bodies written as one solid (its skins are not one body's outside with its hollows inside it)") => Skins = skins;
}

/// <summary>
/// A surface model that is solids and sheets together: some of its shells close (the solids, as some programs write
/// them) and others the file itself gives as open (sheets: a label, a winding drawn as surfaces). The closed ones
/// are built as the solids they are, by themselves; the open ones are shown as the meshes they can only be.
/// </summary>
internal sealed class SheetsBeside : Exception
{
    /// <summary>The faces of the shells that close, numbered as the file lists the model's faces.</summary>
    public IReadOnlySet<int> Closed { get; }
    /// <summary>The file's numbers of the shells that are open.</summary>
    public IReadOnlyList<long> Sheets { get; }
    public SheetsBeside(IReadOnlySet<int> closed, IReadOnlyList<long> sheets)
        : base("it is a surface, not a solid (the file gives it as a shell that is open)") { Closed = closed; Sheets = sheets; }
}

/// <summary>One solid of a STEP file being built as a solid of this kernel.</summary>
internal sealed partial class StepSolid
{
    private readonly BrepKernel _kernel;
    private readonly SolidSource _src;
    private readonly StepFile _f;
    private readonly GeometryBuilder _g;
    /// <summary>Millimetres per length unit of the file.</summary>
    private readonly double _mm;

    /// <summary>The solid's size (its bounding box's diagonal, at least 1 mm) and what counts as "the same place" for it.</summary>
    private double _size = 1, _tol = 1e-7;
    /// <summary>Corners closer together than this are one corner written twice.</summary>
    private double Near => 10 * _tol;
    /// <summary>The furthest a corner or a point of an edge is moved to repair it. Further off, the file is not trusted.</summary>
    private double Reach => 1e-4 * _size;
    /// <summary>How far an edge's end may be from its corner before the edge is drawn again (far tighter than
    /// <see cref="_tol"/>: neighbouring edges have to meet in the faces' parameter planes too).</summary>
    private double EndTol => 1e-10 * _size;

    /// <summary>The colour and name of each face of the built solid, in the solid's face order.</summary>
    public List<(ColorRgba? Color, string Name)> FaceLooks { get; } = new();
    /// <summary>What was repaired, and how many times (worded for the document's warnings).</summary>
    public Dictionary<string, int> Repairs { get; } = new();
    private void Repaired(string what, int count = 1) { if (count > 0) Repairs[what] = Repairs.GetValueOrDefault(what) + count; }

    /// <summary>A solid this code does not build exactly: the reason, worded to follow "… is read as a mesh only: ".</summary>
    private static KernelException Declined(string why) => new(why);

    // ---- the solid as read, before it is built: corners, edges and faces that can still be changed ----

    /// <summary>A corner. <see cref="Into"/>: it was the same place as another corner and has been joined to that one.</summary>
    private sealed class V
    {
        public Vec3d P;
        public V? Into;
        public Vertex? Made;
        public V Root => Into == null ? this : Into = Into.Root;
    }

    /// <summary>An edge: its curve from parameter T0 at corner A to T1 at corner B (T0 below T1, as this kernel wants).</summary>
    private sealed class E
    {
        public Curve3? Curve;
        public double T0, T1;
        public V A = null!, B = null!;
        /// <summary>The file gave the edge the other way round (from B to A): every use of it is turned to match.</summary>
        public bool Turned;
        /// <summary>
        /// Where the edge runs, from A (at 0) to B (at 1), when its curve cannot be used as it is and has to be drawn
        /// again (a curve that is missing, or a closed spline whose join the edge runs across).
        /// </summary>
        public Func<double, Vec3d>? Guide;
        /// <summary>The widest gap between the edge and its faces, where it is kept beside them (StepHeal.cs); else 0.</summary>
        public double Slack;
        public int Uses;
        public Edge? Made;
        public Vec3d At(double s) => Guide != null ? Guide(s) : Curve!.At(T0 + (T1 - T0) * s);
    }

    /// <summary>One boundary of a face as read: its edges in order, each with the way the loop runs along it; or a lone corner.</summary>
    private sealed class L
    {
        public List<(E Edge, bool Fwd)> Items = new();
        public V? Point;
    }

    private sealed class F
    {
        public Surface S = null!;
        /// <summary>The outside of the solid is on the side of the surface's own normal.</summary>
        public bool Sense;
        /// <summary>
        /// Which part of its surface the face is was taken from the directions the file gives its loops (a cap of a
        /// ball or its remainder: the shapes alone cannot say). Such a face is not turned over to suit its neighbours.
        /// </summary>
        public bool Trusted;
        public List<L> Loops = new();
        public ColorRgba? Color;
        public string Name = "";
        /// <summary>The face's number among the solid's faces, in the order the file lists them.</summary>
        public int Index;
        /// <summary>The file's number of the shell the face is in, and whether the file gives that shell as open.</summary>
        public long Shell;
        public bool InOpenShell;
    }

    private readonly Dictionary<long, V> _vertices = new();
    private readonly Dictionary<long, E> _edges = new();
    private readonly List<F> _faces = new();

    /// <summary>Only these of the solid's faces are read, when given (one skin of a solid that is several bodies).</summary>
    private readonly IReadOnlySet<int>? _only;
    /// <summary>Faces of no width that were taken out, each with a face that was beside it: it goes with that face's skin.</summary>
    private readonly List<(int Index, F Beside)> _slivers = new();

    /// <summary>
    /// Which of the file's faces make each skin, from the skins as sets of places in <see cref="_faces"/>. (A face
    /// of no width that was taken out goes with the faces that now meet in its place: read again by itself, the
    /// skin is whole only with it.)
    /// </summary>
    private List<IReadOnlySet<int>> AsRead(IEnumerable<IEnumerable<int>> skins)
    {
        var sets = new List<HashSet<int>>();
        var skinOf = new Dictionary<F, HashSet<int>>(ReferenceEqualityComparer.Instance);
        foreach (var skin in skins)
        {
            var set = new HashSet<int>();
            foreach (int i in skin) { set.Add(_faces[i].Index); skinOf[_faces[i]] = set; }
            sets.Add(set);
        }
        foreach (var (index, beside) in _slivers) if (skinOf.TryGetValue(beside, out var set)) set.Add(index);
        return sets.OrderBy(set => set.Min()).ToList<IReadOnlySet<int>>();
    }

    /// <summary>
    /// Whether what is read is the whole of what the file means as one thing (the whole solid, or all the closed
    /// shells of a surface model), to be looked at for being several bodies, or one skin already told apart.
    /// </summary>
    private readonly bool _whole;

    public StepSolid(BrepKernel kernel, SolidSource source, IReadOnlySet<int>? only = null, bool? whole = null, double limit = Strict)
    {
        _kernel = kernel; _src = source; _f = source.File; _g = source.Geometry; _mm = source.ToMm; _only = only;
        _whole = whole ?? only == null;
        _limit = limit;
    }

    /// <summary>The widest gap between an edge and its faces this reading keeps (see StepHeal.cs, Loose).</summary>
    private readonly double _limit;

    /// <summary>
    /// The solid, built and checked, with its display mesh. Throws a <see cref="KernelException"/> saying why when it
    /// cannot be built.
    /// </summary>
    public (BrepShape Shape, ShapeMesh Mesh) Build()
    {
        ReadTopology();
        Measure();
        JoinCorners();
        foreach (var e in _edges.Values) Anchor(e);
        SetReach();
        Remeasure();
        DropEmptyEdges();
        Sew();
        HealCorners();
        HealEdges();
        DropSlivers();
        DivideAtCorners();
        DropSpurs();

        // Each face's boundaries in its (u, v) plane; then the faces themselves. (All the boundaries first: adding
        // a seam to one face can divide an edge, and the neighbouring face's boundary has to be divided with it.)
        foreach (var f in _faces) _chains[f] = ChainsOf(f);
        var made = new List<Face>();
        foreach (var f in _faces) _bounds[f] = Bound(f);
        foreach (var f in _faces) IntoRange(f);
        foreach (var f in _faces) FoldCheck(f);
        foreach (var f in _faces)
        {
            // (Expand: an edge divided for a later face's seam is divided in this face's boundary too.)
            made.Add(Face.Make(f.S, f.Sense, _bounds[f].Select(l => new Loop(Expand(l).Select(CoedgeOf)))));
            FaceLooks.Add((f.Color, f.Name));
        }
        made = FacingOut(made);

        // Closed, every edge on both its faces, the faces agreeing about the outside: the kernel's own check. Whether
        // the outside they agree on is the right one is read off the display mesh, which is wanted anyway: its volume
        // has the solid's sign. (Measuring the exact solid for that takes far longer on a body with many curved edges.)
        var shape = new BrepShape(_kernel, new[] { new Solid(made) });
        if (Validity.Check(shape, measure: false) is { } problem) throw Declined("the solid its faces make is not a valid one (" + problem.TrimEnd('.') + ")");
        var mesh = Tessellator.Run(shape, _src.Options);
        // More skins than one are a body with hollows in it only if one of them has all the others inside it and
        // they face into it. Anything else is bodies written as one solid (an assembly exported as a single solid,
        // every part after the first called a hollow in the first), and each skin is read again by itself.
        if (_whole && StepBrepWriter.Skins(shape.Solids[0]) is { Count: > 1 } skins && !Hollowed(mesh, skins)) throw new SeveralBodies(AsRead(skins), touching: false);
        double volume = mesh.Volume();
        // A skin that closes on next to nothing is a mistake somewhere, not a solid (a face laid out as a sliver, say).
        if (!(Math.Abs(volume) > 1e-10 * _size * _size * _size)) throw Declined("the solid its faces make encloses no volume");
        if (volume < 0)
        {
            // Inside out as a whole. (With hollow spaces inside, which skin is the outer one is the file's to say.)
            if (StepBrepWriter.Skins(shape.Solids[0]).Count != 1) throw Declined("the solid its faces make is inside out");
            shape = new BrepShape(_kernel, new[] { new Solid(made.Select(f => new Face(f.Surface, !f.Sense, f.Loops))) });
            mesh = Tessellator.Run(shape, _src.Options);
            // (One skin of several written as one solid: every body after the first is written as a hollow, inside
            // out, and turning it is no repair of the file's solid.)
            if (_whole) Repaired("solids turned right side out");
        }
        return (shape, mesh);
    }

    /// <summary>
    /// The bodies that the skins of one "solid" make, each skin having been built by itself as a solid. A skin that
    /// lies inside another is a hollow in that one and no body (a tank among the parts of a truck keeps its inside),
    /// and one inside such a hollow is a body again (something loose in the tank): which is which goes by how many
    /// skins each lies inside, as it does for nested outlines on paper. What the file itself says of them, outer
    /// shell or hollow, is not asked: a file that writes an assembly as one solid calls every part after the first a
    /// hollow.
    /// </summary>
    /// <param name="surfaces">
    /// The skins are the closed shells of a surface model, of which the file says nothing but that they are
    /// surfaces. There every closed shell is a body of its own, wherever it lies: one inside another is a part
    /// inside it (a chip inside a module's case), not a hollow in it. The author's ruling (2026-12-17), where until then a
    /// shell lying free inside another was its hollow and only one touching it from inside was a body set into it.
    /// The cost: a part with a sealed cavity written as a surface model comes in filled, with a second body where
    /// the cavity is; nothing in such a file tells the two apart. Of a solid's skins that is not said: the file
    /// says they are one solid, so a skin inside another stays its hollow.
    /// </param>
    /// <param name="setIn">How many skins of a surface model lie inside another and were read as bodies of their own.</param>
    internal static List<(BrepShape Shape, ShapeMesh Mesh, List<(ColorRgba? Color, string Name)> Looks)> Nested(
        BrepKernel kernel, IReadOnlyList<(BrepShape Shape, ShapeMesh Mesh, List<(ColorRgba? Color, string Name)> Looks)> skins, TessellationOptions options,
        bool surfaces, out int setIn)
    {
        setIn = 0;
        int n = skins.Count;
        var around = Around(skins.Select(s => s.Mesh).ToList());
        // A surface model's closed shells: each a body of its own (see the remarks on `surfaces`).
        if (surfaces)
        {
            setIn = around.Count(a => a.Count > 0);
            return skins.ToList();
        }
        var bodies = new List<(BrepShape, ShapeMesh, List<(ColorRgba? Color, string Name)>)>();
        for (int i = 0; i < n; i++)
        {
            if (around[i].Count % 2 != 0) continue;
            // Its hollows: the skins just inside it (inside it, and inside one skin more than it is).
            var hollows = Enumerable.Range(0, n).Where(j => around[j].Count == around[i].Count + 1 && around[j].Contains(i)).ToList();
            if (hollows.Count == 0) { bodies.Add(skins[i]); continue; }
            // (Built as a solid, a hollow's faces look out of it: as a hollow they look into it.)
            List<Face> With(IEnumerable<int> these) => skins[i].Shape.Solids[0].Faces.Concat(these.SelectMany(j => skins[j].Shape.Solids[0].Faces.Select(f => new Face(f.Surface, !f.Sense, f.Loops)))).ToList();
            // A skin that touches the one it lies in is no hollow of it: the two together are no solid's skin (a
            // hollow open to the outside through a wall of no thickness), though the kernel's check of a solid sees
            // that only where the two share a corner. So: no hollow comes nearer its skin than the file is accurate.
            double near = 1e-7 * skins[i].Mesh.Bounds().Diagonal;
            bool touching = hollows.Any(j => Touch(skins[j].Mesh, skins[i].Mesh, near));
            var shape = new BrepShape(kernel, new[] { new Solid(With(hollows)) });
            string? problem = touching ? "a skin that lies in another touches it" : Validity.Check(shape, measure: false)?.TrimEnd('.');
            if (problem != null) throw Declined("one of the bodies written as one solid is not a valid solid with its hollows (" + problem + ")");
            var looks = skins[i].Looks.ToList();
            foreach (int j in hollows) looks.AddRange(skins[j].Looks);
            bodies.Add((shape, Tessellator.Run(shape, options), looks));
        }
        return bodies;
    }

    /// <summary>
    /// Whether two meshes come within a distance of each other somewhere: a corner of either within it of a triangle
    /// of the other. (Enough for skins with flat faces lying against each other, and for anything that shares a
    /// corner or has a corner on the other's face. Two curved skins that touch between their corners are not seen.)
    /// </summary>
    private static bool Touch(ShapeMesh a, ShapeMesh b, double within)
    {
        static bool Near(ShapeMesh points, ShapeMesh triangles, double within)
        {
            var box = triangles.Bounds();
            foreach (var p in points.Positions)
            {
                if (p.X < box.Min.X - within || p.Y < box.Min.Y - within || p.Z < box.Min.Z - within || p.X > box.Max.X + within || p.Y > box.Max.Y + within || p.Z > box.Max.Z + within) continue;
                for (int t = 0; t < triangles.TriangleCount; t++)
                {
                    var (u, v, w) = triangles.Triangle(t);
                    if (Vec3d.Distance(p, Nearest(p, u, v, w)) <= within) return true;
                }
            }
            return false;
        }
        return Near(a, b, within) || Near(b, a, within);
    }

    /// <summary>The point of a triangle nearest to a point (Ericson's way: by which corner, side or the inside it is over).</summary>
    private static Vec3d Nearest(Vec3d p, Vec3d a, Vec3d b, Vec3d c)
    {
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
        if (va <= 0 && d4 - d3 >= 0 && d5 - d6 >= 0) return b + (c - b) * ((d4 - d3) / (d4 - d3 + d5 - d6));
        double sum = va + vb + vc;
        if (!(sum > 0)) return a;   // (a triangle of no area)
        return a + ab * (vb / sum) + ac * (vc / sum);
    }

    /// <summary>For each of some closed meshes, which of the others it lies inside.</summary>
    private static List<int>[] Around(IReadOnlyList<ShapeMesh> meshes)
    {
        int n = meshes.Count;
        var boxes = meshes.Select(m => m.Bounds()).ToArray();
        var around = new List<int>[n];
        for (int j = 0; j < n; j++)
        {
            around[j] = new List<int>();
            for (int i = 0; i < n; i++)
            {
                if (i == j) continue;
                // (Only one whose box holds this one's box can hold it.)
                double slack = 1e-6 * boxes[i].Diagonal;
                var (a, b) = (boxes[i], boxes[j]);
                if (b.Min.X < a.Min.X - slack || b.Min.Y < a.Min.Y - slack || b.Min.Z < a.Min.Z - slack || b.Max.X > a.Max.X + slack || b.Max.Y > a.Max.Y + slack || b.Max.Z > a.Max.Z + slack) continue;
                if (Within(meshes[j], meshes[i])) around[j].Add(i);
            }
        }
        return around;
    }

    /// <summary>
    /// Whether a solid's skins are one body's: one skin facing outward with every other inside it and nothing
    /// between, facing into it. Asked of the solid's display mesh, taken apart by skin (each skin the given faces).
    /// </summary>
    private static bool Hollowed(ShapeMesh mesh, List<List<int>> skins)
    {
        var skinOf = new int[mesh.Faces.Count];
        for (int k = 0; k < skins.Count; k++) foreach (int face in skins[k]) if (face < skinOf.Length) skinOf[face] = k;
        var parts = skins.Select(_ => new ShapeMesh()).ToList();
        for (int t = 0; t < mesh.TriangleCount; t++)
        {
            int face = mesh.TriangleFace[t];
            if (face < 0 || face >= skinOf.Length) return false;
            var part = parts[skinOf[face]];
            var (a, b, c) = mesh.Triangle(t);
            int at = part.Positions.Count;
            part.Positions.Add(a); part.Positions.Add(b); part.Positions.Add(c);
            part.AddTriangle(at, at + 1, at + 2);
        }
        var around = Around(parts);
        int outer = Array.FindIndex(around, a => a.Count == 0);
        if (outer < 0 || !(parts[outer].Volume() > 0)) return false;
        for (int k = 0; k < parts.Count; k++)
            if (k != outer && !(around[k].Count == 1 && around[k][0] == outer && parts[k].Volume() < 0)) return false;
        return true;
    }

    /// <summary>
    /// Whether one closed mesh lies inside another: asked at some of its points, each by how far the other mesh
    /// wraps round it (all the way round a point inside, not at all round one outside; a point where the two touch is
    /// half wrapped and says nothing). Most of the points that say something decide.
    /// </summary>
    private static bool Within(ShapeMesh inner, ShapeMesh outer)
    {
        int inside = 0, outside = 0, step = Math.Max(1, inner.Positions.Count / 24);
        for (int k = step / 2; k < inner.Positions.Count; k += step)
        {
            var p = inner.Positions[k];
            // The angle each triangle fills as seen from the point (Van Oosterom and Strackee's formula), summed.
            double total = 0;
            for (int t = 0; t < outer.TriangleCount; t++)
            {
                var (a, b, c) = outer.Triangle(t);
                a -= p; b -= p; c -= p;
                double la = a.Length, lb = b.Length, lc = c.Length;
                total += 2 * Math.Atan2(Vec3d.Dot(a, Vec3d.Cross(b, c)), la * lb * lc + Vec3d.Dot(a, b) * lc + Vec3d.Dot(b, c) * la + Vec3d.Dot(c, a) * lb);
            }
            double turns = Math.Abs(total) / (4 * Math.PI);
            if (turns > 0.75) inside++; else if (turns < 0.25) outside++;
        }
        return inside > outside;
    }


    // ------------------------------------------------------------------------------------------------ reading

    /// <summary>Reads shells, faces, loops, edges and corners into the changeable form above.</summary>
    private void ReadTopology()
    {
        var solid = _src.Solid;
        if (solid.IsAny("FACETED_BREP", "FACETED_BREP_WITH_VOIDS")) throw Declined("it is a faceted solid (flat polygons without surfaces)");
        int count = 0;
        foreach (var (shell, flip) in SolidTessellator.GetShells(_f, solid))
        {
            if (!shell.IsAny("CLOSED_SHELL", "OPEN_SHELL")) throw Declined($"it has a shell of a kind that is not read ({shell.Type})");
            foreach (var fv in shell.Arg(1).AsList())
            {
                int index = count++;
                if (_only != null && !_only.Contains(index)) continue;
                ReadFace(fv, flip);
                _faces[^1].Index = index; _faces[^1].Shell = shell.Id; _faces[^1].InOpenShell = shell.Is("OPEN_SHELL");
            }
        }
        if (_faces.Count == 0) throw Declined("it has no faces");
    }

    /// <summary>ADVANCED_FACE / FACE_SURFACE(name, bounds, surface, same_sense), through any ORIENTED_FACE wrappers.</summary>
    private void ReadFace(StepValue faceRef, bool flip)
    {
        var e = _f.Get(faceRef);
        for (int guard = 0; e != null && e.Is("ORIENTED_FACE") && guard < 4; guard++)
        {
            if (!e.Arg(3).AsBool(true)) flip = !flip;
            e = _f.Get(e.Arg(2));
        }
        if (e == null) throw Declined("one of its faces is missing from the file");
        if (e.IsComplex || !e.IsAny("ADVANCED_FACE", "FACE_SURFACE")) throw Declined("one of its faces has no surface");
        var given = _g.GetSurface(e.Arg(2));
        var surface = SurfaceOf(given, out bool turned) ?? throw Declined(given is TarazedCad.Step.Geometry.BSplineSurface
            ? "one of its faces lies on a spline surface that closes on itself both ways round"
            : given is TarazedCad.Step.Geometry.OffsetSurface && _offsetWhy != null ? "one of its faces lies on " + _offsetWhy
            : $"one of its faces lies on a kind of surface this kernel does not have ({_f.Get(e.Arg(2))?.Type ?? "none"})");
        // same: the face's own normal (the one its loops run counter-clockwise about) is our surface's normal.
        // Wrappers that turn the face over change which side is outside, not which way the loops are written.
        bool same = e.Arg(3).AsBool(true) != turned;
        var face = new F { S = surface, Sense = same != flip, Name = e.Name, Color = _src.ColorOf(e.Id) ?? (e.Id != faceRef.RefId ? _src.ColorOf(faceRef.RefId) : null) };
        foreach (var bv in e.Arg(1).AsList())
        {
            var bound = _f.Get(bv);
            if (bound == null || !bound.IsAny("FACE_BOUND", "FACE_OUTER_BOUND")) continue;
            if (ReadLoop(bound) is not { } loop) continue;
            // This kernel stores loops as they run about the surface's own normal.
            if (!same) loop.Items = Backwards(loop.Items);
            face.Loops.Add(loop);
        }
        _faces.Add(face);
    }

    private static List<(E Edge, bool Fwd)> Backwards(List<(E Edge, bool Fwd)> items) =>
        Enumerable.Reverse(items).Select(i => (i.Edge, !i.Fwd)).ToList();

    /// <summary>FACE_BOUND(name, loop, orientation) round an EDGE_LOOP of ORIENTED_EDGEs, or a VERTEX_LOOP.</summary>
    private L? ReadLoop(StepEntity bound)
    {
        var le = _f.Get(bound.Arg(1));
        if (le == null) return null;
        if (le.Is("VERTEX_LOOP")) return new L { Point = VertexOf(le.Arg(1)) };
        if (le.Is("POLY_LOOP")) throw Declined("it is a faceted solid (flat polygons without surfaces)");
        if (!le.Is("EDGE_LOOP")) return null;
        var loop = new L();
        foreach (var ov in le.Arg(1).AsList())
        {
            var oe = _f.Get(ov);
            bool fwd = true;
            for (int guard = 0; oe != null && oe.Is("ORIENTED_EDGE") && guard < 6; guard++)
            {
                if (!oe.Arg(4).AsBool(true)) fwd = !fwd;
                oe = _f.Get(oe.Arg(3));
            }
            if (oe == null || !oe.Is("EDGE_CURVE")) throw Declined("one of its edges is of a kind that is not read");
            loop.Items.Add((EdgeOf(oe), fwd));
        }
        if (loop.Items.Count == 0) return null;
        if (!bound.Arg(2).AsBool(true)) loop.Items = Backwards(loop.Items);
        return loop;
    }

    /// <summary>EDGE_CURVE(name, start, end, curve, same_sense): made once and shared by the faces that use it.</summary>
    private E EdgeOf(StepEntity oe)
    {
        if (_edges.TryGetValue(oe.Id, out var e)) return e;
        V start = VertexOf(oe.Arg(1)), end = VertexOf(oe.Arg(2));
        var curve = CurveOf(_g.GetCurve(oe.Arg(3)), start.P, end.P, out bool reversed);
        // same_sense false (or a curve the file reverses): the edge runs against its curve, from end to start. Here
        // an edge always runs along its curve, so its corners are swapped and every use of it turned.
        bool against = oe.Arg(4).AsBool(true) == reversed;
        e = new E { Curve = curve, A = against ? end : start, B = against ? start : end, Turned = against };
        return _edges[oe.Id] = e;
    }

    private V VertexOf(StepValue v)
    {
        if (_vertices.TryGetValue(v.RefId, out var known)) return known;
        if (!_g.TryPoint(v, out var p)) throw Declined("one of its corners has no point");
        return _vertices[v.RefId] = new V { P = p * _mm };
    }

    /// <summary>The solid's size, from its corners and the reach of its curved edges; and the tolerances that follow from it.</summary>
    private void Measure()
    {
        var box = Box3d.Empty;
        foreach (var v in _vertices.Values) box.Add(v.P);
        foreach (var e in _edges.Values)
            if (e.Curve is Ellipse3 c)
            {
                // (A circle reaches beyond its corners: a full one has only one.)
                double r = Math.Max(c.A.Length, c.B.Length);
                box.Add(c.O + new Vec3d(r, r, r)); box.Add(c.O - new Vec3d(r, r, r));
            }
        foreach (var f in _faces.Where(f => f.Loops.All(l => l.Items.Count == 0)))
        {
            // A face without edges is a whole ball or ring.
            double r = f.S switch { SphereSurface s => s.A.Length, TorusSurface t => t.R + t.Rt, _ => 0 };
            Vec3d o = f.S switch { SphereSurface s => s.O, TorusSurface t => t.O, _ => Vec3d.Zero };
            if (r > 0) { box.Add(o + new Vec3d(r, r, r)); box.Add(o - new Vec3d(r, r, r)); }
        }
        _size = box.IsEmpty ? 1 : Math.Max(1, box.Diagonal);
        _tol = 1e-7 * _size;
    }

    /// <summary>
    /// The solid's size again, once its edges have their stretches of their curves: from the corners and points
    /// along every edge. (A whole circle's box round every arc, as taken at first, can be several times too large,
    /// and the tolerance with it: the finished solid is checked to the tolerance of its true size.)
    /// </summary>
    private void Remeasure()
    {
        var box = Box3d.Empty;
        foreach (var v in _vertices.Values) box.Add(v.Root.P);
        foreach (var e in _edges.Values)
        {
            if (e.Guide == null && !(e.T1 > e.T0)) continue;
            for (int k = 1; k < 8; k++) box.Add(e.At(k / 8.0));
        }
        if (_faces.Any(f => f.Loops.All(l => l.Items.Count == 0)) || box.IsEmpty) return;   // a whole ball or ring: as measured
        double size = Math.Max(1, box.Diagonal);
        if (size < _size) { _size = size; _tol = 1e-7 * _size; }
    }

    /// <summary>
    /// Faces of no width are taken out: a face whose whole boundary is two edges between the same two corners, lying
    /// in the same place (to within what is allowed a loose edge). The file's program had a step or a strip there
    /// narrower than its own tolerance and drew both its long sides as one line. The two edges become one, and the
    /// faces that were on either side of the strip now meet in it.
    /// </summary>
    private void DropSlivers()
    {
        int dropped = 0;
        for (int i = _faces.Count - 1; i >= 0; i--)
        {
            var f = _faces[i];
            if (f.Loops.Count != 1 || f.Loops[0].Items.Count != 2) continue;
            var (a, aFwd) = f.Loops[0].Items[0]; var (b, bFwd) = f.Loops[0].Items[1];
            if (ReferenceEquals(a, b) || a.Guide != null || b.Guide != null || a.Curve == null || b.Curve == null) continue;
            // Round the loop the second runs back along the first: the same way as the first when their flags differ.
            bool same = aFwd != bFwd;
            if (!(same ? ReferenceEquals(a.A, b.A) && ReferenceEquals(a.B, b.B) : ReferenceEquals(a.A, b.B) && ReferenceEquals(a.B, b.A))) continue;
            double apart = 0;
            for (int k = 1; k < 8; k++) apart = Math.Max(apart, Vec3d.Distance(a.At(k / 8.0), b.At(same ? k / 8.0 : 1 - k / 8.0)));
            if (apart > Loose) continue;
            // Each of the two is used once more, by the face on its other side. The second's use becomes a use of the first.
            _faces.RemoveAt(i);
            foreach (var other in _faces)
                foreach (var l in other.Loops)
                    for (int k = 0; k < l.Items.Count; k++)
                        if (ReferenceEquals(l.Items[k].Edge, b)) l.Items[k] = (a, l.Items[k].Fwd == same);
            if (_faces.FirstOrDefault(other => other.Loops.Any(l => l.Items.Any(item => ReferenceEquals(item.Edge, a)))) is { } beside) _slivers.Add((f.Index, beside));
            foreach (var id in _edges.Where(kv => ReferenceEquals(kv.Value, b)).Select(kv => kv.Key).ToList()) _edges.Remove(id);
            // The one edge left lies between two faces it was not measured against as a pair: as loose as the two
            // were, and as they were apart.
            if (a.Slack > 0 || b.Slack > 0 || apart > 0.3 * _tol)
            {
                if (a.Slack == 0) LooseEdges++;
                a.Slack = Math.Max(a.Slack, b.Slack + 1.25 * apart + 0.3 * _tol);
                WidestGap = Math.Max(WidestGap, apart);
            }
            dropped++;
        }
        Repaired("faces of no width taken out", dropped);
    }

    /// <summary>
    /// A boundary that runs out along one edge and straight back along another in the same place is shortened
    /// by the two, and the two edges become one. (The same thing as a face of no width, where the face is not
    /// written as one of its own: a rib that ends on the edge of a wall is given with the last stretch of the
    /// wall's edge and the rib's own edge beside it as two edges of the wall's face, there and back. Each of the
    /// two has a face on its other side; those two faces meet there, in one edge.) Likewise a boundary that runs
    /// out and back along the very same edge, which then has no face left and goes.
    /// </summary>
    private void DropSpurs()
    {
        int dropped = 0;
        for (bool again = true; again;)
        {
            again = false;
            foreach (var f in _faces)
            {
                // (Not on a surface that closes on itself: there a boundary that runs along an edge and straight
                // back is how a seam is written, the two uses a turn apart on the surface. A whole ball is nothing
                // else: its seam from pole to pole, there and back.)
                if (PeriodU(f.S) > 0 || PeriodV(f.S) > 0) continue;
                // (Nor along the line where a free-form surface's two ends meet, which is a seam as well, whether
                // or not the surface counts as closed: a cap written as one piece that comes round to itself.)
                bool Seam(E e)
                {
                    if (f.S is not FreeSurface free) return false;
                    var p = e.At(0.5);
                    var uv = free.Inverse(p, new Vec2d(double.NaN, double.NaN));
                    Vec3d u0 = free.At(free.UFirst, uv.Y), u1 = free.At(free.ULast, uv.Y), v0 = free.At(uv.X, free.VFirst), v1 = free.At(uv.X, free.VLast);
                    return (Vec3d.Distance(u0, u1) <= Loose && Vec3d.Distance(p, u0) <= Loose) || (Vec3d.Distance(v0, v1) <= Loose && Vec3d.Distance(p, v0) <= Loose);
                }
                foreach (var l in f.Loops)
                {
                    int n = l.Items.Count;
                    for (int i = 0; n >= 2 && i < n && !again; i++)
                    {
                        int j = (i + 1) % n;
                        var (a, aFwd) = l.Items[i]; var (b, bFwd) = l.Items[j];
                        if (ReferenceEquals(a, b))
                        {
                            // Out and back along one edge.
                            if (aFwd == bFwd || n == 2 && ReferenceEquals(a.A, a.B) || a.Curve == null || a.Guide != null || Seam(a)) continue;
                            if (j > i) { l.Items.RemoveAt(j); l.Items.RemoveAt(i); } else { l.Items.RemoveAt(i); l.Items.RemoveAt(j); }
                            foreach (var id in _edges.Where(kv => ReferenceEquals(kv.Value, a)).Select(kv => kv.Key).ToList()) _edges.Remove(id);
                            dropped++; again = true;
                            break;
                        }
                        if (a.Guide != null || b.Guide != null || a.Curve == null || b.Curve == null) continue;
                        // Round the loop the second runs back along the first: the same way as the first when their flags differ.
                        bool same = aFwd != bFwd;
                        if (!(same ? ReferenceEquals(a.A, b.A) && ReferenceEquals(a.B, b.B) : ReferenceEquals(a.A, b.B) && ReferenceEquals(a.B, b.A))) continue;
                        if (ReferenceEquals(a.A, a.B)) continue;       // two whole rings one in the other are a face, not a spur
                        double apart = 0;
                        for (int k = 1; k < 8; k++) apart = Math.Max(apart, Vec3d.Distance(a.At(k / 8.0), b.At(same ? k / 8.0 : 1 - k / 8.0)));
                        if (apart > Loose || Seam(a)) continue;
                        if (j > i) { l.Items.RemoveAt(j); l.Items.RemoveAt(i); } else { l.Items.RemoveAt(i); l.Items.RemoveAt(j); }
                        // Each of the two is used once more, by the face on its other side. The second's use becomes a use of the first.
                        foreach (var other in _faces)
                            foreach (var ol in other.Loops)
                                for (int k = 0; k < ol.Items.Count; k++)
                                    if (ReferenceEquals(ol.Items[k].Edge, b)) ol.Items[k] = (a, ol.Items[k].Fwd == same);
                        foreach (var id in _edges.Where(kv => ReferenceEquals(kv.Value, b)).Select(kv => kv.Key).ToList()) _edges.Remove(id);
                        if (a.Slack > 0 || b.Slack > 0 || apart > 0.3 * _tol)
                        {
                            if (a.Slack == 0) LooseEdges++;
                            a.Slack = Math.Max(a.Slack, b.Slack + 1.25 * apart + 0.3 * _tol);
                            WidestGap = Math.Max(WidestGap, apart);
                        }
                        dropped++; again = true;
                    }
                    if (again) break;
                }
                if (again) break;
            }
            if (!again) continue;
            foreach (var f in _faces) f.Loops.RemoveAll(l => l.Point == null && l.Items.Count == 0);
            _faces.RemoveAll(f => f.Loops.Count == 0);
        }
        Repaired("boundaries shortened by a run out and back", dropped);
    }

    // ------------------------------------------------------------------------------------------------ joining up

    /// <summary>Corners at the same place become one corner (files that write a corner once per face).</summary>
    private void JoinCorners()
    {
        // Corners sorted into boxes a little larger than the joining distance: two corners that close are in the
        // same box or in neighbouring ones.
        double cell = 4 * Near;
        var boxes = new Dictionary<(long, long, long), List<V>>();
        int joined = 0;
        foreach (var v in _vertices.Values)
        {
            long x = (long)Math.Floor(v.P.X / cell), y = (long)Math.Floor(v.P.Y / cell), z = (long)Math.Floor(v.P.Z / cell);
            V? same = null;
            for (long i = x - 1; i <= x + 1 && same == null; i++)
                for (long j = y - 1; j <= y + 1 && same == null; j++)
                    for (long k = z - 1; k <= z + 1 && same == null; k++)
                        if (boxes.TryGetValue((i, j, k), out var there))
                            same = there.FirstOrDefault(o => Vec3d.Distance(o.P, v.P) <= Near);
            if (same != null) { v.Into = same; joined++; continue; }
            if (!boxes.TryGetValue((x, y, z), out var list)) boxes[(x, y, z)] = list = new List<V>();
            list.Add(v);
        }
        if (joined == 0) return;
        Repaired("corners written twice joined", joined);
        foreach (var e in _edges.Values) { e.A = e.A.Root; e.B = e.B.Root; }
        foreach (var f in _faces)
            foreach (var l in f.Loops)
                if (l.Point != null) l.Point = l.Point.Root;
    }

    /// <summary>
    /// The edge's stretch of its curve: the parameters of its two corners, increasing from A to B. A straight or
    /// open edge that would run backwards is turned round (the file's flag was wrong: the corners say which way).
    /// </summary>
    private void Anchor(E e)
    {
        bool closed = ReferenceEquals(e.A, e.B);
        void TurnRound() { (e.A, e.B) = (e.B, e.A); (e.T0, e.T1) = (e.T1, e.T0); e.Turned = !e.Turned; }
        switch (e.Curve)
        {
            case null:
                // No curve to go by: a straight run between the corners, to be drawn properly from the faces.
                { Vec3d a = e.A.P, b = e.B.P; e.Guide = s => Vec3d.Lerp(a, b, s); _noCurve.Add(e); }
                break;
            case Line3 line:
                e.T0 = line.ParamOf(e.A.P, double.NaN); e.T1 = line.ParamOf(e.B.P, double.NaN);
                if (e.T1 < e.T0) TurnRound();
                break;
            case Ellipse3 round:
                // Round a circle or ellipse the edge runs the curve's own way from A to B; all the way round when
                // it comes back to the corner it started from.
                e.T0 = round.ParamOf(e.A.P, double.NaN);
                e.T1 = closed ? e.T0 + MathX.TwoPi : round.ParamOf(e.B.P, e.T0);
                while (e.T1 <= e.T0 + 1e-12) e.T1 += MathX.TwoPi;
                while (e.T1 > e.T0 + MathX.TwoPi + 1e-12) e.T1 -= MathX.TwoPi;
                break;
            case BSpline3 spline:
            {
                Vec3d first = spline.At(spline.First), last = spline.At(spline.Last);
                // ring: the spline itself is a closed curve, joined where it starts and ends.
                bool ring = Vec3d.Distance(first, last) <= Near;
                double ta = spline.ParamOf(e.A.P, double.NaN), tb = spline.ParamOf(e.B.P, double.NaN), span = spline.Last - spline.First;
                // (A corner at the join is at the curve's start or its end, whichever suits the edge.)
                if (ring && Vec3d.Distance(e.A.P, first) <= Near) ta = spline.First;
                if (ring && Vec3d.Distance(e.B.P, first) <= Near) tb = spline.Last;
                if (closed && !ring) { e.T0 = e.T1 = ta; break; }      // dropped as an edge of no length
                if (ring && (closed ? ta != spline.First : tb < ta))
                {
                    // The edge runs across the spline's join. It is followed round the join and drawn again.
                    double from = ta, length = closed ? span : tb + span - ta, lo = spline.First;
                    e.Guide = s => { double t = from + length * s; return spline.At(t > lo + span ? t - span : t); };
                    e.Curve = null;
                    break;
                }
                e.T0 = ta; e.T1 = tb;
                if (e.T1 < e.T0) TurnRound();
                break;
            }
        }
    }

    /// <summary>Edges of no length (both ends at one corner, without going round anything) are taken out of the loops.</summary>
    private void DropEmptyEdges()
    {
        bool Empty(E e) => e.Guide == null ? !(e.T1 > e.T0 + 1e-12 * (1 + Math.Abs(e.T0)))
            : ReferenceEquals(e.A, e.B) && Vec3d.Distance(e.At(0.5), e.A.P) <= Near;
        var empty = _edges.Values.Where(Empty).ToHashSet();
        if (empty.Count == 0) return;
        Repaired("edges of no length removed", empty.Count);
        foreach (var f in _faces)
        {
            foreach (var l in f.Loops) l.Items.RemoveAll(i => empty.Contains(i.Edge));
            f.Loops.RemoveAll(l => l.Point == null && l.Items.Count == 0);
        }
        foreach (var id in _edges.Where(kv => empty.Contains(kv.Value)).Select(kv => kv.Key).ToList()) _edges.Remove(id);
    }

    /// <summary>
    /// Turns every use of an edge the way the edge now runs, counts the uses, and makes one edge of two that lie in
    /// the same place and are each used by one face only (a skin whose faces were written without sharing edges).
    /// </summary>
    private void Sew()
    {
        foreach (var f in _faces)
            foreach (var l in f.Loops)
                for (int i = 0; i < l.Items.Count; i++)
                {
                    var (e, fwd) = l.Items[i];
                    l.Items[i] = (e, fwd != e.Turned);
                    e.Uses++;
                }

        // Lone edges between the same two corners, with the same middle, are one edge.
        var lone = _edges.Values.Where(e => e.Uses == 1).ToList();
        var into = new Dictionary<E, (E Edge, bool Opposite)>(ReferenceEqualityComparer.Instance);
        var taken = new HashSet<E>(ReferenceEqualityComparer.Instance);
        foreach (var group in lone.GroupBy(e => (Low: Math.Min(Id(e.A), Id(e.B)), High: Math.Max(Id(e.A), Id(e.B)))))
        {
            var list = group.ToList();
            for (int i = 0; i < list.Count; i++)
            {
                if (taken.Contains(list[i])) continue;
                for (int j = i + 1; j < list.Count; j++)
                {
                    if (taken.Contains(list[j])) continue;
                    E a = list[i], b = list[j];
                    if (Vec3d.Distance(a.At(0.5), b.At(0.5)) > Near) continue;
                    // The same way round, or opposite? By where each is a quarter of the way along.
                    bool opposite = Vec3d.Distance(a.At(0.25), b.At(0.75)) < Vec3d.Distance(a.At(0.25), b.At(0.25));
                    if (Vec3d.Distance(a.At(0.25), b.At(opposite ? 0.75 : 0.25)) > Near) continue;
                    into[b] = (a, opposite); taken.Add(a); taken.Add(b); a.Uses = 2;
                    break;
                }
            }
        }
        if (into.Count > 0)
        {
            Repaired("edges written twice made one", into.Count);
            foreach (var f in _faces)
                foreach (var l in f.Loops)
                    for (int i = 0; i < l.Items.Count; i++)
                        if (into.TryGetValue(l.Items[i].Edge, out var to)) l.Items[i] = (to.Edge, l.Items[i].Fwd != to.Opposite);
            foreach (var id in _edges.Where(kv => into.ContainsKey(kv.Value)).Select(kv => kv.Key).ToList()) _edges.Remove(id);
        }

        // (A surface model whose skin is open is what the file says it is: a sheet, which this kernel does not
        // model. One whose skin closes, as some programs write their solids, has been read as the solid it is.)
        if (_edges.Values.Any(e => e.Uses == 1))
        {
            // (Solids and sheets in one surface model: an electronic part with its label, say. A shell with an edge
            // that only one face has, which the file itself calls open, is a sheet; the shells that close are read
            // again without it. A shell the file calls closed that does not close is no sheet: something is wrong
            // with it or with this reading of it, and the model is declined whole as before.)
            if (_only == null && _src.Solid.Is("SHELL_BASED_SURFACE_MODEL"))
            {
                var open = new HashSet<long>();
                bool sheets = true;
                foreach (var f in _faces)
                    if (f.Loops.Any(l => l.Items.Any(i => i.Edge.Uses == 1))) { open.Add(f.Shell); sheets &= f.InOpenShell; }
                var closed = _faces.Where(f => !open.Contains(f.Shell)).Select(f => f.Index).ToHashSet();
                if (sheets && closed.Count > 0) throw new SheetsBeside(closed, open.OrderBy(id => id).ToList());
            }
            throw Declined(_src.Solid.Is("SHELL_BASED_SURFACE_MODEL") ? "it is a surface, not a solid (the file gives it as a shell that is open)"
                : "its skin is not closed (an edge belongs to one face only)");
        }
        Unpinch();
    }

    /// <summary>
    /// An edge that four faces meet in (or six, or eight) is given to each pair of them with material between
    /// them separately: one pair keeps it and every other pair gets a copy in the same place, so that each edge
    /// again has its two faces. That is what the solid is there: two parts of it that touch along a line with
    /// nothing joining them, or a wall that thins to nothing along a line. (A bore that touches the outside of
    /// its part: the file gives the line of touching once, as the bore's own seam and as an edge of the outside.)
    /// Which faces pair is seen looking along the edge: going round it, a face has its material on one side,
    /// and the next face round on that side has to have its own material towards the first.
    /// </summary>
    /// <remarks>
    /// An odd number of faces at an edge, or faces whose material does not pair off, is no solid's skin (a wall
    /// standing inside the body, a face written twice) and is declined as before.
    /// </remarks>
    private void Unpinch()
    {
        var pinched = _edges.Where(kv => kv.Value.Uses > 2).OrderByDescending(kv => kv.Key).Select(kv => kv.Value).ToList();
        if (pinched.Count == 0) return;
        KernelException No() => Declined("more than two of its faces meet in one edge");
        long made = Math.Min(0, _edges.Keys.Min());
        foreach (var e in pinched)
        {
            var uses = new List<(F Face, L Loop, int At)>();
            foreach (var f in _faces)
                foreach (var l in f.Loops)
                    for (int i = 0; i < l.Items.Count; i++)
                        if (ReferenceEquals(l.Items[i].Edge, e)) uses.Add((f, l, i));
            int n = uses.Count;
            if (n % 2 != 0) throw No();
            Vec3d here = e.At(0.5), along = e.At(0.5 + 1e-4) - e.At(0.5 - 1e-4);
            if (!(along.Length > 0)) throw No();
            along = along.Normalized();
            var e1 = Vec3d.Cross(along, Math.Abs(along.X) < 0.9 ? Vec3d.UnitX : Vec3d.UnitY).Normalized();
            var e2 = Vec3d.Cross(along, e1);
            var around = uses.Select((use, index) =>
            {
                var surface = use.Face.S;
                var uv = surface.Inverse(here, Blind(surface));
                var natural = surface.Normal(uv.X, uv.Y);
                // A loop runs with its face on its left, seen with the surface's own normal towards the eye.
                var into = Vec3d.Cross(natural, use.Loop.Items[use.At].Fwd ? along : -along);
                // The way the face leaves the edge is taken a little way into the face, not at the edge itself:
                // faces that touch along the edge leave it in the same direction and only part further in.
                var further = surface.Inverse(here + into * (0.01 * _size), uv);
                var probe = surface.At(further.X, further.Y) - here;
                probe -= along * Vec3d.Dot(probe, along);
                if (probe.Length > 1e-6 * _size) into = probe.Normalized();
                var solid = use.Face.Sense ? -natural : natural;
                return (Index: index, Angle: Math.Atan2(Vec3d.Dot(into, e2), Vec3d.Dot(into, e1)), Turn: Vec3d.Dot(Vec3d.Cross(into, solid), along) > 0 ? 1 : -1);
            }).OrderBy(x => x.Angle).ToList();
            for (int k = 0; k < n; k++)
                if (around[(k + around[k].Turn + n) % n].Turn != -around[k].Turn) throw No();
            // The pair the first face is in keeps the edge; every other pair gets a copy.
            var paired = new bool[n];
            bool keeps = true;
            for (int k = 0; k < n; k++)
            {
                if (paired[k]) continue;
                int other = (k + around[k].Turn + n) % n;
                paired[k] = paired[other] = true;
                if (keeps) { keeps = false; continue; }
                var copy = new E { Curve = e.Curve, T0 = e.T0, T1 = e.T1, A = e.A, B = e.B, Turned = e.Turned, Guide = e.Guide, Slack = e.Slack, Uses = 2 };
                if (_noCurve.Contains(e)) _noCurve.Add(copy);
                _edges[--made] = copy;
                foreach (int which in new[] { k, other })
                {
                    var (_, loop, at) = uses[around[which].Index];
                    loop.Items[at] = (copy, loop.Items[at].Fwd);
                }
            }
            e.Uses = 2;
        }
        Repaired("edges that more than two faces meet in given to each pair of faces", pinched.Count);
    }

    private readonly Dictionary<V, int> _ids = new(ReferenceEqualityComparer.Instance);
    private int Id(V v) => _ids.TryGetValue(v, out int id) ? id : _ids[v] = _ids.Count;

    // ------------------------------------------------------------------------------------------------ facing out

    /// <summary>
    /// The faces with their outsides agreeing. Seen from outside, every edge is run along once each way by its two
    /// faces; where the file's faces do not agree, faces are turned over to follow their neighbours. (Whether the
    /// whole is then inside out is seen afterwards, from its mesh.)
    /// </summary>
    private List<Face> FacingOut(List<Face> faces)
    {
        // Each real edge's two uses: (face, along) with along = the loop runs along the edge as seen from outside.
        Dictionary<Edge, List<(int Face, bool Along)>> Uses()
        {
            var uses = new Dictionary<Edge, List<(int, bool)>>(ReferenceEqualityComparer.Instance);
            for (int i = 0; i < faces.Count; i++)
                foreach (var l in faces[i].Loops)
                    foreach (var c in l.Coedges)
                    {
                        if (c.Edge.IsDegenerate) continue;
                        if (!uses.TryGetValue(c.Edge, out var list)) uses[c.Edge] = list = new List<(int, bool)>();
                        list.Add((i, c.Forward == faces[i].Sense));
                    }
            return uses;
        }
        static bool Agree(List<(int Face, bool Along)> u) => u.Count == 2 && u[0].Along != u[1].Along;

        var uses = Uses();
        if (!uses.Values.All(Agree))
        {
            // Neighbour by neighbour from a face whose facing is taken as given (one the file had to be trusted for,
            // if there is one), each skin of the solid on its own.
            var across = new List<(int Other, Edge Edge)>[faces.Count];
            for (int i = 0; i < faces.Count; i++) across[i] = new List<(int, Edge)>();
            foreach (var (edge, u) in uses)
            {
                if (u.Count != 2) throw Declined("its skin is not closed");
                if (u[0].Face == u[1].Face) continue;      // a seam: nothing to agree about
                across[u[0].Face].Add((u[1].Face, edge)); across[u[1].Face].Add((u[0].Face, edge));
            }
            var flip = new bool?[faces.Count];
            int turned = 0;
            foreach (int seed in Enumerable.Range(0, faces.Count).OrderBy(i => _faces[i].Trusted ? 0 : 1))
            {
                if (flip[seed] != null) continue;
                flip[seed] = false;
                var queue = new Queue<int>();
                queue.Enqueue(seed);
                while (queue.Count > 0)
                {
                    int i = queue.Dequeue();
                    foreach (var (o, edge) in across[i])
                    {
                        var u = uses[edge];
                        bool mine = (u[0].Face == i ? u[0].Along : u[1].Along) != flip[i]!.Value, theirs = u[0].Face == o ? u[0].Along : u[1].Along;
                        bool need = theirs == mine;       // as they stand they run the same way: the other has to turn
                        if (flip[o] == null)
                        {
                            if (need && _faces[o].Trusted) throw Declined("its faces do not agree about which side is outside");
                            flip[o] = need; if (need) turned++;
                            queue.Enqueue(o);
                        }
                        else if (flip[o] != need) throw Declined("its faces cannot be made to agree about which side is outside");
                    }
                }
            }
            for (int i = 0; i < faces.Count; i++)
                if (flip[i] == true) faces[i] = new Face(faces[i].Surface, !faces[i].Sense, faces[i].Loops);
            Repaired("faces turned to face outward", turned);
        }

        // Inside out as a whole? (Only asked of a solid with one skin: with hollow spaces inside, which skin is the
        // outer one is the file's to say.)
        return faces;
    }
}
