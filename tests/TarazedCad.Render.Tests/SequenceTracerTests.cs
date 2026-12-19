using System.Numerics;
using TarazedCad.Imaging;
using TarazedCad.Materials;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

namespace TarazedCad.Rendering.Tests;

/// <summary>Animation rendering: merged BVHs and the frame-to-frame reuse of <see cref="SequenceTracer"/>.</summary>
public static class SequenceTracerTests
{
    private static float[] Triangles(int n, int seed, float offset)
    {
        var r = new Random(seed);
        var v = new float[n * 9];
        for (int i = 0; i < n; i++)
        {
            float cx = (float)r.NextDouble() * 10 + offset, cy = (float)r.NextDouble() * 10, cz = (float)r.NextDouble() * 10;
            for (int k = 0; k < 3; k++)
            {
                v[i * 9 + k * 3] = cx + (float)(r.NextDouble() - 0.5) * 1.2f;
                v[i * 9 + k * 3 + 1] = cy + (float)(r.NextDouble() - 0.5) * 1.2f;
                v[i * 9 + k * 3 + 2] = cz + (float)(r.NextDouble() - 0.5) * 1.2f;
            }
        }
        return v;
    }

    private static double Brute(float[] v, int n, Vector3 o, Vector3 d)
    {
        double best = double.MaxValue;
        for (int i = 0; i < n; i++)
        {
            var p0 = new Vec3d(v[i * 9], v[i * 9 + 1], v[i * 9 + 2]);
            var e1 = new Vec3d(v[i * 9 + 3], v[i * 9 + 4], v[i * 9 + 5]) - p0;
            var e2 = new Vec3d(v[i * 9 + 6], v[i * 9 + 7], v[i * 9 + 8]) - p0;
            var dir = new Vec3d(d.X, d.Y, d.Z);
            var pv = Vec3d.Cross(dir, e2);
            double det = Vec3d.Dot(e1, pv);
            if (Math.Abs(det) < 1e-14) continue;
            var tv = new Vec3d(o.X, o.Y, o.Z) - p0;
            double u = Vec3d.Dot(tv, pv) / det;
            if (u < 0 || u > 1) continue;
            var qv = Vec3d.Cross(tv, e1);
            double w = Vec3d.Dot(dir, qv) / det;
            if (w < 0 || u + w > 1) continue;
            double t = Vec3d.Dot(e2, qv) / det;
            if (t > 0 && t < best) best = t;
        }
        return best;
    }

    [Test]
    public static void MergedBvhFindsTheSameHitsAsBruteForce()
    {
        const int na = 1800, nb = 400;
        var va = Triangles(na, 21, 0); var vb = Triangles(nb, 22, 4); // overlapping clouds
        var fa = Enumerable.Repeat((byte)2, na).ToArray(); var fb = Enumerable.Repeat((byte)1, nb).ToArray();
        var a = new Bvh(va, na, flags: fa); var b = new Bvh(vb, nb, flags: fb);
        var m = Bvh.Merge(a, b);
        Assert.Equal(na + nb, m.TriangleCount);
        var all = new float[(na + nb) * 9];
        Array.Copy(va, all, na * 9); Array.Copy(vb, 0, all, na * 9, nb * 9);
        var r = new Random(7);
        int hits = 0, bad = 0;
        for (int k = 0; k < 2500; k++)
        {
            var o = new Vector3((float)r.NextDouble() * 16 - 1, (float)r.NextDouble() * 12 - 1, (float)r.NextDouble() * 12 - 1);
            var d = Vector3.Normalize(new Vector3((float)r.NextDouble() - 0.5f, (float)r.NextDouble() - 0.5f, (float)r.NextDouble() - 0.5f));
            float t = 1e30f;
            bool hit = m.Intersect(o, d, ref t, out int prim, out _, out _);
            double bt = Brute(all, na + nb, o, d);
            if (hit != bt < double.MaxValue) { bad++; continue; }
            if (!hit) continue;
            hits++;
            if (Math.Abs(bt - t) > 2e-4 * Math.Max(1, bt)) bad++;
            // Leaf-ordered triangle data of the merged tree: a's first, then b's.
            Assert.Equal(prim < na ? (byte)2 : (byte)1, m.FlagsOf(prim));
            int orig = m.OriginalIndex[prim];
            for (int c = 0; c < 9; c++) Assert.Equal(all[orig * 9 + c], m.Vertices[prim * 9 + c]);
            // Excluding one side's flag finds the other side's nearest hit.
            float t2 = 1e30f;
            if (m.Intersect(o, d, ref t2, out int p2, out _, out _, exclude: 1)) Assert.True(p2 < na, "exclude flag 1 hides b");
            var tr = Vector3.One;
            Assert.True(m.Occluded(o, d, t * 1.01f, null, null, ref tr), "occluded up to the hit");
        }
        Assert.True(hits > 500, $"only {hits} hits");
        Assert.True(bad <= 2, $"{bad} rays disagree with brute force");
        // One side empty: the other tree as it is.
        var empty = new Bvh(Array.Empty<float>(), 0);
        Assert.Equal(na, Bvh.Merge(a, empty).TriangleCount);
        Assert.Equal(nb, Bvh.Merge(empty, b).TriangleCount);
    }

