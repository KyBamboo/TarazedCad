using TarazedCad.Geometry;
using TarazedCad.Imaging;
using TarazedCad.Mathematics;

namespace TarazedCad.Kernel;

/// <summary>
/// Opaque, immutable solid/sheet/compound produced by a kernel. Every operation returns a new shape;
/// inputs are never modified. Shapes from one kernel must not be passed to another.
/// </summary>
public abstract class Shape : IDisposable
{
    public abstract IGeometryKernel Kernel { get; }
    /// <summary>Kernel-defined cheap identity used for caching (e.g. a content hash).</summary>
    public virtual string? CacheKey => null;
    public virtual void Dispose() { GC.SuppressFinalize(this); }
}

[Flags]
public enum KernelCaps : long
{
    None = 0,
    Primitives = 1 << 0,
    Extrude = 1 << 1,
    ExtrudeTaper = 1 << 2,
    Revolve = 1 << 3,
    Sweep = 1 << 4,
    Loft = 1 << 5,
    Booleans = 1 << 6,
    /// <summary>Fillets on straight edges between planar faces.</summary>
    FilletStraight = 1 << 7,
    /// <summary>Fillets on any edge, including curved edges and blended corners.</summary>
    FilletAny = 1 << 8,
    ChamferStraight = 1 << 9,
    /// <summary>Chamfers on any edge, including curved edges and blended corners.</summary>
    ChamferAny = 1 << 10,
    Shell = 1 << 11,
    Draft = 1 << 12,
    Split = 1 << 13,
    /// <summary>Exact B-rep topology (true analytic faces/edges, not facets).</summary>
    ExactBrep = 1 << 14,
    StepImport = 1 << 15,
    StepExport = 1 << 16,
    FromMesh = 1 << 17,
    Serialize = 1 << 18,
    FaceProfile = 1 << 19,
    /// <summary>Offset Face: faces move along their normals, the faces around them follow (<see cref="IGeometryKernel.OffsetFaces"/>).</summary>
    Offset = 1 << 20,
    /// <summary>
    /// Fillets and chamfers on curved edges (circles, arcs, splines) and on tangent chains of edges. Corners where
    /// separate roundings meet are their intersection, not a spherical blend (that is <see cref="FilletAny"/>).
    /// </summary>
    FilletCurved = 1 << 21,
}

public enum BooleanOp { Union, Subtract, Intersect }

public enum SweepOrientation { Perpendicular, Parallel }

public sealed record SweepOptions
{
    public SweepOrientation Orientation { get; init; } = SweepOrientation.Perpendicular;
    /// <summary>Total twist along the path (radians).</summary>
    public double TwistAngle { get; init; }
    /// <summary>Scale of the profile at the end of the path (1 = constant).</summary>
    public double EndScale { get; init; } = 1.0;
}

public sealed record LoftOptions
{
    /// <summary>Straight (ruled) sections instead of smooth interpolation.</summary>
    public bool Ruled { get; init; }
    /// <summary>Connect the last section back to the first.</summary>
    public bool Closed { get; init; }
}

public sealed record TessellationOptions
{
    /// <summary>Max chordal deviation in mm.</summary>
    public double LinearDeflection { get; init; } = 0.05;
    /// <summary>Max angle between adjacent facet normals on a curved face (radians).</summary>
    public double AngularDeflection { get; init; } = 0.3;
    /// <summary>Interpret <see cref="LinearDeflection"/> relative to the shape size.</summary>
    public bool Relative { get; init; }
    public static TessellationOptions Default { get; } = new();
    public static TessellationOptions Fine { get; } = new() { LinearDeflection = 0.01, AngularDeflection = 0.15 };
    public static TessellationOptions Coarse { get; } = new() { LinearDeflection = 0.2, AngularDeflection = 0.5 };
}

/// <summary>Mass properties assuming unit density (multiply volume by density for mass).</summary>
public sealed record MassProperties(double Volume, double SurfaceArea, Vec3d Centroid, double[] InertiaAboutCentroid)
{
    public double Mass(double densityKgPerMm3) => Volume * densityKgPerMm3;
}

/// <summary>Body handed to a STEP exporter; <see cref="Transform"/> places it (in the world, or within its <see cref="ExportNode"/>).</summary>
public sealed record ExportItem(string Name, Shape Shape, ColorRgba? Color, Mat4d Transform)
{
    /// <summary>Colours of single faces (topological face index → colour) where they differ from <see cref="Color"/>.</summary>
    public IReadOnlyDictionary<int, ColorRgba>? FaceColors { get; init; }
}

