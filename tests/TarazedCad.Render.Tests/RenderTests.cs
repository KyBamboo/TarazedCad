using System.Diagnostics;
using System.Numerics;
using TarazedCad.Geometry;
using TarazedCad.Imaging;
using TarazedCad.Materials;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

namespace TarazedCad.Rendering.Tests;

/// <summary>Shared scene helpers.</summary>
internal static class T
{
    /// <summary>
    /// Device of the suite's renders: the CPU tracer, unless TARAZEDCAD_TEST_DEVICE=gpu (or auto) runs the same tests on the GPU
    /// tracer. <see cref="GpuTests"/> always compares both.
    /// </summary>
    public static readonly RenderDevice Device = Environment.GetEnvironmentVariable("TARAZEDCAD_TEST_DEVICE")?.Trim().ToLowerInvariant() switch
    {
        "gpu" => RenderDevice.Gpu, "auto" => RenderDevice.Auto, _ => RenderDevice.Cpu,
    };

    public static PhotoBoxEnvironment Furnace()
    {
        var e = PhotoBoxEnvironment.Create("Photo Booth");
        e.Backdrop = BackdropShape.None;
        e.Lights.Clear();
        var one = new ColorRgba(1, 1, 1);
        e.SkyTop = e.SkyHorizon = e.SkyBottom = one;
        e.EnvironmentIntensity = 1;
        return e;
    }

    public static RenderScene SphereScene(PbrMaterial mat, PhotoBoxEnvironment env, double radius = 20)
    {
        var scene = new RenderScene { Environment = env };
        scene.Instances.Add(new RenderInstance(MeshBuilders.Sphere(radius, 64, 32), mat, Mat4d.Translate(0, 0, radius), "sphere"));
        scene.Camera = RenderCamera.Frame(scene.Bounds(), new Vec3d(0, 1, -0.2), 0.5, 1.0, 1.5);
        return scene;
    }

    public static RenderSettings Small(int w, int h, int spp, bool denoise = false, int threads = 0) => new()
    {
        Width = w, Height = h, SamplesPerPixel = spp, Denoise = denoise, Threads = threads, MaxBounces = 8, MaxSamplesPerPass = 32, Device = Device,
    };

    public static Image Render(RenderScene scene, RenderSettings st)
    {
        using var tr = new PathTracer(scene, st);
        return tr.Render(default);
    }

    /// <summary>Mean luminance over the pixel rectangle [x0,x1) × [y0,y1).</summary>
    public static double MeanLum(Image img, int x0, int y0, int x1, int y1)
    {
        double s = 0; int n = 0;
        for (int y = y0; y < y1; y++)
            for (int x = x0; x < x1; x++) { var c = img[x, y]; s += (c.R + c.G + c.B) / 3.0; n++; }
        return s / n;
    }

    public static double MeanLumCentre(Image img, double frac)
    {
        int x0 = (int)(img.Width * (0.5 - frac / 2)), x1 = (int)(img.Width * (0.5 + frac / 2));
        int y0 = (int)(img.Height * (0.5 - frac / 2)), y1 = (int)(img.Height * (0.5 + frac / 2));
        return MeanLum(img, x0, y0, x1, y1);
    }

    public static float Max(Image img)
    {
        float m = 0;
        for (int i = 0; i < img.Pixels.Length; i++) if (img.Pixels[i] > m) m = img.Pixels[i];
        return m;
    }
}

public static class BvhTests
{
    private static (float[] Verts, int Count) RandomTriangles(int n, int seed)
    {
        var r = new Random(seed);
        var v = new float[n * 9];
        for (int i = 0; i < n; i++)
        {
            float cx = (float)r.NextDouble() * 10, cy = (float)r.NextDouble() * 10, cz = (float)r.NextDouble() * 10;
            for (int k = 0; k < 3; k++)
            {
                v[i * 9 + k * 3] = cx + (float)(r.NextDouble() - 0.5) * 1.2f;
                v[i * 9 + k * 3 + 1] = cy + (float)(r.NextDouble() - 0.5) * 1.2f;
                v[i * 9 + k * 3 + 2] = cz + (float)(r.NextDouble() - 0.5) * 1.2f;
            }
        }
        return (v, n);
    }

    /// <summary>Möller–Trumbore in double precision; returns the closest hit (t, triangle) over all triangles.</summary>
    private static (double T, int Tri) BruteClosest(float[] v, int n, Vector3 o, Vector3 d, double tMax, bool[]? oneSided = null, byte[]? flags = null, byte exclude = 0)
    {
        double best = tMax; int bi = -1;
        for (int i = 0; i < n; i++)
        {
            if (exclude != 0 && flags != null && (flags[i] & exclude) != 0) continue;
            var p0 = new Vec3d(v[i * 9], v[i * 9 + 1], v[i * 9 + 2]);
            var p1 = new Vec3d(v[i * 9 + 3], v[i * 9 + 4], v[i * 9 + 5]);
            var p2 = new Vec3d(v[i * 9 + 6], v[i * 9 + 7], v[i * 9 + 8]);
            var e1 = p1 - p0; var e2 = p2 - p0;
            var dir = new Vec3d(d.X, d.Y, d.Z);
            var pv = Vec3d.Cross(dir, e2);
            double det = Vec3d.Dot(e1, pv);
            if (Math.Abs(det) < 1e-14) continue;
            if (oneSided != null && oneSided[i])
            {
                var nrm = Vec3d.Cross(e1, e2);
                if (Vec3d.Dot(nrm, dir) > 0) continue;
            }
            double inv = 1 / det;
            var tv = new Vec3d(o.X, o.Y, o.Z) - p0;
            double u = Vec3d.Dot(tv, pv) * inv;
            if (u < 0 || u > 1) continue;
            var qv = Vec3d.Cross(tv, e1);
            double w = Vec3d.Dot(dir, qv) * inv;
            if (w < 0 || u + w > 1) continue;
            double t = Vec3d.Dot(e2, qv) * inv;
            if (t > 0 && t < best) { best = t; bi = i; }
        }
        return (best, bi);
    }

    private static Vector3 RandomDir(Random r)
    {
        while (true)
        {
            var v = new Vector3((float)(r.NextDouble() * 2 - 1), (float)(r.NextDouble() * 2 - 1), (float)(r.NextDouble() * 2 - 1));
            float l = v.Length();
            if (l > 0.1f && l <= 1f) return v / l;
        }
    }

    [Test]
    public static void ClosestHitMatchesBruteForce()
    {
        var (v, n) = RandomTriangles(2500, 11);
        var bvh = new Bvh(v, n);
        var r = new Random(3);
        int mismatches = 0, hits = 0;
        for (int k = 0; k < 3000; k++)
        {
            var o = new Vector3((float)r.NextDouble() * 12 - 1, (float)r.NextDouble() * 12 - 1, (float)r.NextDouble() * 12 - 1);
            var d = RandomDir(r);
            float t = 1e30f;
            bool hit = bvh.Intersect(o, d, ref t, out int prim, out float b1, out float b2);
            var (bt, bi) = BruteClosest(v, n, o, d, 1e30);
            if (hit != (bi >= 0)) { mismatches++; continue; }
            if (!hit) continue;
            hits++;
            int original = bvh.OriginalIndex[prim];
            if (Math.Abs(bt - t) > 2e-4 * Math.Max(1, bt)) { mismatches++; continue; }
            if (original != bi && Math.Abs(bt - t) > 1e-6) mismatches++;
            // barycentrics reproduce the hit point
            var vi = prim * 9;
            var p0 = new Vector3(bvh.Vertices[vi], bvh.Vertices[vi + 1], bvh.Vertices[vi + 2]);
            var p1 = new Vector3(bvh.Vertices[vi + 3], bvh.Vertices[vi + 4], bvh.Vertices[vi + 5]);
            var p2 = new Vector3(bvh.Vertices[vi + 6], bvh.Vertices[vi + 7], bvh.Vertices[vi + 8]);
            var pb = p0 * (1 - b1 - b2) + p1 * b1 + p2 * b2;
            Assert.True((pb - (o + d * t)).Length() < 2e-3f * Math.Max(1, t), $"barycentrics inconsistent at ray {k}");
        }
        Assert.True(hits > 600, $"test scene too sparse: {hits} hits");
        Assert.True(mismatches <= 2, $"{mismatches} of 3000 rays disagree with brute force");
    }

