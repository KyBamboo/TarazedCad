using TarazedCad.Core.Data;
using TarazedCad.Core.Eval;
using TarazedCad.Core.Session;
using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Mathematics;

namespace TarazedCad.Core.Threads;

/// <summary>
/// A thread specification attached to a cylindrical face of a body (evaluated data, kept in
/// <see cref="EvalState.Threads"/>). Geometry is in the body's component coordinates: the thread starts at
/// <see cref="Origin"/> on the axis and runs <see cref="Length"/> along <see cref="Direction"/>.
/// </summary>
public sealed record ThreadRecord
{
    public required string BodyKey { get; init; }
    /// <summary>Feature that created the thread (Thread, tapped Hole, Hardware).</summary>
    public required string FeatureId { get; init; }
    public required ThreadSize Size { get; init; }
    public required string ThreadClass { get; init; }
    public required bool Internal { get; init; }
    public bool Modeled { get; init; }
    public bool LeftHanded { get; init; }
    public required Vec3d Origin { get; init; }
    public required Vec3d Direction { get; init; }
    public required double Length { get; init; }
    /// <summary>Radius of the cylindrical face the thread is on (drilled hole or shaft before threading).</summary>
    public required double FaceRadius { get; init; }

    public string Designation => ThreadTables.Designation(Size, ThreadClass, Internal, LeftHanded);

    /// <summary>The record moved with its body (Move, Copy, patterns). Handedness is kept, like a mirrored hole pattern.</summary>
    public ThreadRecord Transformed(Mat4d m, string? newBodyKey = null)
    {
        // Length scale of the transform: the geometric mean of the three axis scale factors (exact for uniform scale).
        var scale = Math.Pow(Math.Abs(m.AxisX.Length * m.AxisY.Length * m.AxisZ.Length), 1.0 / 3.0);
        return this with
        {
            BodyKey = newBodyKey ?? BodyKey,
            Origin = m.TransformPoint(Origin),
            Direction = m.TransformVector(Direction).Normalized(),
            Length = Length * scale,
            FaceRadius = FaceRadius * scale,
        };
    }
}

/// <summary>A thread as reported by <see cref="ThreadService.Query(EvalState, Document, IGeometryKernel, TessellationOptions?)"/>.</summary>
/// <param name="FaceIndex">Current topological index of the cylindrical face, or −1 when it no longer exists (modelled threads replace it).</param>
/// <param name="Designation">Callout text, e.g. "M3x0.5 - 6H", "1/4-36 UNS-2B".</param>
/// <param name="FaceDiameter">Diameter of the face before threading (tap drill or shaft).</param>
/// <param name="WorldStart">Start point on the axis (world mm); the thread runs <paramref name="Length"/> along <paramref name="WorldDirection"/>.</param>
public sealed record ThreadInfo(
    string BodyKey, int FaceIndex, string Designation, ThreadSize Size, string ThreadClass, bool Internal, bool Modeled, bool LeftHanded,
    double Length, double FaceDiameter, Vec3d WorldStart, Vec3d WorldDirection, string FeatureId, ThreadRecord Record)
{
    public double MajorDiameter => Size.MajorDiameter;
    public double MinorDiameter => Size.BasicMinorDiameter;
    public double Pitch => Size.Pitch;
    public Axis3d WorldAxis => new(WorldStart, WorldDirection);
    public override string ToString() => $"{Designation}, length {Length:0.###} mm, {(Internal ? "internal" : "external")}{(Modeled ? ", modelled" : "")}";
}

/// <summary>
/// Public query API for threads (cosmetic and modelled) on the evaluated design: per body the face, spec,
/// designation, length and side — used by thread display, inspection and drawing callouts.
/// </summary>
public static class ThreadService
{
    /// <summary>Every thread on a body that exists in <paramref name="state"/>.</summary>
    /// <param name="resolveFaces">False skips finding the current face index (FaceIndex = −1), e.g. for display.</param>
    public static IReadOnlyList<ThreadInfo> Query(EvalState state, Document doc, IGeometryKernel kernel, TessellationOptions? tessellation = null, bool resolveFaces = true)
    {
        var list = new List<ThreadInfo>();
        var meshes = new Dictionary<string, ShapeMesh?>();
        foreach (var r in state.Threads)
        {
            var body = state.Body(r.BodyKey);
            if (body == null) continue;
            int face = -1;
            if (!r.Modeled && resolveFaces)
            {
                if (!meshes.TryGetValue(r.BodyKey, out var mesh))
                {
                    try { mesh = body.Mesh(kernel, tessellation ?? TessellationOptions.Default); }
                    catch (KernelException) { mesh = null; }
                    meshes[r.BodyKey] = mesh;
                }
                if (mesh != null) face = FindFace(mesh, r);
            }
            // World placement as the evaluator applies it: joints move components away from their stored transforms.
            var w = EvalContext.ComponentToWorld(doc, state, body.ComponentId);
            list.Add(new ThreadInfo(r.BodyKey, face, r.Designation, r.Size, r.ThreadClass, r.Internal, r.Modeled, r.LeftHanded, r.Length,
                2 * r.FaceRadius, w.TransformPoint(r.Origin), w.TransformVector(r.Direction).Normalized(), r.FeatureId, r));
        }
        return list;
    }

    /// <summary>Threads of the session's current evaluation.</summary>
    public static IReadOnlyList<ThreadInfo> Query(CadSession session) => Query(session.State, session.Doc, session.Kernel, session.Evaluator.Tessellation);

    /// <summary>Threads on one body.</summary>
    public static IReadOnlyList<ThreadInfo> ForBody(CadSession session, string bodyKey) => Query(session).Where(t => t.BodyKey == bodyKey).ToList();

