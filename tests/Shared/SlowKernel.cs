using System.Diagnostics;
using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Mathematics;

namespace TarazedCad.Testing;

/// <summary>
/// A kernel that hands everything to another but takes its time over Extrude, looking at the stop of the work in
/// its thread as it waits (KernelWork), as a long join or fillet of the Tarazed kernel does: for the tests of a
/// preview worked out apart from the window (BackgroundRecompute), which need a preview that is slow on purpose.
/// </summary>
public sealed class SlowKernel : IGeometryKernel
{
    private readonly IGeometryKernel _k;
    public SlowKernel(IGeometryKernel inner) { _k = inner; }

    /// <summary>How long an Extrude takes (ms); 0: as long as the kernel underneath takes.</summary>
    public int ExtrudeMilliseconds { get; set; }

    private int _extrudes, _stopped;
    /// <summary>How many Extrudes were begun, and how many of those were stopped before they were done.</summary>
    public int Extrudes => Volatile.Read(ref _extrudes);
    public int Stopped => Volatile.Read(ref _stopped);

    public Shape Extrude(PlanarProfile profile, double start, double end, double taperAngle = 0)
    {
        Interlocked.Increment(ref _extrudes);
        var clock = Stopwatch.StartNew();
        while (clock.ElapsedMilliseconds < ExtrudeMilliseconds)
        {
            if (KernelWork.Token.IsCancellationRequested) { Interlocked.Increment(ref _stopped); KernelWork.Check(); }
            Thread.Sleep(2);
        }
        return _k.Extrude(profile, start, end, taperAngle);
    }

    public string Name => _k.Name;
    public KernelCaps Capabilities => _k.Capabilities;
    public IReadOnlyList<string> TakeNotes() => _k.TakeNotes();
    public Shape Box(Frame3d frame, double sx, double sy, double sz) => _k.Box(frame, sx, sy, sz);
    public Shape Cylinder(Frame3d frame, double radius, double height) => _k.Cylinder(frame, radius, height);
    public Shape Cone(Frame3d frame, double r1, double r2, double height) => _k.Cone(frame, r1, r2, height);
    public Shape Sphere(Vec3d center, double radius) => _k.Sphere(center, radius);
    public Shape Torus(Frame3d frame, double majorRadius, double minorRadius) => _k.Torus(frame, majorRadius, minorRadius);
    public Shape Revolve(PlanarProfile profile, Axis3d axis, double angle) => _k.Revolve(profile, axis, angle);
    public Shape Sweep(PlanarProfile profile, Path3d path, SweepOptions options) => _k.Sweep(profile, path, options);
    public Shape HelicalSweep(PlanarProfile profile, Axis3d axis, double pitch, double turns, bool leftHanded = false) => _k.HelicalSweep(profile, axis, pitch, turns, leftHanded);
    public Shape Loft(IReadOnlyList<PlanarProfile> sections, LoftOptions options) => _k.Loft(sections, options);
    public Shape Boolean(BooleanOp op, Shape target, IReadOnlyList<Shape> tools) => _k.Boolean(op, target, tools);
    public Shape Fillet(Shape shape, IReadOnlyList<int> edges, double radius) => _k.Fillet(shape, edges, radius);
    public Shape Chamfer(Shape shape, IReadOnlyList<int> edges, double distance, double? distance2 = null) => _k.Chamfer(shape, edges, distance, distance2);
    public Shape Shell(Shape shape, IReadOnlyList<int> openFaces, double thickness) => _k.Shell(shape, openFaces, thickness);
    public Shape OffsetFaces(Shape shape, IReadOnlyList<int> faces, double distance) => _k.OffsetFaces(shape, faces, distance);
    public Shape Draft(Shape shape, IReadOnlyList<int> faces, Vec3d pullDirection, Plane3d neutralPlane, double angle) => _k.Draft(shape, faces, pullDirection, neutralPlane, angle);
    public Shape Transform(Shape shape, Mat4d matrix) => _k.Transform(shape, matrix);
    public (Shape? Positive, Shape? Negative) Split(Shape shape, Plane3d plane) => _k.Split(shape, plane);
    public IReadOnlyList<Shape> Solids(Shape shape) => _k.Solids(shape);
    public Shape Compound(IReadOnlyList<Shape> shapes) => _k.Compound(shapes);
    public PlanarProfile FaceProfile(Shape shape, int face) => _k.FaceProfile(shape, face);
    public ShapeMesh Tessellate(Shape shape, TessellationOptions options) => _k.Tessellate(shape, options);
    public MassProperties MassProperties(Shape shape) => _k.MassProperties(shape);
    public Box3d Bounds(Shape shape) => _k.Bounds(shape);
    public bool IsValid(Shape shape, out string? problem) => _k.IsValid(shape, out problem);
    public int FaceCount(Shape shape) => _k.FaceCount(shape);
    public int EdgeCount(Shape shape) => _k.EdgeCount(shape);
    public Shape FromMesh(ShapeMesh mesh) => _k.FromMesh(mesh);
    public byte[] Serialize(Shape shape) => _k.Serialize(shape);
    public Shape Deserialize(byte[] data) => _k.Deserialize(data);
    public ImportedDocument ImportStep(string path, TessellationOptions tessellation) => _k.ImportStep(path, tessellation);
    public void ExportStep(string path, IReadOnlyList<ExportItem> items) => _k.ExportStep(path, items);
    public void ExportStep(string path, ExportNode root) => _k.ExportStep(path, root);
    public void Dispose() => _k.Dispose();
}
