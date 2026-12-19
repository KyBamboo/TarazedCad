using System.Diagnostics;
using System.Globalization;
using TarazedCad.Geometry;
using TarazedCad.Imaging;
using TarazedCad.Materials;
using TarazedCad.Mathematics;

namespace TarazedCad.Rendering;

/// <summary>What one frame of a <see cref="SequenceTracer"/> cost and reused.</summary>
/// <param name="ModelRebuilt">The model's triangles were flattened and given a new BVH (its instances changed).</param>
/// <param name="StudioRebuilt">The backdrop got a new BVH (the studio turned with the camera or was re-fitted).</param>
/// <param name="Triangles">Triangles traced (model and backdrop).</param>
/// <param name="PrepareSeconds">Scene preparation: BVH builds or merge, lights, camera.</param>
/// <param name="TraceSeconds">Path tracing and denoising.</param>
public sealed record SequenceFrameStats(bool ModelRebuilt, bool StudioRebuilt, int Triangles, double PrepareSeconds, double TraceSeconds, long Rays);

/// <summary>
/// Path traces the frames of an animation, keeping as much of the prepared scene as each frame allows. The model's
/// triangles get their BVH once and keep it while the frame's instances stay the same (same meshes, materials and
/// decals by reference, same transforms): camera moves — turntables — never rebuild it. The photo-box backdrop has its
/// own small BVH, joined to the model's under a common root (<see cref="Bvh.Merge"/>); it is rebuilt only when the
/// studio turns (it faces the camera) or is re-fitted. With a fixed studio (<see cref="RenderScene.StudioDirection"/>)
/// a camera move changes nothing but the camera. Frames whose instances moved (exploded views, joint motion, posed glTF
/// meshes) rebuild the model part. Results equal <see cref="PathTracer"/> on the same scene and settings, up to the
/// order of exactly tied hits.
/// </summary>
public sealed class SequenceTracer
{
    private readonly RenderSettings _st;
    private PreparedScene.ModelPart? _model;
    private (ShapeMesh Mesh, PbrMaterial Material, List<RenderDecal> Decals, int DecalCount, Mat4d Transform)[]? _modelKey;
    private Vec3d _modelOrigin; private double _modelScale;
    private PreparedScene.StudioPart? _studio;
    private string? _studioKey;
    private PreparedScene? _assembled;
    private string? _assembledKey;
    private readonly Dictionary<Materials.PbrMaterial, Materials.PbrMaterial> _clay = new(ReferenceEqualityComparer.Instance);

    public SequenceTracer(RenderSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _st = PathTracer.Sanitize(settings);
    }

    /// <summary>Copy of the (sanitised) settings every frame renders with.</summary>
    public RenderSettings Settings => _st.Clone();
    /// <summary>Times the model part was built (1 for a turntable).</summary>
    public int ModelBuilds { get; private set; }
    /// <summary>Times the backdrop part was built.</summary>
    public int StudioBuilds { get; private set; }
    public int FramesRendered { get; private set; }
    public SequenceFrameStats? LastFrame { get; private set; }

    /// <summary>
    /// Renders <paramref name="scene"/> (all passes; denoised when the settings say so) and returns linear RGBA.
    /// <paramref name="onPass"/>, when given, receives each progressive pass (on the calling thread).
    /// </summary>
    /// <exception cref="OperationCanceledException"><paramref name="ct"/> was cancelled before the frame finished.</exception>
    public Image Render(RenderScene scene, CancellationToken ct, Action<Image, RenderProgress>? onPass = null)
    {
        ArgumentNullException.ThrowIfNull(scene);
        ct.ThrowIfCancellationRequested();
        var clock = Stopwatch.StartNew();
        scene = StyleScene.Apply(scene, _st, _clay);
        var prepared = Prepare(scene, out bool modelRebuilt, out bool studioRebuilt);
        double prepare = clock.Elapsed.TotalSeconds;
        Image? last = null;
        RenderProgress? progress = null;
        using (var tracer = new PathTracer(prepared, _st, scene.Environment?.GroundShadowsOnly ?? false))
        {
            if (onPass == null) last = tracer.Render(ct, new SyncProgress(p => progress = p));
            else
            {
                tracer.RenderProgressive((img, p) => { last = img; progress = p; onPass(img, p); }, ct);
                if (ct.IsCancellationRequested || last == null || progress == null || progress.Pass < progress.TotalPasses) throw new OperationCanceledException(ct);
            }
        }
        FramesRendered++;
        LastFrame = new SequenceFrameStats(modelRebuilt, studioRebuilt, prepared.TriangleCount, prepare, clock.Elapsed.TotalSeconds - prepare, progress?.Rays ?? 0);
        return last!;
    }