    [Test]
    public static void ClosestHitRespectsTMax()
    {
        var (v, n) = RandomTriangles(500, 5);
        var bvh = new Bvh(v, n);
        var r = new Random(9);
        for (int k = 0; k < 500; k++)
        {
            var o = new Vector3((float)r.NextDouble() * 10, (float)r.NextDouble() * 10, (float)r.NextDouble() * 10);
            var d = RandomDir(r);
            float full = 1e30f;
            if (!bvh.Intersect(o, d, ref full, out _, out _, out _)) continue;
            float shorter = full * 0.5f;
            Assert.False(bvh.Intersect(o, d, ref shorter, out _, out _, out _), "hit reported beyond tMax");
            float longer = full * 1.5f;
            Assert.True(bvh.Intersect(o, d, ref longer, out _, out _, out _));
            Assert.Near(full, longer, 1e-3 * full, "tMax changes the hit distance");
        }
    }

    [Test]
    public static void OccludedMatchesBruteForce()
    {
        var (v, n) = RandomTriangles(2000, 21);
        var bvh = new Bvh(v, n);
        var r = new Random(4);
        int mismatches = 0, blocked = 0;
        for (int k = 0; k < 3000; k++)
        {
            var o = new Vector3((float)r.NextDouble() * 10, (float)r.NextDouble() * 10, (float)r.NextDouble() * 10);
            var d = RandomDir(r);
            float tMax = (float)(r.NextDouble() * 8 + 0.1);
            var tr = Vector3.One;
            bool occ = bvh.Occluded(o, d, tMax, null, null, ref tr);
            var (bt, bi) = BruteClosest(v, n, o, d, tMax);
            if (occ) blocked++;
            if (occ != (bi >= 0)) mismatches++;
        }
        Assert.True(blocked > 300 && blocked < 2800, $"degenerate test: {blocked} blocked");
        Assert.True(mismatches <= 2, $"{mismatches} occlusion results disagree with brute force");
    }

    [Test]
    public static void OneSidedTrianglesAndExcludeFlags()
    {
        var (v, n) = RandomTriangles(1500, 31);
        var r = new Random(8);
        var oneSided = new bool[n]; var flags = new byte[n];
        for (int i = 0; i < n; i++) { oneSided[i] = r.Next(3) == 0; flags[i] = (byte)(r.Next(2) + 1); }
        var bvh = new Bvh(v, n, oneSided, flags);
        int mismatches = 0, compared = 0;
        for (int k = 0; k < 2500; k++)
        {
            var o = new Vector3((float)r.NextDouble() * 10, (float)r.NextDouble() * 10, (float)r.NextDouble() * 10);
            var d = RandomDir(r);
            byte exclude = (byte)(k % 3 == 0 ? 0 : k % 3);
            float t = 1e30f;
            bool hit = bvh.Intersect(o, d, ref t, out int prim, out _, out _, exclude);
            var (bt, bi) = BruteClosest(v, n, o, d, 1e30, oneSided, flags, exclude);
            compared++;
            if (hit != (bi >= 0) || (hit && Math.Abs(bt - t) > 2e-4 * Math.Max(1, bt))) mismatches++;
            if (hit && exclude != 0) Assert.True((flags[bvh.OriginalIndex[prim]] & exclude) == 0, "excluded triangle was hit");
        }
        Assert.True(mismatches <= 2, $"{mismatches}/{compared} one-sided/exclude queries disagree with brute force");
    }

    [Test]
    public static void TransparentTrianglesAttenuateShadowRays()
    {
        // Two parallel quads (z = 1, z = 2); material 0 is opaque, material 1 passes 50% of the light.
        var v = new float[]
        {
            -1, -1, 1, 1, -1, 1, 0, 1, 1,
            -1, -1, 2, 1, -1, 2, 0, 1, 2,
        };
        var bvh = new Bvh(v, 2);
        var triMat = new int[2];
        for (int i = 0; i < 2; i++) triMat[i] = 1;   // leaf order == any order here, both glass
        var trans = new[] { Vector3.Zero, new Vector3(0.5f) };
        var tr = Vector3.One;
        bool blocked = bvh.Occluded(new Vector3(0, 0, 0), new Vector3(0, 0, 1), 10f, triMat, trans, ref tr);
        Assert.False(blocked);
        Assert.Near(0.25, tr.X, 1e-6, "two crossings should multiply the transmittance");
        // an opaque triangle blocks
        for (int i = 0; i < 2; i++) triMat[i] = 0;
        tr = Vector3.One;
        Assert.True(bvh.Occluded(new Vector3(0, 0, 0), new Vector3(0, 0, 1), 10f, triMat, trans, ref tr));
    }

    [Test]
    public static void LargeMeshBuildsAndTraverses()
    {
        var m = MeshBuilders.Sphere(10, 256, 128);   // ~65k triangles
        var verts = new float[m.TriangleCount * 9];
        for (int i = 0; i < m.TriangleCount; i++)
        {
            var (a, b, c) = m.Triangle(i);
            int o = i * 9;
            verts[o] = (float)a.X; verts[o + 1] = (float)a.Y; verts[o + 2] = (float)a.Z;
            verts[o + 3] = (float)b.X; verts[o + 4] = (float)b.Y; verts[o + 5] = (float)b.Z;
            verts[o + 6] = (float)c.X; verts[o + 7] = (float)c.Y; verts[o + 8] = (float)c.Z;
        }
        var bvh = new Bvh(verts, m.TriangleCount);
        var r = new Random(1);
        for (int k = 0; k < 500; k++)
        {
            var dir = RandomDir(r);
            var o = -dir * 30f;
            float t = 1e30f;
            Assert.True(bvh.Intersect(o, dir, ref t, out _, out _, out _), "ray at the sphere centre must hit");
            Assert.Near(20, t, 0.05, "front intersection with the unit-radius-10 sphere");
        }
    }
}

public static class SamplingTests
{
    [Test]
    public static void SphericalRectSamplingCoversTheRectangleUniformly()
    {
        var rl = new RectLight(new Vector3(0, 0, 50), new Vector3(15, 0, 0), new Vector3(0, 10, 0), new Vector3(0, 0, -1), new Vector3(1), true);
        foreach (var p in new[] { new Vector3(0, 0, 0), new Vector3(30, -20, 10), new Vector3(-5, 4, 40), new Vector3(100, 40, 0) })
        {
            var sr = new SphericalRect(in rl, p);
            Assert.True(sr.SolidAngle > 0);
            int n = 20000; double areaEstimate = 0; int outside = 0;
            for (int i = 0; i < n; i++)
            {
                var u = new Vector2((i + 0.5f) / n, OwenSobol.ReverseBits((uint)i) * (1f / 4294967296f));
                var q = sr.Sample(u);
                if (Math.Abs(q.X) > 15.01f || Math.Abs(q.Y) > 10.01f || Math.Abs(q.Z - 50) > 0.01f) { outside++; continue; }
                var dv = q - p; float d2 = dv.LengthSquared();
                float cosL = -Vector3.Dot(rl.N, dv) / MathF.Sqrt(d2);
                areaEstimate += d2 / cosL;
            }
            Assert.Equal(0, outside, $"{outside} samples left the rectangle (p={p})");
            // A = ∫ d²/cosθ dω = Ω · E[d²/cosθ] for uniform solid-angle sampling.
            Assert.RelNear(rl.Area, sr.SolidAngle * areaEstimate / n, 0.01, $"point {p}");
        }
    }