/// <summary>
/// Product of an assembly handed to a STEP exporter: a component with its bodies (in the component's coordinates), its
/// sub-components and its placement in the parent. The root is the design itself.
/// </summary>
public sealed class ExportNode
{
    public string Name { get; set; } = "";
    /// <summary>Placement relative to the parent node (for the root: in the world).</summary>
    public Mat4d Transform { get; set; } = Mat4d.Identity;
    public List<ExportItem> Bodies { get; } = new();
    public List<ExportNode> Children { get; } = new();

    public int BodyCount => Bodies.Count + Children.Sum(c => c.BodyCount);

    /// <summary>The bodies with their world placements (for exporters without assembly structure), in tree order.</summary>
    public IEnumerable<ExportItem> Flatten() => Flatten(Mat4d.Identity);

    private IEnumerable<ExportItem> Flatten(Mat4d parent)
    {
        var w = parent * Transform;
        foreach (var b in Bodies) yield return b with { Transform = w * b.Transform };
        foreach (var c in Children)
            foreach (var b in c.Flatten(w)) yield return b;
    }

    /// <summary>
    /// A copy in which every placement is a rigid motion and the root is unplaced: the root's placement and any placement
    /// that scales or mirrors are pushed into the bodies and sub-components below it. Nodes without bodies anywhere below
    /// them are dropped (the root is kept, possibly empty).
    /// </summary>
    public ExportNode Normalized() => Push(this, Mat4d.Identity, true) ?? new ExportNode { Name = Name };

    private static ExportNode? Push(ExportNode n, Mat4d carry, bool root)
    {
        var m = carry * n.Transform;
        // A rigid placement stays on the node; anything else (the root's own, scaling, mirroring) is carried down and
        // multiplied into the placements of the bodies and children below.
        bool keep = !root && IsRigid(m);
        var pass = keep ? Mat4d.Identity : m;
        var o = new ExportNode { Name = n.Name, Transform = keep ? m : Mat4d.Identity };
        foreach (var b in n.Bodies) o.Bodies.Add(pass.IsIdentity ? b : b with { Transform = pass * b.Transform });
        foreach (var c in n.Children)
            if (Push(c, pass, false) is { } oc) o.Children.Add(oc);
        return o.Bodies.Count > 0 || o.Children.Count > 0 || root ? o : null;
    }

    /// <summary>Rotation plus translation only (see <see cref="Mat4d.IsRigid"/>, shared with the STEP writer).</summary>
    public static bool IsRigid(Mat4d m) => m.IsRigid;
}

/// <summary>Raised for modelling failures; message is shown to the user on the timeline (Fusion's red feature).</summary>
public sealed class KernelException : Exception
{
    public KernelException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>
/// The geometry kernel contract. Two implementations ship: TarazedCad's own exact B-rep kernel, the Tarazed kernel
/// (TarazedCad.Kernel.Brep), and the dependency-free mesh kernel (TarazedCad.Kernel.Mesh).
/// Conventions: lengths mm, angles radians, indices 0-based. Face/edge indices returned in
/// <see cref="Tessellate"/> (ShapeMesh.Faces / ShapeMesh.Edges) are the topological indices accepted by
/// <see cref="Fillet"/>, <see cref="Chamfer"/>, <see cref="Shell"/>, <see cref="Draft"/> and <see cref="FaceProfile"/>.
/// Operations throw <see cref="KernelException"/> on failure or when a capability is missing.
/// Implementations must be safe to call from one thread at a time (callers serialise).
/// </summary>
public interface IGeometryKernel : IDisposable
{
    string Name { get; }
    KernelCaps Capabilities { get; }

    /// <summary>
    /// Notes about the operations since the last call, such as an approximate fallback the kernel had to use; clears
    /// them. The evaluator shows a feature's notes as its warning.
    /// </summary>
    IReadOnlyList<string> TakeNotes() => Array.Empty<string>();

    // ---- primitives (placed in a local frame) ----
    /// <summary>Box with one corner at the frame origin, extending sx, sy, sz along the frame's X, Y, Z.</summary>
    Shape Box(Frame3d frame, double sx, double sy, double sz);
    /// <summary>Cylinder whose base circle is centred on the frame origin in its XY plane, height along +Z.</summary>
    Shape Cylinder(Frame3d frame, double radius, double height);
    /// <summary>Truncated cone: base radius r1 at Z=0, top radius r2 at Z=height (either may be 0, not both).</summary>
    Shape Cone(Frame3d frame, double r1, double r2, double height);
    Shape Sphere(Vec3d center, double radius);
    /// <summary>Torus centred on the frame origin, axis = frame Z.</summary>
    Shape Torus(Frame3d frame, double majorRadius, double minorRadius);