    /// <summary>The render-ready scene for a frame, reusing the model and studio parts that did not change.</summary>
    private PreparedScene Prepare(RenderScene scene, out bool modelRebuilt, out bool studioRebuilt)
    {
        var lay = PreparedScene.Layout.Of(scene);
        var env = scene.Environment ?? PhotoBoxEnvironment.Create("Photo Booth");
        modelRebuilt = studioRebuilt = false;
        if (_model == null || !SameModel(scene, lay))
        {
            _model = PreparedScene.BuildModel(scene, lay);
            _modelKey = Key(scene);
            _modelOrigin = lay.Origin; _modelScale = lay.Scale;
            _assembled = null;
            ModelBuilds++;
            modelRebuilt = true;
        }
        var studioKey = StudioKey(env, lay);
        if (_studio == null || studioKey != _studioKey)
        {
            _studio = PreparedScene.BuildStudio(env, lay);
            _studioKey = studioKey;
            _assembled = null;
            StudioBuilds++;
            studioRebuilt = true;
        }
        // Lights, environment and the rest only cost a re-assembly; with nothing changed only the camera moves.
        var assembledKey = studioKey + "|" + LightsKey(env, scene, lay);
        if (_assembled == null || assembledKey != _assembledKey)
        {
            _assembled = PreparedScene.Assemble(_model, _studio, scene, _st, lay, _st.Width, _st.Height);
            _assembledKey = assembledKey;
        }
        else _assembled.Camera = CameraRig.Create(scene.Camera ?? new RenderCamera(), lay.Origin, _st.Width, _st.Height);
        return _assembled;
    }

    /// <summary>Reports on the reporting thread (System.Progress posts asynchronously).</summary>
    private sealed class SyncProgress(Action<RenderProgress> report) : IProgress<RenderProgress>
    {
        public void Report(RenderProgress value) => report(value);
    }

    private static (ShapeMesh, PbrMaterial, List<RenderDecal>, int, Mat4d)[] Key(RenderScene scene) =>
        scene.Instances.Where(i => i != null).Select(i => (i.Mesh, i.Material, i.Decals, i.Decals.Count, i.Transform)).ToArray();

    private bool SameModel(RenderScene scene, PreparedScene.Layout lay)
    {
        if (_modelKey == null || !lay.Origin.Equals(_modelOrigin) || lay.Scale != _modelScale) return false;
        var inst = scene.Instances;
        int k = 0;
        foreach (var i in inst)
        {
            if (i == null) continue;
            if (k >= _modelKey.Length) return false;
            var (mesh, mat, decals, decalCount, transform) = _modelKey[k++];
            if (!ReferenceEquals(i.Mesh, mesh) || !ReferenceEquals(i.Material, mat) || !ReferenceEquals(i.Decals, decals) || i.Decals.Count != decalCount
                || !i.Transform.Equals(transform)) return false;
        }
        return k == _modelKey.Length;
    }

    private static string R(double v) => v.ToString("R", CultureInfo.InvariantCulture);
    private static string R(Vec3d v) => $"{R(v.X)},{R(v.Y)},{R(v.Z)}";
    private static string R(ColorRgba c) => $"{R(c.R)},{R(c.G)},{R(c.B)},{R(c.A)}";

    /// <summary>Everything the backdrop mesh and materials depend on.</summary>
    private static string StudioKey(PhotoBoxEnvironment env, PreparedScene.Layout lay)
    {
        var frame = env.GetStudioFrame(lay.Bounds, lay.ViewDir);
        return string.Join('|', env.Backdrop, R(env.BackdropColor), R(env.BackdropRoughness), R(env.FloorReflectivity), R(env.ReflectionRoughness),
            R(env.CoveRadiusFactor), R(env.SizeFactor), R(env.GroundOffset), lay.Bounds.IsEmpty ? "empty" : R(lay.Bounds.Min) + ";" + R(lay.Bounds.Max),
            R(frame.Back), R(lay.Origin));
    }

    /// <summary>Lights, sky and settings that the assembled scene depends on beyond the two parts.</summary>
    private static string LightsKey(PhotoBoxEnvironment env, RenderScene scene, PreparedScene.Layout lay)
    {
        var sb = new System.Text.StringBuilder();
        sb.Append(R(env.EnvironmentIntensity)).Append('|').Append(R(env.SkyTop)).Append(R(env.SkyHorizon)).Append(R(env.SkyBottom))
          .Append('|').Append(R(env.SkyGlowIntensity)).Append(R(env.SkyGlowDirection)).Append(R(env.SkyGlowColor)).Append(R(env.SkyGlowSharpness))
          .Append('|').Append(R(env.EnvironmentRotation)).Append('|').Append(env.GroundShadowsOnly)
          .Append('|').Append(env.KeyAzimuth is { } ka ? R(ka) : "-").Append('|').Append(env.KeyElevation is { } ke ? R(ke) : "-");
        foreach (var l in env.Lights)
            sb.Append('|').Append(R(l.Direction)).Append(R(l.DistanceFactor)).Append(R(l.Width)).Append(R(l.Height)).Append(R(l.Color)).Append(R(l.Intensity)).Append(l.Visible);
        foreach (var l in scene.Lights)
            sb.Append("|p").Append(l.Type).Append(R(l.Position)).Append(R(l.Direction)).Append(R(l.Color)).Append(R(l.Intensity)).Append(R(l.Range))
              .Append(R(l.InnerCone)).Append(R(l.OuterCone)).Append(R(l.Radius));
        return sb.ToString();
    }
}