    [Test]
    public static void OwenSobolIsStratified()
    {
        // Any power-of-two prefix of the sequence has exactly one point in each cell of a regular grid.
        for (uint seed = 1; seed < 5; seed++)
        {
            var seen = new bool[16, 16];
            for (uint i = 0; i < 256; i++)
            {
                var p = OwenSobol.Sample(i, seed * 7919);
                int x = (int)(p.X * 16), y = (int)(p.Y * 16);
                Assert.False(seen[x, y], $"cell ({x},{y}) hit twice (seed {seed})");
                seen[x, y] = true;
            }
        }
    }

    [Test]
    public static void EnvironmentSamplingPdfMatchesAnalyticIntegral()
    {
        var env = PhotoBoxEnvironment.Create("Soft Box Studio");
        var light = new EnvLight(env, env.GetStudioFrame(new Box3d(new Vec3d(0, 0, 0), new Vec3d(10, 10, 10))));
        double sum = 0; int n = 40000;
        var rng = new Random(2);
        for (int i = 0; i < n; i++)
        {
            var u = new Vector2((float)rng.NextDouble(), (float)rng.NextDouble());
            var d = light.Sample(u, out float pdf);
            Assert.True(pdf > 0 && float.IsFinite(pdf));
            Assert.Near(pdf, light.Pdf(d), 1e-3 * pdf + 1e-6, "Sample and Pdf disagree");
            sum += 1.0 / pdf;
        }
        // E[1/pdf] over the sampled support = area of that support: the whole sphere minus the lower cap hidden by the floor.
        double est = sum / n;
        Assert.True(est > 4 * Math.PI * 0.45 && est < 4 * Math.PI * 1.02, $"support solid angle {est:F2}");
    }
}

public static class MaterialLibraryTests
{
    private static readonly string[] Required = { "Aluminum - Anodized Black", "Aluminum - Brushed", "Brass", "ABS - White Glossy" };

    [Test]
    public static void ContainsRequiredNames()
    {
        foreach (var n in Required)
        {
            Assert.True(MaterialLibrary.All.Any(m => m.Name == n), $"missing '{n}'");
            Assert.Equal(n, MaterialLibrary.Get(n).Name);
        }
    }

    [Test]
    public static void ContainsEveryNameUsedByTheSampleDocuments()
    {
        // Scan samples/*.apxs for material="..." / "Material": "..." strings so a sample can never reference a missing preset
        // (title blocks name stock materials, not render appearances).
        string? dir = AppContext.BaseDirectory;
        while (dir != null && !Directory.Exists(Path.Combine(dir, "samples"))) dir = Path.GetDirectoryName(dir);
        if (dir == null) return;   // running outside the repository
        var rx = new System.Text.RegularExpressions.Regex("[Mm]aterial\"?\\s*[:=]\\s*\"([^\"]+)\"");
        foreach (var file in Directory.GetFiles(Path.Combine(dir, "samples"), "*.apxs"))
            foreach (var line in File.ReadAllLines(file).Where(l => !l.Contains("drawing.title_block")))
            foreach (System.Text.RegularExpressions.Match m in rx.Matches(line))
                Assert.True(MaterialLibrary.All.Any(x => x.Name == m.Groups[1].Value), $"{Path.GetFileName(file)}: unknown material '{m.Groups[1].Value}'");
    }

    [Test]
    public static void LookupIsCaseInsensitiveAndForgiving()
    {
        Assert.True(ReferenceEquals(MaterialLibrary.Get("brass"), MaterialLibrary.Get("Brass")));
        Assert.True(ReferenceEquals(MaterialLibrary.Get("  ALUMINUM - BRUSHED "), MaterialLibrary.Get("Aluminum - Brushed")));
        Assert.True(ReferenceEquals(MaterialLibrary.Get("aluminum-brushed"), MaterialLibrary.Get("Aluminum - Brushed")));
        Assert.True(ReferenceEquals(MaterialLibrary.Get("no such material"), MaterialLibrary.Default));
        Assert.True(ReferenceEquals(MaterialLibrary.Get(null), MaterialLibrary.Default));
        Assert.True(ReferenceEquals(MaterialLibrary.Get(""), MaterialLibrary.Default));
        Assert.False(MaterialLibrary.Contains("no such material"));
    }

    [Test]
    public static void LibraryIsWellFormed()
    {
        var all = MaterialLibrary.All;
        Assert.True(all.Count >= 30, $"only {all.Count} presets");
        Assert.Equal(all.Count, all.Select(m => m.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count(), "duplicate names");
        foreach (var cat in new[] { "Metal", "Plastic", "Glass", "Paint", "Rubber", "Wood", "Ceramic", "Emissive" })
            Assert.True(MaterialLibrary.Categories.Contains(cat), $"missing category {cat}");
        foreach (var c in MaterialLibrary.Categories) Assert.True(MaterialLibrary.InCategory(c).Any());
        Assert.True(all.All(m => MaterialLibrary.Categories.Contains(m.Category)));
        foreach (var m in all)
        {
            Assert.True(m.Metallic is >= 0 and <= 1 && m.Roughness is >= 0 and <= 1 && m.Transmission is >= 0 and <= 1 && m.ClearCoat is >= 0 and <= 1, m.Name);
            Assert.True(m.Ior is >= 1 and <= 3, m.Name);
            Assert.True(m.BaseColor.R is >= 0 and <= 1 && m.BaseColor.G is >= 0 and <= 1 && m.BaseColor.B is >= 0 and <= 1, m.Name);
            if (m.Category == "Metal" && m.Metallic == 1) Assert.True(m.BaseColor.Luminance > 0.3, $"{m.Name}: metal reflectance too low");
            if (m.Category == "Glass") Assert.True(m.Transmission > 0.9, m.Name);
            if (m.Category == "Emissive") Assert.True(m.Emission.Luminance * m.EmissionStrength > 0.5, m.Name);
        }
        // returned presets are shared: clones are independent
        var clone = MaterialLibrary.Get("Brass").Clone();
        clone.BaseColor = ColorRgba.Black;
        Assert.True(MaterialLibrary.Get("Brass").BaseColor.Luminance > 0.5);
    }

    [Test]
    public static void RenderPresetsAreAvailable()
    {
        Assert.True(PhotoBoxEnvironment.Presets.Contains("Photo Booth"));
        foreach (var name in PhotoBoxEnvironment.Presets)
        {
            var e = PhotoBoxEnvironment.Create(name.ToLowerInvariant());
            Assert.Equal(name, e.PresetName);
        }
        Assert.Throws<ArgumentException>(() => PhotoBoxEnvironment.Create("nope"));
    }
}

public static class CameraTests
{
    private static (double X, double Y, double Depth) Project(RenderCamera cam, Vec3d p, double aspect)
    {
        var (r, u, f) = cam.Basis();
        var q = p - cam.Position;
        double depth = Vec3d.Dot(q, f);
        if (cam.Orthographic)
        {
            double halfH = cam.OrthoHeight / 2;
            return (Vec3d.Dot(q, r) / (halfH * aspect), Vec3d.Dot(q, u) / halfH, depth);
        }
        double tanY = Math.Tan(cam.FovY / 2);
        return (Vec3d.Dot(q, r) / (depth * tanY * aspect), Vec3d.Dot(q, u) / (depth * tanY), depth);
    }