    /// <summary>The cylindrical face (component coordinates) a cosmetic thread record lies on, or −1.</summary>
    public static int FindFace(ShapeMesh mesh, ThreadRecord r)
    {
        // A match is a cylinder of the recorded radius whose axis is parallel to the thread direction and passes
        // through the thread origin, each within max(tol, 0.1 % of the radius); tol is 10 ppm of the body size, at
        // least 0.1 µm.
        var scale = Math.Max(1, mesh.Bounds().Diagonal);
        double tol = Math.Max(1e-4, 1e-5 * scale), best = double.MaxValue;
        int found = -1;
        for (int f = 0; f < mesh.Faces.Count; f++)
        {
            var mf = mesh.Faces[f];
            if (mf.Kind != SurfaceKind.Cylinder || Math.Abs(mf.Radius - r.FaceRadius) > Math.Max(tol, 1e-3 * r.FaceRadius)) continue;
            var d = mf.Direction.Normalized();
            if (Math.Abs(Math.Abs(Vec3d.Dot(d, r.Direction)) - 1) > 1e-5) continue;
            var off = r.Origin - mf.Origin;
            if ((off - d * Vec3d.Dot(off, d)).Length > Math.Max(tol, 1e-3 * r.FaceRadius)) continue;
            // Prefer the face whose middle is nearest the thread's middle (a hole may be split by later features).
            var mid = r.Origin + r.Direction * (r.Length / 2);
            var dist = Vec3d.Distance(mesh.FaceCentroid(f), mid);
            if (dist < best) { best = dist; found = f; }
        }
        return found;
    }

    /// <summary>
    /// Component-local → world placement from the stored component transforms only. Joints move components away
    /// from them: with an evaluated state use <see cref="EvalContext.ComponentToWorld(Document, EvalState?, string)"/>.
    /// </summary>
    public static Mat4d ComponentToWorld(Document doc, string componentId) => EvalContext.ComponentToWorld(doc, null, componentId);

    /// <summary>Keeps threads with a body that a Move/Scale feature transformed.</summary>
    public static void OnBodyMoved(EvalState state, string bodyKey, Mat4d moved)
    {
        for (int i = 0; i < state.Threads.Count; i++)
            if (state.Threads[i].BodyKey == bodyKey) state.Threads[i] = state.Threads[i].Transformed(moved);
    }

    /// <summary>Copies the threads of a body onto its transformed copy (Copy, Mirror, patterns).</summary>
    public static void OnBodyCopied(EvalState state, string sourceKey, string copyKey, Mat4d moved)
    {
        var src = state.Threads.Where(t => t.BodyKey == sourceKey).ToList();
        foreach (var t in src) state.Threads.Add(t.Transformed(moved, copyKey));
    }

    /// <summary>
    /// Polylines that show a cosmetic thread in the viewport (world mm): a helix at the thread pitch just off the face
    /// (outside a shaft, inside a hole) plus the start and end circles.
    /// </summary>
    public static List<List<Vec3d>> DisplayLines(ThreadInfo t, int segmentsPerTurn = 36, int maxSegments = 20000)
    {
        var lines = new List<List<Vec3d>>();
        var d = t.WorldDirection;
        if (d.IsZero() || t.Length <= 0) return lines;
        var x = d.AnyPerpendicular().Normalized();
        var y = Vec3d.Cross(d, x);
        // Drawn 1.5 % off the face (inside a hole, outside a shaft) so the lines are not hidden in the surface; the
        // helix advances one pitch per turn, turning the other way for a left-hand thread.
        double r0 = t.FaceDiameter / 2;
        double r = t.Internal ? r0 * 0.985 : r0 * 1.015 + 0.002;
        double turns = t.Length / t.Pitch;
        int n = (int)Math.Clamp(Math.Ceiling(turns * segmentsPerTurn), 8, maxSegments);
        double sgn = t.LeftHanded ? -1 : 1;
        var helix = new List<Vec3d>(n + 1);
        for (int i = 0; i <= n; i++)
        {
            double s = turns * i / n, a = sgn * s * MathX.TwoPi;
            helix.Add(t.WorldStart + d * (s * t.Pitch) + x * (r * Math.Cos(a)) + y * (r * Math.Sin(a)));
        }
        lines.Add(helix);
        foreach (var z in new[] { 0.0, t.Length })
        {
            var ring = new List<Vec3d>(49);
            for (int i = 0; i <= 48; i++)
            {
                double a = MathX.TwoPi * i / 48;
                ring.Add(t.WorldStart + d * z + x * (r * Math.Cos(a)) + y * (r * Math.Sin(a)));
            }
            lines.Add(ring);
        }
        return lines;
    }

    /// <summary>One line per thread for reports and the console.</summary>
    public static string Describe(CadSession session)
    {
        var threads = Query(session);
        if (threads.Count == 0) return "No threads.";
        var sb = new System.Text.StringBuilder();
        foreach (var g in threads.GroupBy(t => t.BodyKey))
        {
            var name = session.Doc.Bodies.TryGetValue(g.Key, out var m) && m.Name != null ? m.Name : session.State.Body(g.Key)?.DefaultName ?? g.Key;
            foreach (var t in g)
                sb.AppendLine($"{name}: {t.Designation}  L={t.Length:0.###} mm  {(t.Internal ? "internal" : "external")}  {(t.Modeled ? "modelled" : "cosmetic")}  face {t.FaceIndex}  tap/face Ø{t.FaceDiameter:0.###}");
        }
        return sb.ToString().TrimEnd();
    }
}