    // ---- sketch-based features ----
    /// <summary>
    /// Extrudes every region of the profile between offsets <paramref name="start"/> and <paramref name="end"/>
    /// measured along the profile plane normal (end &gt; start). A positive taper angle shrinks the
    /// profile as it moves toward <paramref name="end"/>. Multiple regions produce a compound of solids.
    /// </summary>
    Shape Extrude(PlanarProfile profile, double start, double end, double taperAngle = 0);
    /// <summary>Revolves the profile about the axis by <paramref name="angle"/> (|angle| ≤ 2π, sign = direction).</summary>
    Shape Revolve(PlanarProfile profile, Axis3d axis, double angle);
    Shape Sweep(PlanarProfile profile, Path3d path, SweepOptions options);
    /// <summary>
    /// Screw-sweeps a profile whose plane contains <paramref name="axis"/>: the profile turns about the axis while it
    /// advances <paramref name="pitch"/> along the axis direction per turn (threads). <paramref name="turns"/> may be
    /// fractional. The profile's extent along the axis must be less than the pitch so successive turns do not overlap.
    /// (Unlike <see cref="Sweep"/> along a helical path, the section keeps its exact angle to the axis.)
    /// </summary>
    Shape HelicalSweep(PlanarProfile profile, Axis3d axis, double pitch, double turns, bool leftHanded = false) =>
        throw new KernelException($"The {Name} does not support helical sweeps.");
    /// <summary>
    /// Lofts through sections. Every section needs the same number of regions and, per region, of holes; they are
    /// matched to the previous section's by position (<see cref="LoftSections"/>). Each region becomes a solid, its
    /// holes run through it.
    /// </summary>
    Shape Loft(IReadOnlyList<PlanarProfile> sections, LoftOptions options);

    // ---- modify ----
    /// <summary>Combines <paramref name="target"/> with each tool in turn.</summary>
    Shape Boolean(BooleanOp op, Shape target, IReadOnlyList<Shape> tools);
    Shape Fillet(Shape shape, IReadOnlyList<int> edges, double radius);
    /// <summary>Equal-distance chamfer, or two-distance when <paramref name="distance2"/> is given.</summary>
    Shape Chamfer(Shape shape, IReadOnlyList<int> edges, double distance, double? distance2 = null);
    /// <summary>Hollows the solid, removing <paramref name="openFaces"/>. Positive thickness grows inward.</summary>
    Shape Shell(Shape shape, IReadOnlyList<int> openFaces, double thickness);
    /// <summary>
    /// Offset Face: moves <paramref name="faces"/> of a solid along their outward normals by <paramref name="distance"/>
    /// (positive grows the solid, negative shrinks it); the faces around them are extended or trimmed to meet them.
    /// Works on curved faces (a cylinder's radius changes). Needs <see cref="KernelCaps.Offset"/>.
    /// </summary>
    Shape OffsetFaces(Shape shape, IReadOnlyList<int> faces, double distance) =>
        throw new KernelException($"Offset Face needs the Tarazed kernel (the {Name} cannot move curved faces exactly).");
    /// <summary>Tilts faces by <paramref name="angle"/> relative to <paramref name="pullDirection"/> about the neutral plane.</summary>
    Shape Draft(Shape shape, IReadOnlyList<int> faces, Vec3d pullDirection, Plane3d neutralPlane, double angle);
    /// <summary>Rigid transform, uniform scale or mirror (negative determinant flips orientation correctly).</summary>
    Shape Transform(Shape shape, Mat4d matrix);
    /// <summary>Splits with a plane; returns the parts on the positive and negative side (either may be null).</summary>
    (Shape? Positive, Shape? Negative) Split(Shape shape, Plane3d plane);
    /// <summary>Breaks a compound into its connected solids (lumps).</summary>
    IReadOnlyList<Shape> Solids(Shape shape);
    /// <summary>Puts several shapes into one compound without fusing them.</summary>
    Shape Compound(IReadOnlyList<Shape> shapes);
    /// <summary>Boundary loops of a planar face as a profile (for sketch-on-face and press-pull).</summary>
    PlanarProfile FaceProfile(Shape shape, int face);

    // ---- query ----
    ShapeMesh Tessellate(Shape shape, TessellationOptions options);
    MassProperties MassProperties(Shape shape);
    Box3d Bounds(Shape shape);
    bool IsValid(Shape shape, out string? problem);
    /// <summary>Number of faces/edges (cheap; same indexing as <see cref="Tessellate"/>).</summary>
    int FaceCount(Shape shape);
    int EdgeCount(Shape shape);