    [Test]
    public static void FrameContainsBounds()
    {
        var boxes = new[]
        {
            new Box3d(new Vec3d(-50, -30, 0), new Vec3d(50, 30, 40)),
            new Box3d(new Vec3d(100, 200, -5), new Vec3d(102, 260, 3)),
            new Box3d(new Vec3d(-1, -1, -1), new Vec3d(1, 1, 1)),
        };
        var dirs = new[] { new Vec3d(1, 1, -0.7), new Vec3d(0, 1, 0), new Vec3d(0, 0, -1), new Vec3d(-1, 0.2, 0.3), new Vec3d(0.3, -1, -0.4) };
        foreach (var b in boxes)
            foreach (var d in dirs)
                foreach (var aspect in new[] { 0.6, 1.0, 1.6, 2.4 })
                    foreach (var fov in new[] { 0.3, 0.7, 1.2 })
                    {
                        const double margin = 1.15;
                        var cam = RenderCamera.Frame(b, d, fov, aspect, margin);
                        double maxNdc = 0;
                        foreach (var c in b.Corners())
                        {
                            var (x, y, depth) = Project(cam, c, aspect);
                            Assert.True(depth > 0, $"corner behind the camera (dir {d}, fov {fov})");
                            Assert.True(Math.Abs(x) <= 1.0 + 1e-9 && Math.Abs(y) <= 1.0 + 1e-9, $"corner outside the frame: ({x:F3}, {y:F3}) dir {d} aspect {aspect} fov {fov}");
                            maxNdc = Math.Max(maxNdc, Math.Max(Math.Abs(x), Math.Abs(y)));
                        }
                        Assert.True(maxNdc > 0.8 / margin && maxNdc <= 1.0 + 1e-9, $"framing not tight: max |ndc| = {maxNdc:F3}");
                        Assert.True(cam.FocusDistance > 0 && cam.Forward.ApproxEquals(d.Normalized(), 1e-9));
                        Assert.True((cam.Target - b.Center).Length < 1e-9);
                    }
    }

    [Test]
    public static void FrameOrthographicHeightFramesBounds()
    {
        var b = new Box3d(new Vec3d(-50, -30, 0), new Vec3d(50, 30, 40));
        double aspect = 1.6;
        var cam = RenderCamera.Frame(b, new Vec3d(1, 1, -0.7), 0.7, aspect, 1.1);
        cam.Orthographic = true;
        foreach (var c in b.Corners())
        {
            var (x, y, _) = Project(cam, c, aspect);
            Assert.True(Math.Abs(x) <= 1.0 + 1e-9 && Math.Abs(y) <= 1.0 + 1e-9, $"ortho corner outside: ({x:F3}, {y:F3})");
        }
    }

    [Test]
    public static void FrameHandlesDegenerateInput()
    {
        var cam = RenderCamera.Frame(Box3d.Empty, Vec3d.Zero, 0, 0);
        Assert.True(double.IsFinite(cam.Position.X) && cam.FocusDistance > 0);
        var flat = RenderCamera.Frame(new Box3d(new Vec3d(0, 0, 0), new Vec3d(10, 10, 0)), new Vec3d(0, 0, -1), 0.7, 1);
        Assert.True(flat.Basis().Right.Length > 0.99);
    }

    [Test]
    public static void OrthographicAndPerspectiveRaysHitTheTarget()
    {
        var scene = T.SphereScene(MaterialLibrary.Get("ABS - White Glossy"), T.Furnace(), 20);
        foreach (var ortho in new[] { false, true })
        {
            scene.Camera.Orthographic = ortho;
            scene.Environment.SkyTop = scene.Environment.SkyHorizon = scene.Environment.SkyBottom = new ColorRgba(0, 0, 0);
            scene.Environment.Lights.Add(new AreaLight { Direction = new(0, -1, 1), Intensity = 1, Width = 1, Height = 1 });
            var img = T.Render(scene, T.Small(48, 48, 4));
            // the sphere is centred: its centre pixel is lit, the far corner is black background
            Assert.True(T.MeanLum(img, 20, 20, 28, 28) > 0.02, $"ortho={ortho}: centre not covered");
            Assert.True(T.MeanLum(img, 0, 0, 4, 4) < 1e-6, $"ortho={ortho}: corner not empty");
            scene.Environment.Lights.Clear();
        }
    }
}

public static class EnergyTests
{
    private static RenderSettings Furnace(int spp = 48) => T.Small(40, 40, spp);

    [Test]
    public static void WhiteFurnaceDiffuseSphere()
    {
        // A white, energy-conserving BSDF inside a uniform white environment is invisible: every pixel must be 1.
        var white = new PbrMaterial { Name = "white", BaseColor = new ColorRgba(1, 1, 1), Roughness = 1, Metallic = 0 };
        var img = T.Render(T.SphereScene(white, T.Furnace()), Furnace());
        double mean = T.MeanLumCentre(img, 0.4);
        Assert.Near(1.0, mean, 0.02, $"sphere interior mean {mean:F4}");
        Assert.Near(1.0, T.MeanLum(img, 0, 0, 6, 6), 1e-3, "background must be exactly the environment");
        Assert.Near(1.0, T.MeanLum(img, 0, 0, 40, 40), 0.02, "whole image");
    }

    [Test]
    public static void WhiteFurnaceGlassSphere()
    {
        // Lossless dielectric: refraction, internal reflection and Fresnel splitting must conserve energy.
        var img = T.Render(T.SphereScene(MaterialLibrary.Get("Glass - Clear"), T.Furnace()), Furnace(64));
        double mean = T.MeanLumCentre(img, 0.4);
        Assert.Near(1.0, mean, 0.02, $"glass sphere interior mean {mean:F4}");
    }

    [Test]
    public static void WhiteFurnaceRoughGlassSphere()
    {
        var rough = new PbrMaterial { Name = "frosted", BaseColor = new ColorRgba(1, 1, 1), Roughness = 0.4f, Transmission = 1, Ior = 1.5f };
        var img = T.Render(T.SphereScene(rough, T.Furnace()), Furnace(96));
        double mean = T.MeanLumCentre(img, 0.4);
        // GGX single scattering loses a little energy at high roughness; it must never gain any.
        Assert.True(mean > 0.9 && mean < 1.02, $"rough glass interior mean {mean:F4}");
    }

    [Test]
    public static void NoMaterialCreatesEnergy()
    {
        // Under a uniform white sky nothing non-emissive can exceed radiance 1 (average over the sphere).
        foreach (var m in MaterialLibrary.All)
        {
            if (m.Emission.Luminance * m.EmissionStrength > 0) continue;
            var img = T.Render(T.SphereScene(m, T.Furnace()), T.Small(24, 24, 24, threads: 1));
            double mean = T.MeanLumCentre(img, 0.5);
            Assert.True(mean <= 1.03, $"{m.Name}: mean radiance {mean:F3} > 1 in a white furnace");
            Assert.True(double.IsFinite(mean) && mean >= 0.02, $"{m.Name}: mean radiance {mean:F3}");
            Assert.True(img.Pixels.All(float.IsFinite), $"{m.Name}: non-finite pixels");
        }
    }