    private static RenderScene Scene()
    {
        var scene = new RenderScene { Environment = PhotoBoxEnvironment.Create("Photo Booth") };
        scene.Instances.Add(new RenderInstance(MeshBuilders.Sphere(12, 32, 16), MaterialLibrary.Get("Brass"), Mat4d.Translate(-14, 0, 12)));
        scene.Instances.Add(new RenderInstance(MeshBuilders.RoundedBox(new Vec3d(-8, -6, 0), new Vec3d(8, 6, 10), 1.5, 3), MaterialLibrary.Get("Paint - Gloss Red"), Mat4d.Translate(12, 4, 0)));
        return scene;
    }

    private static RenderCamera Orbit(RenderScene scene, double degrees)
    {
        var a = MathX.Rad(degrees);
        return RenderCamera.Frame(scene.Bounds(), -new Vec3d(Math.Cos(a), Math.Sin(a), 0.5), 0.6, 4 / 3.0, 1.2);
    }

    private static double MeanAbsDiff(Image a, Image b)
    {
        double s = 0;
        for (int i = 0; i < a.Pixels.Length; i++) s += Math.Abs(a.Pixels[i] - b.Pixels[i]);
        return s / a.Pixels.Length;
    }

    [Test]
    public static void FirstFrameMatchesASingleRender()
    {
        var scene = Scene();
        scene.Camera = Orbit(scene, -60);
        var st = T.Small(40, 30, 4, denoise: true);
        var still = T.Render(scene, st);
        var seq = new SequenceTracer(st).Render(scene, default);
        // Same triangles, materials and lights; only the BVH layout differs (exact ties could resolve differently).
        Assert.True(MeanAbsDiff(still, seq) < 1e-4, $"mean |Δ| {MeanAbsDiff(still, seq)}");
    }

    [Test]
    public static void TurntableReusesTheModelBvh()
    {
        var scene = Scene();
        var st = T.Small(32, 24, 2);
        var tracer = new SequenceTracer(st);
        var frames = new List<Image>();
        int passes = 0;
        foreach (var deg in new[] { 0.0, 120, 240 })
        {
            scene.Camera = Orbit(scene, deg);
            frames.Add(tracer.Render(scene, default, (_, _) => passes++));
            Assert.Equal(deg == 0, tracer.LastFrame!.ModelRebuilt);
            Assert.True(tracer.LastFrame.StudioRebuilt, "the studio faces each new camera direction");
        }
        Assert.Equal(1, tracer.ModelBuilds);
        Assert.Equal(3, tracer.StudioBuilds);
        Assert.True(passes >= 3);
        Assert.True(MeanAbsDiff(frames[0], frames[1]) > 1e-3, "frames differ");
        // A fixed studio: camera moves only change the camera.
        var fixedTracer = new SequenceTracer(st);
        scene.StudioDirection = Orbit(scene, 0).Forward;
        foreach (var deg in new[] { 0.0, 30, 60, 90 })
        {
            scene.Camera = Orbit(scene, deg);
            fixedTracer.Render(scene, default);
        }
        Assert.Equal(1, fixedTracer.ModelBuilds);
        Assert.Equal(1, fixedTracer.StudioBuilds);
        // Going back to a camera gives the same picture again (deterministic frames).
        scene.Camera = Orbit(scene, 0);
        var again = fixedTracer.Render(scene, default);
        var fresh = new SequenceTracer(st).Render(scene, default);
        Assert.Equal(0.0, MeanAbsDiff(again, fresh));
    }

    [Test]
    public static void MovedInstancesRebuildTheModelAndFixedLayoutKeepsTheStudio()
    {
        var scene = Scene();
        scene.Camera = Orbit(scene, -50);
        var layout = scene.Bounds();
        layout.Add(layout.Max + new Vec3d(0, 0, 40));
        scene.LayoutBounds = layout;
        var tracer = new SequenceTracer(T.Small(24, 18, 1));
        tracer.Render(scene, default);
        tracer.Render(scene, default);
        Assert.Equal(1, tracer.ModelBuilds);
        // An exploded part: same mesh, new transform.
        scene.Instances[1].Transform = Mat4d.Translate(12, 4, 25);
        tracer.Render(scene, default);
        Assert.Equal(2, tracer.ModelBuilds);
        Assert.Equal(1, tracer.StudioBuilds);
        Assert.True(tracer.LastFrame!.ModelRebuilt && !tracer.LastFrame.StudioRebuilt);
        Assert.True(tracer.LastFrame.PrepareSeconds >= 0 && tracer.LastFrame.TraceSeconds > 0 && tracer.LastFrame.Triangles > 0);
        // Without fixed layout bounds the studio re-fits to the moved part.
        scene.LayoutBounds = null;
        tracer.Render(scene, default);
        Assert.Equal(2, tracer.StudioBuilds);
        var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => tracer.Render(scene, cts.Token));
    }
}