    // ---- exchange ----
    /// <summary>Builds a shape from a closed triangle mesh (STL import, pure-C# STEP bodies).</summary>
    Shape FromMesh(ShapeMesh mesh);
    byte[] Serialize(Shape shape);
    Shape Deserialize(byte[] data);
    /// <summary>Imports a STEP file keeping assembly structure, names, placements and colours.</summary>
    ImportedDocument ImportStep(string path, TessellationOptions tessellation);
    /// <summary>Writes each item as a part of its own (no assembly), placed by <see cref="ExportItem.Transform"/>.</summary>
    void ExportStep(string path, IReadOnlyList<ExportItem> items);
    /// <summary>
    /// Writes an assembly: one product per node (the root is the design), its bodies, names, placements, body and face
    /// colours. Nodes with equal content may be written once and instanced. Kernels without assembly export write the
    /// flattened bodies.
    /// </summary>
    void ExportStep(string path, ExportNode root) => ExportStep(path, root.Flatten().ToList());
}

/// <summary>Result of importing an exchange file (STEP): an assembly tree of bodies.</summary>
public sealed class ImportedDocument
{
    public string FileName { get; set; } = "";
    /// <summary>Header metadata: schema, originating system, author, organisation, timestamp...</summary>
    public Dictionary<string, string> Metadata { get; set; } = new();
    /// <summary>Length unit found in the file, converted to mm in all geometry.</summary>
    public string SourceUnit { get; set; } = "mm";
    public List<ImportedNode> Roots { get; set; } = new();
    public List<string> Warnings { get; set; } = new();
    /// <summary>Lamps in the file (glTF KHR_lights_punctual), in world mm.</summary>
    public List<ImportedLight> Lights { get; set; } = new();
    /// <summary>Cameras in the file (glTF), in world mm.</summary>
    public List<ImportedCamera> Cameras { get; set; } = new();
    /// <summary>Re-poses the imported meshes for an animation time (formats with animation); null otherwise.</summary>
    public IPoseSource? Animator { get; set; }

    /// <summary>Every node with its world placement, depth-first in document order.</summary>
    public IEnumerable<(ImportedNode Node, Mat4d World)> Walk()
    {
        var stack = new Stack<(ImportedNode, Mat4d)>();
        foreach (var r in Roots.AsEnumerable().Reverse()) stack.Push((r, r.Transform));
        while (stack.Count > 0)
        {
            var (n, w) = stack.Pop();
            yield return (n, w);
            foreach (var c in n.Children.AsEnumerable().Reverse()) stack.Push((c, w * c.Transform));
        }
    }

    public int BodyCount => Walk().Sum(x => x.Node.Bodies.Count);
}

/// <summary>Product/occurrence in an imported assembly.</summary>
public sealed class ImportedNode
{
    public string Name { get; set; } = "";
    /// <summary>Placement relative to the parent node.</summary>
    public Mat4d Transform { get; set; } = Mat4d.Identity;
    public List<ImportedBody> Bodies { get; set; } = new();
    public List<ImportedNode> Children { get; set; } = new();
}

/// <summary>A lamp from an imported file. Intensity is in candela (point, spot) or lux (directional), as in glTF.</summary>
public sealed record ImportedLight(string Name, string Type, Vec3d Position, Vec3d Direction, ColorRgba Color, double Intensity,
    double Range, double InnerCone, double OuterCone);

/// <summary>A camera from an imported file.</summary>
public sealed record ImportedCamera(string Name, Vec3d Eye, Vec3d Target, Vec3d Up, double FovY, bool Orthographic);

/// <summary>Produces posed meshes of an imported file's parts (glTF animations: skins, morphs, node motion).</summary>
public interface IPoseSource
{
    /// <summary>Animation names and durations (s).</summary>
    IReadOnlyList<(string Name, double Duration)> Animations { get; }
    /// <summary>Meshes of every part (indexed by <see cref="ImportedBody.Part"/>) in the pose of <paramref name="animation"/> at <paramref name="time"/>.</summary>
    IReadOnlyList<ShapeMesh?> Pose(int animation, double time);
}

public sealed class ImportedBody
{
    /// <summary>Index of this body among the file's parts (for re-posing); −1 when the format has no animation.</summary>
    public int Part { get; set; } = -1;
    public string Name { get; set; } = "";
    public ColorRgba? Color { get; set; }
    /// <summary>Full appearance from formats that carry one (glTF), including textures; null for STEP.</summary>
    public Materials.PbrMaterial? Material { get; set; }
    /// <summary>Display tessellation in the node's local coordinates (always present).</summary>
    public ShapeMesh Mesh { get; set; } = new();
    /// <summary>Exact kernel shape when imported through a B-rep kernel (editable), else null.</summary>
    public Shape? Shape { get; set; }
    /// <summary>
    /// Something to know about the body as it was read, shown beside it (a STEP solid built loosely: its gaps and how
    /// sure its volume is); null when there is nothing to say.
    /// </summary>
    public string? Note { get; set; }
}

/// <summary>
/// A kernel that can say how many solids a shape is. (Asked of the kernel behind the Tarazed kernel after a round or
/// chamfer it made: what OpenCascade hands back may be a skin that is not closed, and so no solid at all.)
/// </summary>
public interface ICountsSolids
{
    /// <summary>The number of solids in the shape; 0 for faces that enclose nothing.</summary>
    int SolidCount(Shape shape);
}