    [Test]
    public static void AreaLightNormalisationMatchesDocumentation()
    {
        // "A white Lambertian card at the scene centre facing the light reflects radiance ≈ Intensity × Color."
        var env = PhotoBoxEnvironment.Create("Photo Booth");
        env.Backdrop = BackdropShape.None;
        env.EnvironmentIntensity = 0;
        env.Lights.Clear();
        env.Lights.Add(new AreaLight { Direction = new(0, 0, 1), DistanceFactor = 2, Width = 1, Height = 1, Intensity = 1 });
        var white = new PbrMaterial { Name = "card", BaseColor = new ColorRgba(1, 1, 1), Roughness = 1, Metallic = 0 };
        var scene = new RenderScene { Environment = env };
        scene.Instances.Add(new RenderInstance(MeshBuilders.Plane(-50, -50, 50, 50), white));
        scene.Camera = new RenderCamera { Position = new Vec3d(0, 0.001, 500), Target = Vec3d.Zero, Up = Vec3d.UnitY, FovY = 0.1 };
        var img = T.Render(scene, T.Small(16, 16, 64));
        double mean = T.MeanLumCentre(img, 0.5);
        Assert.True(mean > 0.88 && mean < 1.02, $"card radiance {mean:F4} (expected ≈ 0.95)");
    }

    [Test]
    public static void EmissiveQuadIlluminatesFloorAsExpected()
    {
        // Floor patch under a small emitter: E = L·A/h², radiance of a white Lambertian floor = E/π.
        const double L = 50, h = 100, side = 10;
        var env = T.Furnace();
        env.SkyTop = env.SkyHorizon = env.SkyBottom = new ColorRgba(0, 0, 0);
        var scene = new RenderScene { Environment = env };
        var white = new PbrMaterial { Name = "floor", BaseColor = new ColorRgba(1, 1, 1), Roughness = 1, Metallic = 0 };
        scene.Instances.Add(new RenderInstance(MeshBuilders.Plane(-300, -300, 300, 300), white));
        var emit = new PbrMaterial { Name = "lamp", BaseColor = new ColorRgba(0, 0, 0), Emission = new ColorRgba(1, 1, 1), EmissionStrength = (float)L };
        var quad = MeshBuilders.Plane(-side / 2, -side / 2, side / 2, side / 2, h);
        // flip so the front face (and the emission) looks down at the floor
        for (int i = 0; i < quad.Indices.Count; i += 3) (quad.Indices[i + 1], quad.Indices[i + 2]) = (quad.Indices[i + 2], quad.Indices[i + 1]);
        for (int i = 0; i < quad.Normals.Count; i++) quad.Normals[i] = -quad.Normals[i];
        scene.Instances.Add(new RenderInstance(quad, emit));
        scene.Camera = new RenderCamera { Position = new Vec3d(250, 0, 40), Target = new Vec3d(0, 0, 0), FovY = 0.04, Up = Vec3d.UnitZ };
        var st = T.Small(8, 8, 256); st.MaxBounces = 2;
        var img = T.Render(scene, st);
        double expected = L * side * side / (h * h) / Math.PI;
        double mean = T.MeanLumCentre(img, 0.5);
        Assert.RelNear(expected, mean, 0.08, $"floor radiance {mean:F4}, expected {expected:F4}");
    }

    [Test]
    public static void MirroredInstancesRenderLikeTheOriginal()
    {
        var env = PhotoBoxEnvironment.Create("Soft Box Studio");
        var mat = MaterialLibrary.Get("ABS - Red Glossy");
        Image Make(Mat4d m)
        {
            var scene = new RenderScene { Environment = env.Clone() };
            scene.Instances.Add(new RenderInstance(MeshBuilders.Sphere(15, 48, 24), mat, m));
            scene.Camera = RenderCamera.Frame(new Box3d(new Vec3d(-20, -20, -5), new Vec3d(20, 20, 35)), new Vec3d(0, 1, -0.3), 0.5, 1, 1.4);
            return T.Render(scene, T.Small(32, 32, 16, threads: 1));
        }
        var a = Make(Mat4d.Translate(0, 0, 15));
        var b = Make(Mat4d.Translate(0, 0, 15) * Mat4d.Scale(new Vec3d(-1, 1, 1)));
        Assert.True(Math.Abs(T.MeanLumCentre(a, 0.5) - T.MeanLumCentre(b, 0.5)) < 0.01 * T.MeanLumCentre(a, 0.5) + 1e-4, "mirrored sphere shades differently (inside-out?)");
    }
}

public static class TracerTests
{
    private static RenderScene SmallScene()
    {
        var scene = new RenderScene { Environment = PhotoBoxEnvironment.Create("Photo Booth") };
        scene.Instances.Add(new RenderInstance(MeshBuilders.Sphere(12, 48, 24), MaterialLibrary.Get("Brass"), Mat4d.Translate(-14, 0, 12)));
        scene.Instances.Add(new RenderInstance(MeshBuilders.Sphere(10, 48, 24), MaterialLibrary.Get("Glass - Clear"), Mat4d.Translate(14, -8, 10)));
        scene.Instances.Add(new RenderInstance(MeshBuilders.Cylinder(8, 20, 1.5, 48), MaterialLibrary.Get("Paint - Gloss Red"), Mat4d.Translate(2, 14, 0)));
        scene.Camera = RenderCamera.Frame(scene.Bounds(), new Vec3d(0.2, 1, -0.45), 0.5, 1.6, 1.2);
        return scene;
    }

    private static bool Same(Image a, Image b)
    {
        if (a.Width != b.Width || a.Height != b.Height) return false;
        for (int i = 0; i < a.Pixels.Length; i++) if (a.Pixels[i] != b.Pixels[i]) return false;
        return true;
    }

    [Test]
    public static void SameSeedIsBitIdenticalAcrossThreadCounts()
    {
        var scene = SmallScene();
        foreach (var denoise in new[] { false, true })
        {
            var a = T.Render(scene, T.Small(64, 40, 6, denoise, threads: 1));
            var b = T.Render(scene, T.Small(64, 40, 6, denoise, threads: 3));
            var c = T.Render(scene, T.Small(64, 40, 6, denoise, threads: 0));
            Assert.True(Same(a, b), $"threads 1 vs 3 differ (denoise={denoise})");
            Assert.True(Same(a, c), $"threads 1 vs default differ (denoise={denoise})");
        }
    }

    [Test]
    public static void DifferentSeedsGiveDifferentNoise()
    {
        var scene = SmallScene();
        var s1 = T.Small(48, 30, 4); s1.Seed = 1;
        var s2 = T.Small(48, 30, 4); s2.Seed = 2;
        var a = T.Render(scene, s1); var b = T.Render(scene, s2);
        Assert.False(Same(a, b), "different seeds produced identical images");
        // ... but converge to the same mean
        Assert.Near(T.MeanLum(a, 0, 0, 48, 30), T.MeanLum(b, 0, 0, 48, 30), 0.05 * T.MeanLum(a, 0, 0, 48, 30));
    }

    [Test]
    public static void ProgressiveMatchesFinalAndReportsProgress()
    {
        var scene = SmallScene();
        var st = T.Small(48, 30, 20, denoise: true);
        st.MaxSamplesPerPass = 8;
        var final = T.Render(scene, st);

        var reports = new List<RenderProgress>();
        var images = new List<Image>();
        using (var tr = new PathTracer(scene, st))
            tr.RenderProgressive((img, p) => { images.Add(img); reports.Add(p); }, default);

        var expectedPasses = PathTracer.Schedule(20, 8);
        Assert.Equal(expectedPasses.Count, reports.Count, "one callback per pass");
        Assert.Equal(1, reports[0].Pass);
        for (int i = 0; i < reports.Count; i++)
        {
            Assert.Equal(i + 1, reports[i].Pass);
            Assert.Equal(reports.Count, reports[i].TotalPasses);
            Assert.True(reports[i].RaysPerSecond > 0 && reports[i].Rays > 0 && reports[i].SecondsElapsed >= 0);
            Assert.Equal(expectedPasses.Take(i + 1).Sum(), reports[i].SamplesPerPixel);
        }
        Assert.Equal(20, reports[^1].SamplesPerPixel);
        Assert.True(images.Distinct().Count() == images.Count, "every callback must receive a fresh image");
        Assert.True(Same(final, images[^1]), "last progressive image must equal Render()");
        Assert.True(images.All(i => i.Width == 48 && i.Height == 30 && i.Pixels.All(float.IsFinite)));

        var seen = new List<RenderProgress>();
        using (var tr = new PathTracer(scene, st))
        {
            var img = tr.Render(default, new SyncProgress(seen.Add));
            Assert.True(Same(final, img));
        }
        Assert.Equal(expectedPasses.Count, seen.Count);
    }

    private sealed class SyncProgress : IProgress<RenderProgress>
    {
        private readonly Action<RenderProgress> _a;
        public SyncProgress(Action<RenderProgress> a) => _a = a;
        public void Report(RenderProgress value) => _a(value);
    }

    [Test]
    public static void CancellationStopsQuickly()
    {
        var scene = SmallScene();
        var st = T.Small(320, 200, 100000);
        st.MaxSamplesPerPass = 64;
        using var tr = new PathTracer(scene, st);
        using var cts = new CancellationTokenSource();
        var task = Task.Run(() => { try { tr.Render(cts.Token); return false; } catch (OperationCanceledException) { return true; } });
        Thread.Sleep(600);
        Assert.False(task.IsCompleted, "render should still be running");
        var sw = Stopwatch.StartNew();
        cts.Cancel();
        Assert.True(task.Wait(8000), "Render did not stop after cancellation");
        Assert.True(task.Result, "Render must throw OperationCanceledException");
        Assert.True(sw.Elapsed.TotalSeconds < 3, $"cancellation took {sw.Elapsed.TotalSeconds:F1}s");
    }

    [Test]
    public static void ProgressiveCancellationReturnsQuietly()
    {
        var scene = SmallScene();
        var st = T.Small(320, 200, 100000);
        using var tr = new PathTracer(scene, st);
        using var cts = new CancellationTokenSource();
        int callbacks = 0;
        var started = new ManualResetEventSlim();
        var task = Task.Run(() => tr.RenderProgressive((img, p) => { callbacks++; started.Set(); }, cts.Token));
        Assert.True(started.Wait(15000), "no preview arrived");
        var sw = Stopwatch.StartNew();
        cts.Cancel();
        Assert.True(task.Wait(8000), "RenderProgressive did not stop after cancellation");
        Assert.True(task.Status == TaskStatus.RanToCompletion, $"RenderProgressive must not throw (status {task.Status})");
        Assert.True(sw.Elapsed.TotalSeconds < 3, $"cancellation took {sw.Elapsed.TotalSeconds:F1}s");
        Assert.True(callbacks >= 1);
    }

    [Test]
    public static void PreCancelledTokenReturnsImmediately()
    {
        var scene = SmallScene();
        using var tr = new PathTracer(scene, T.Small(64, 40, 500));
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var sw = Stopwatch.StartNew();
        Assert.Throws<OperationCanceledException>(() => tr.Render(cts.Token));
        tr.RenderProgressive((_, _) => Assert.Fail("no callback expected"), cts.Token);
        Assert.True(sw.Elapsed.TotalSeconds < 1.5);
    }

    [Test]
    public static void DisposedTracerThrows()
    {
        var tr = new PathTracer(SmallScene(), T.Small(16, 16, 1));
        tr.Dispose();
        Assert.Throws<ObjectDisposedException>(() => tr.Render(default));
    }

    [Test]
    public static void EmptySceneAndOddSizesRender()
    {
        var scene = new RenderScene { Environment = PhotoBoxEnvironment.Create("Photo Booth") };
        var img = T.Render(scene, T.Small(37, 23, 2, denoise: true));
        Assert.Equal(37, img.Width);
        Assert.True(img.Pixels.All(float.IsFinite));
        Assert.True(T.Max(img) > 0, "an empty studio still shows the backdrop");
        var tiny = T.Render(SmallScene(), T.Small(1, 1, 3, denoise: true));
        Assert.True(tiny.Pixels.All(float.IsFinite));
        // degenerate meshes / transforms must not break the build
        var bad = SmallScene();
        bad.Instances.Add(new RenderInstance(new ShapeMesh(), MaterialLibrary.Default));
        bad.Instances.Add(new RenderInstance(MeshBuilders.Sphere(5), MaterialLibrary.Default, Mat4d.Scale(0)));
        bad.Instances.Add(new RenderInstance(MeshBuilders.Sphere(5), null!, Mat4d.Translate(30, 0, 5)));
        Assert.True(T.Render(bad, T.Small(24, 16, 2)).Pixels.All(float.IsFinite));
    }

    [Test]
    public static void TransparentBackgroundWritesAlpha()
    {
        var scene = SmallScene();
        var st = T.Small(64, 40, 16);
        st.TransparentBackground = true;
        var img = T.Render(scene, st);
        Assert.Near(0, img[0, 0].A, 1e-6, "corner (backdrop) must be transparent");
        Assert.Near(0, img[63, 0].A, 1e-6);
        // the brass sphere (left of centre) is opaque
        float maxA = 0; for (int y = 0; y < 40; y++) for (int x = 0; x < 64; x++) maxA = Math.Max(maxA, img[x, y].A);
        Assert.Near(1, maxA, 1e-6, "some object pixel must be opaque");
        int opaque = 0, transparent = 0;
        for (int i = 3; i < img.Pixels.Length; i += 4) { if (img.Pixels[i] > 0.99f) opaque++; else if (img.Pixels[i] < 0.01f) transparent++; }
        Assert.True(opaque > 40 && transparent > 800, $"opaque {opaque}, transparent {transparent}");
        // opaque render has alpha 1 everywhere
        var solid = T.Render(scene, T.Small(32, 20, 2));
        for (int i = 3; i < solid.Pixels.Length; i += 4) Assert.Near(1, solid.Pixels[i], 1e-6);
    }

    [Test]
    public static void ShadowCatcherFloorKeepsOnlyShadows()
    {
        var env = PhotoBoxEnvironment.Create("Photo Booth");
        env.GroundShadowsOnly = true;
        var scene = new RenderScene { Environment = env };
        scene.Instances.Add(new RenderInstance(MeshBuilders.Sphere(15, 48, 24), MaterialLibrary.Get("ABS - White Glossy"), Mat4d.Translate(0, 0, 15)));
        scene.Camera = RenderCamera.Frame(scene.Bounds(), new Vec3d(0, 1, -0.9), 0.5, 1.6, 1.6);
        var st = T.Small(80, 50, 64);
        st.TransparentBackground = true;
        var img = T.Render(scene, st);
        float centre = img[40, 25].A;                         // the sphere
        Assert.True(centre > 0.95f, $"object alpha {centre}");
        // away from the object the floor is invisible; some pixel next to the object carries a partial-alpha shadow
        Assert.True(img[1, 1].A < 0.05f, $"floor alpha at the corner {img[1, 1].A}");
        float maxShadow = 0;
        for (int y = 0; y < 50; y++)
            for (int x = 0; x < 80; x++)
            {
                var c = img[x, y];
                if (c.A > 0.05f && c.A < 0.95f && c.R < 0.05f) maxShadow = Math.Max(maxShadow, c.A);
            }
        Assert.True(maxShadow > 0.25f, $"no soft shadow alpha found (max {maxShadow})");
    }

    [Test]
    public static void DepthOfFieldBlursOutOfFocusEmitters()
    {
        // Two identical small emitters: one on the focus plane, one far behind it. The out-of-focus one spreads over more pixels.
        var env = T.Furnace();
        env.SkyTop = env.SkyHorizon = env.SkyBottom = new ColorRgba(0, 0, 0);
        var lamp = new PbrMaterial { Name = "lamp", BaseColor = new ColorRgba(0, 0, 0), Emission = new ColorRgba(1, 1, 1), EmissionStrength = 5 };
        var scene = new RenderScene { Environment = env };
        scene.Instances.Add(new RenderInstance(MeshBuilders.Sphere(2, 32, 16), lamp, Mat4d.Translate(-8, 0, 0)));      // on the focus plane
        scene.Instances.Add(new RenderInstance(MeshBuilders.Sphere(2, 32, 16), lamp, Mat4d.Translate(8, 150, 0)));     // far behind
        scene.Camera = new RenderCamera { Position = new Vec3d(0, -100, 0), Target = new Vec3d(0, 0, 0), Up = Vec3d.UnitZ, FovY = 0.35, ApertureRadius = 6, FocusDistance = 100 };
        var st = T.Small(128, 64, 96);
        var img = T.Render(scene, st);
        int Count(int x0, int x1) { int n = 0; for (int y = 0; y < 64; y++) for (int x = x0; x < x1; x++) if (img[x, y].R > 0.02f) n++; return n; }
        int sharp = Count(0, 64), blurred = Count(64, 128);
        Assert.True(sharp > 10, $"focused lamp vanished ({sharp})");
        Assert.True(blurred > 2.0 * sharp, $"out-of-focus lamp covers {blurred} px vs {sharp} px in focus");
        // pinhole: both are equally small (the far one is smaller by perspective)
        scene.Camera.ApertureRadius = 0;
        var pin = T.Render(scene, st);
        int pinBlur = 0; for (int y = 0; y < 64; y++) for (int x = 64; x < 128; x++) if (pin[x, y].R > 0.02f) pinBlur++;
        Assert.True(pinBlur < blurred / 2, "pinhole render should not blur");
    }
}

public static class DenoiserTests
{
    private static RenderScene NoisyScene()
    {
        var scene = new RenderScene { Environment = PhotoBoxEnvironment.Create("Photo Booth") };
        scene.Instances.Add(new RenderInstance(MeshBuilders.Sphere(12, 48, 24), MaterialLibrary.Get("Paint - Gloss White"), Mat4d.Translate(-14, 0, 12)));
        scene.Instances.Add(new RenderInstance(MeshBuilders.RoundedBox(new Vec3d(-10, -10, 0), new Vec3d(10, 10, 14), 2), MaterialLibrary.Get("Aluminum - Anodized Black"), Mat4d.Translate(14, 6, 0)));
        scene.Camera = RenderCamera.Frame(scene.Bounds(), new Vec3d(0.2, 1, -0.5), 0.5, 1.6, 1.25);
        return scene;
    }

    private static double Mse(Image a, Image b)
    {
        double s = 0;
        for (int i = 0; i < a.Pixels.Length; i += 4)
            for (int c = 0; c < 3; c++) { double d = a.Pixels[i + c] - b.Pixels[i + c]; s += d * d; }
        return s / (a.Width * a.Height * 3);
    }

    [Test]
    public static void DenoiserReducesErrorAndKeepsTheMean()
    {
        var scene = NoisyScene();
        var raw = T.Small(80, 50, 4); raw.Seed = 11;
        var dn = raw.Clone(); dn.Denoise = true;
        var reference = T.Small(80, 50, 192); reference.Seed = 99;

        var noisy = T.Render(scene, raw);
        var smooth = T.Render(scene, dn);
        var truth = T.Render(scene, reference);
        double mseNoisy = Mse(noisy, truth), mseSmooth = Mse(smooth, truth);
        Assert.True(mseSmooth < 0.5 * mseNoisy, $"denoiser did not reduce the error enough: {mseNoisy:G4} → {mseSmooth:G4}");

        // flat-region variance must drop: horizontal neighbour differences over the whole image
        double Rough(Image im) { double s = 0; for (int y = 0; y < im.Height; y++) for (int x = 1; x < im.Width; x++) { var a = im[x, y]; var b = im[x - 1, y]; s += Math.Abs(a.G - b.G); } return s; }
        Assert.True(Rough(smooth) < 0.7 * Rough(noisy), "denoised image is not smoother");

        // no brightness bias
        double m0 = T.MeanLum(noisy, 0, 0, 80, 50), m1 = T.MeanLum(smooth, 0, 0, 80, 50);
        Assert.Near(m0, m1, 0.03 * m0, $"mean shifted {m0:F4} → {m1:F4}");
        Assert.True(smooth.Pixels.All(float.IsFinite));
    }

    [Test]
    public static void DenoiserPreservesSilhouetteEdges()
    {
        // dark sphere on the bright studio: the edge must stay at least as sharp as a heavily sampled reference's AA edge
        var scene = new RenderScene { Environment = PhotoBoxEnvironment.Create("Soft Box Studio") };
        scene.Instances.Add(new RenderInstance(MeshBuilders.Sphere(15, 48, 24), MaterialLibrary.Get("ABS - Black Matte"), Mat4d.Translate(0, 0, 15)));
        scene.Camera = RenderCamera.Frame(scene.Bounds(), new Vec3d(0, 1, -0.3), 0.5, 1.6, 1.4);
        var st = T.Small(96, 60, 8, denoise: true);
        var img = T.Render(scene, st);
        // horizontal profile through the sphere centre: find the steepest luminance step
        int y = 30; double maxStep = 0; double inside = 0, outside = 0;
        for (int x = 1; x < 96; x++) maxStep = Math.Max(maxStep, Math.Abs(img[x, y].G - img[x - 1, y].G));
        inside = img[48, y].G; outside = img[2, y].G;
        Assert.True(outside - inside > 0.15, $"contrast between background and sphere too low ({outside:F3} vs {inside:F3})");
        Assert.True(maxStep > 0.35 * (outside - inside), $"silhouette edge smeared: max step {maxStep:F3} for contrast {(outside - inside):F3}");
    }

    [Test]
    public static void DenoiserIsDeterministicAndThreadIndependent()
    {
        var rgba = new float[24 * 16 * 4];
        var rnd = new Random(1);
        for (int i = 0; i < rgba.Length; i++) rgba[i] = (float)rnd.NextDouble();
        DenoiseGuide Guide()
        {
            int n = 24 * 16;
            var g = new DenoiseGuide
            {
                Width = 24, Height = 16, Normal = new float[n * 3], Albedo = new float[n * 3], Position = new float[n * 3], Coverage = new float[n], Variance = new float[n],
                Camera = CameraRig.Create(new RenderCamera(), Vec3d.Zero, 24, 16),
            };
            for (int i = 0; i < n; i++) { g.Normal[3 * i + 2] = 1; g.Albedo[3 * i] = 0.5f; g.Coverage[i] = 1; g.Variance[i] = 0.05f; g.Position[3 * i] = i % 24; g.Position[3 * i + 1] = i / 24; }
            return g;
        }
        var a = (float[])rgba.Clone(); var b = (float[])rgba.Clone();
        Denoiser.Filter(a, Guide(), 4, 1);
        Denoiser.Filter(b, Guide(), 4, 4);
        Assert.True(a.SequenceEqual(b));
        // a flat feature buffer with large variance must smooth heavily
        double Var(float[] x) { double m = 0; for (int i = 0; i < x.Length; i += 4) m += x[i]; m /= x.Length / 4; double s = 0; for (int i = 0; i < x.Length; i += 4) s += (x[i] - m) * (x[i] - m); return s / (x.Length / 4); }
        Assert.True(Var(a) < 0.25 * Var(rgba), $"variance {Var(rgba):F4} → {Var(a):F4}");
    }
}

public static class SurfaceDetailTests
{
    private static MaterialData Plain() => MaterialData.From(new PbrMaterial { BaseColor = new ColorRgba(0.2f, 0.2f, 0.2f), Roughness = 0.5f });

    [Test]
    public static void NormalMapTiltsAlongUAndImageUp()
    {
        // Triangle in z = 0 with u along +X and image-up (−v) along +Y.
        var v0 = Vector3.Zero; var v1 = Vector3.UnitX; var v2 = Vector3.UnitY;
        foreach (var (texel, expect) in new[] { ((byte)204, (byte)128, new Vector3(0.6f, 0, 0.8f)), ((byte)128, (byte)204, new Vector3(0, 0.6f, 0.8f)) }
                     .Select(x => ((x.Item1, x.Item2), x.Item3)))
        {
            var tex = new ImageTexture(new byte[] { texel.Item1, texel.Item2, 230, 255 }, 1, 1, srgb: false);
            var m = Plain();
            var detail = new SurfaceDetail
            {
                Uv = new float[] { 0, 1, 1, 1, 0, 0 },
                Maps = new MaterialMaps?[] { new MaterialMaps { Normal = tex, NormalScale = 1, BaseFactor = m.Base, RoughnessFactor = m.Roughness } },
            };
            var ns = Vector3.UnitZ;
            detail.Apply(0, 0, 1 / 3f, 1 / 3f, 1 / 3f, new Vector3(0.3f, 0.3f, 0), v0, v1, v2, Vector3.UnitZ, ref m, ref ns);
            Assert.True(Vector3.Distance(ns, Vector3.Normalize(expect)) < 0.02f, $"normal {ns}, expected {expect}");
        }
    }

    [Test]
    public static void DecalBlendsArtworkWhereOpaqueAndFacing()
    {
        // 2×1 artwork: opaque white on the left half, transparent on the right.
        var art = new ImageTexture(new byte[] { 255, 255, 255, 255, 255, 255, 255, 0 }, 2, 1) { WrapU = TextureWrap.Clamp, WrapV = TextureWrap.Clamp };
        // 20 × 10 decal centred at the origin on a +Z surface: u = 0.5 + x / 20, v = 0.5 − y / 10.
        var d = new DecalSampler(Vector3.Zero, Vector3.UnitX / 10f, Vector3.UnitY / 5f, Vector3.UnitZ, 1f, 0.05f, art,
            new Vector3(1, 0, 0), 1, 0.9f, 0, 0);
        var detail = new SurfaceDetail { TriInstance = new[] { 0 }, Decals = new[] { new[] { d } } };
        MaterialData Hit(Vector3 p, Vector3 n)
        {
            var m = Plain(); var ns = n;
            detail.Apply(0, 0, 1, 0, 0, p, Vector3.Zero, Vector3.UnitX, Vector3.UnitY, n, ref m, ref ns);
            return m;
        }
        var left = Hit(new Vector3(-6, 0, 0), Vector3.UnitZ);
        Assert.Near(1, left.Base.X, 1e-3); Assert.Near(0, left.Base.Y, 1e-3); Assert.Near(0.9, left.Roughness, 1e-3);
        Assert.Near(0.2, Hit(new Vector3(6, 0, 0), Vector3.UnitZ).Base.X, 1e-3);        // transparent half
        Assert.Near(0.2, Hit(new Vector3(-6, 0, -3), Vector3.UnitZ).Base.X, 1e-3);      // below the projection depth
        Assert.Near(0.2, Hit(new Vector3(-6, 0, 0), -Vector3.UnitZ).Base.X, 1e-3);     // facing away
        Assert.Near(0.2, Hit(new Vector3(-12, 0, 0), Vector3.UnitZ).Base.X, 1e-3);     // outside the rectangle
    }
}

public static class AlphaAndColourTests
{
    /// <summary>A 20 × 20 quad in z = 0 facing +Z with u along +X and image-up along +Y, seen from above in a white furnace.</summary>
    private static Image RenderQuad(PbrMaterial mat, bool vertexColours = false)
    {
        var mesh = new ShapeMesh();
        mesh.Faces.Add(new MeshFace { Kind = SurfaceKind.Plane, Name = "Quad" });
        var corners = new[] { (new Vec3d(-10, -10, 0), new Vec2d(0, 1)), (new Vec3d(10, -10, 0), new Vec2d(1, 1)), (new Vec3d(10, 10, 0), new Vec2d(1, 0)), (new Vec3d(-10, 10, 0), new Vec2d(0, 0)) };
        foreach (var (p, uv) in corners) { mesh.AddVertex(p, Vec3d.UnitZ); mesh.UVs.Add(uv); if (vertexColours) mesh.Colors.Add(new ColorRgba(1, 0, 0)); }
        mesh.AddTriangle(0, 1, 2, 0); mesh.AddTriangle(0, 2, 3, 0);
        var scene = new RenderScene { Environment = T.Furnace() };
        scene.Instances.Add(new RenderInstance(mesh, mat));
        scene.Camera = new RenderCamera { Position = new Vec3d(0, 0, 100), Target = Vec3d.Zero, Up = Vec3d.UnitY, Orthographic = true, OrthoHeight = 20 };
        using var tracer = new PathTracer(scene, new RenderSettings { Width = 32, Height = 32, SamplesPerPixel = 16, Denoise = false, MaxBounces = 2, Device = T.Device });
        return tracer.Render(CancellationToken.None);
    }

    private static float MeanG(Image img, int x0, int x1)
    {
        double s = 0; int n = 0;
        for (int y = 4; y < 28; y++) for (int x = x0; x < x1; x++) { s += img.Pixels[(y * img.Width + x) * 4 + 1]; n++; }
        return (float)(s / n);
    }

    [Test]
    public static void MaskCutsOutAndBlendLetsLightThrough()
    {
        // Left half of the artwork opaque, right half transparent.
        var art = new ImageTexture(new byte[] { 255, 255, 255, 255, 255, 255, 255, 0 }, 2, 1) { WrapU = TextureWrap.Clamp };
        var black = new PbrMaterial { BaseColor = new ColorRgba(0.02f, 0.02f, 0.02f), Roughness = 1, BaseColorTexture = art, AlphaMode = AlphaMode.Mask };
        var img = RenderQuad(black);
        Assert.True(MeanG(img, 3, 13) < 0.1f, $"opaque half dark: {MeanG(img, 3, 13)}");
        Assert.True(MeanG(img, 19, 29) > 0.9f, $"cut-out half shows the furnace: {MeanG(img, 19, 29)}");
        // Blend at 50 % coverage: about halfway between the surface and the background.
        var half = new PbrMaterial { BaseColor = new ColorRgba(0.02f, 0.02f, 0.02f, 0.5f), Roughness = 1, AlphaMode = AlphaMode.Blend };
        var b = MeanG(RenderQuad(half), 3, 29);
        Assert.True(b > 0.35f && b < 0.65f, $"half-covered quad: {b}");
        // Opaque mode ignores alpha.
        var opaque = new PbrMaterial { BaseColor = new ColorRgba(0.02f, 0.02f, 0.02f, 0.5f), Roughness = 1 };
        Assert.True(MeanG(RenderQuad(opaque), 3, 29) < 0.1f, "opaque ignores alpha");
    }

    [Test]
    public static void VertexColoursTintTheBaseColour()
    {
        var white = new PbrMaterial { BaseColor = new ColorRgba(0.8f, 0.8f, 0.8f), Roughness = 1 };
        var img = RenderQuad(white, vertexColours: true);
        double r = 0, g = 0;
        for (int i = 0; i < img.Pixels.Length; i += 4) { r += img.Pixels[i]; g += img.Pixels[i + 1]; }
        Assert.True(r > 3 * g, $"red vertex colours: r {r:F1} g {g:F1}");
    }
}
