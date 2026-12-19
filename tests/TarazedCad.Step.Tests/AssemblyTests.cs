using TarazedCad.Geometry;
using TarazedCad.Imaging;
using TarazedCad.Kernel;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

namespace TarazedCad.Step.Tests;

public static class AssemblyTests
{
    private static ImportedDocument Load(string f, TessellationOptions? o = null) => StepReader.Read(Ref.DataFile(f), o);

    [Test]
    public static void AssemblyStructure()
    {
        var doc = Load("assembly.step");
        Assert.Empty(doc.Warnings.Where(w => w.Contains("error", StringComparison.OrdinalIgnoreCase)));
        Assert.Equal(1, doc.Roots.Count);
        Assert.Equal("Fixture", doc.Roots[0].Name);
        var exp = Ref.Get("assembly.step").Instances;
        var got = Ref.Bodies(doc);
        Assert.Equal(exp.Count, got.Count, "body instance count: " + string.Join(" | ", got.Select(g => g.Path)));
        // every expected instance (path + world matrix) is matched by exactly one imported body
        var used = new HashSet<int>();
        foreach (var e in exp)
        {
            int idx = -1;
            for (int i = 0; i < got.Count && idx < 0; i++)
            {
                if (used.Contains(i) || got[i].Path != e.Path) continue;
                bool ok = true;
                for (int r = 0; r < 3 && ok; r++) for (int c = 0; c < 4 && ok; c++) ok = Math.Abs(got[i].World[r, c] - e.Matrix[r * 4 + c]) < 1e-3;
                if (ok) idx = i;
            }
            Assert.True(idx >= 0, $"no body for {e.Path} with matrix [{string.Join(",", e.Matrix.Select(x => x.ToString("0.###")))}]; got " + string.Join(" | ", got.Select(g => g.Path + "@" + g.World.Translation)));
            used.Add(idx);
            var b = got[idx].Body;
            Assert.RelNear(e.Volume, b.Mesh.Volume(), 0.02, $"{e.Path} volume");
            Assert.Equal(e.Faces, b.Mesh.Faces.Count, $"{e.Path} faces");
            Assert.Empty(b.Mesh.Validate());
            if (e.Color != null)
            {
                Assert.True(b.Color.HasValue, $"{e.Path}: colour");
                var (r, g, bl) = Ref.Srgb(b.Color!.Value);
                Assert.Near(e.Color[0], r, 0.01, $"{e.Path} R"); Assert.Near(e.Color[1], g, 0.01, $"{e.Path} G"); Assert.Near(e.Color[2], bl, 0.01, $"{e.Path} B");
            }
        }
    }

    [Test]
    public static void SharedPartsAreTessellatedOnce()
    {
        var doc = Load("assembly.step");
        var pegs = Ref.Bodies(doc).Where(b => b.Path.EndsWith("/Peg")).ToList();
        Assert.Equal(4, pegs.Count);
        Assert.Equal(1, pegs.Select(p => p.Body.Mesh).Distinct().Count(), "all Peg instances share one mesh object");
        var caps = Ref.Bodies(doc).Where(b => b.Path.EndsWith("/Cap")).ToList();
        Assert.Equal(2, caps.Count);
        Assert.Equal(1, caps.Select(p => p.Body.Mesh).Distinct().Count());
    }

    [Test]
    public static void NodeNames()
    {
        var doc = Load("assembly.step");
        var names = doc.Walk().Select(w => w.Node.Name).ToList();
        Assert.Equal(2, names.Count(n => n == "PegCap"));
        Assert.Equal(1, names.Count(n => n == "Plate"));
        Assert.Equal(4, names.Count(n => n == "Peg"));
        Assert.True(doc.Metadata.Count > 0, "header metadata");
    }

    private static Vec3d FaceCentroid(ShapeMesh m, int face)
    {
        Vec3d c = Vec3d.Zero; double a = 0;
        for (int t = 0; t < m.TriangleCount; t++)
        {
            if (m.TriangleFace[t] != face) continue;
            var (p, q, r) = m.Triangle(t);
            double ar = Vec3d.Cross(q - p, r - p).Length * 0.5;
            c += (p + q + r) / 3 * ar; a += ar;
        }
        return a > 0 ? c / a : Vec3d.Zero;
    }

    private static void CheckFaceColors(ImportedBody body, RefInstance exp, string what)
    {
        var withColor = Enumerable.Range(0, body.Mesh.Faces.Count).Where(i => body.Mesh.Faces[i].Color.HasValue).ToList();
        Assert.Equal(exp.FaceColors.Count, withColor.Count, $"{what}: number of coloured faces");
        foreach (var (centroid, color) in exp.FaceColors)
        {
            int best = withColor.OrderBy(i => (FaceCentroid(body.Mesh, i) - centroid).Length).First();
            Assert.Near(0, (FaceCentroid(body.Mesh, best) - centroid).Length, 0.3, $"{what}: coloured face position");
            var (r, g, b) = Ref.Srgb(body.Mesh.Faces[best].Color!.Value);
            Assert.Near(color[0], r, 0.01, what + " R"); Assert.Near(color[1], g, 0.01, what + " G"); Assert.Near(color[2], b, 0.01, what + " B");
        }
    }

    [Test]
    public static void FaceColorOnBoxWithHoles()
    {
        var doc = Load("box_hole.step");
        CheckFaceColors(Ref.Bodies(doc).Single().Body, Ref.Get("box_hole.step").Instances[0], "box_hole");
    }

    [Test]
    public static void FaceColorOnCap()
    {
        var doc = Load("assembly.step");
        var cap = Ref.Bodies(doc).First(b => b.Path.EndsWith("/Cap"));
        CheckFaceColors(cap.Body, Ref.Get("assembly.step").Instances.First(i => i.Path.EndsWith("/Cap")), "Cap");
        // the solid colour is the yellow one, the face colour is the blue override
        var (r, g, bl) = Ref.Srgb(cap.Body.Color!.Value);
        Assert.Near(0.95, r, 0.01); Assert.Near(0.85, g, 0.01); Assert.Near(0.2, bl, 0.01);
    }

    [Test]
    public static void InchScaling()
    {
        var doc = Load("inch_block.step");
        Assert.Equal("in", doc.SourceUnit);
        var m = Ref.Bodies(doc).Single().Body.Mesh;
        var bb = m.Bounds();
        var e = Ref.Get("inch_block.step").Instances[0];
        Assert.RelNear(e.Volume, m.Volume(), 5e-3);
        // bounding box dimensions are whole multiples of 25.4 mm / 2 (a 1 x 2 x 0.5 inch block with features inside)
        Assert.Near(25.4, bb.Size.X, 1e-6); Assert.Near(50.8, bb.Size.Y, 1e-6); Assert.Near(12.7, bb.Size.Z, 1e-6);
    }

    [Test]
    public static void MmFilesReportMm()
    {
        Assert.Equal("mm", Load("box.step").SourceUnit);
    }

    [Test]
    public static void FinerTessellationConvergesToExactVolume()
    {
        foreach (var f in new[] { "torus.step", "sphere.step", "cylinder.step", "revolve.step" })
        {
            var exp = Ref.Get(f).Instances[0];
            var coarse = Ref.Bodies(Load(f, TessellationOptions.Coarse)).Single().Body.Mesh;
            var def = Ref.Bodies(Load(f)).Single().Body.Mesh;
            var fine = Ref.Bodies(Load(f, TessellationOptions.Fine)).Single().Body.Mesh;
            Assert.Empty(fine.Validate());
            double ec = Math.Abs(coarse.Volume() - exp.Volume) / exp.Volume, ed = Math.Abs(def.Volume() - exp.Volume) / exp.Volume, ef = Math.Abs(fine.Volume() - exp.Volume) / exp.Volume;
            Assert.True(ef < 0.005, $"{f}: fine error {ef:P3}");
            Assert.True(ef <= ed + 1e-4 && ed <= ec + 1e-4, $"{f}: error should shrink with finer settings (coarse {ec:P3}, default {ed:P3}, fine {ef:P3})");
            Assert.True(fine.TriangleCount >= def.TriangleCount && def.TriangleCount >= coarse.TriangleCount, $"{f}: triangle counts {coarse.TriangleCount}/{def.TriangleCount}/{fine.TriangleCount}");
        }
    }

    [Test]
    public static void EdgesAreSharedBetweenFaces()
    {
        // watertightness: every mesh edge of the box/cylinder is used by exactly two triangles, no positional cracks
        foreach (var f in new[] { "box.step", "cylinder.step", "box_hole.step", "fillet_chamfer.step" })
        {
            var m = Ref.Bodies(Load(f)).Single().Body.Mesh;
            Assert.Empty(m.Validate(), f);
            var weld = new Dictionary<(long, long, long), int>();
            int Id(Vec3d p) { var k = ((long)Math.Round(p.X * 1e5), (long)Math.Round(p.Y * 1e5), (long)Math.Round(p.Z * 1e5)); if (!weld.TryGetValue(k, out int i)) weld[k] = i = weld.Count; return i; }
            var cnt = new Dictionary<(int, int), int>();
            for (int t = 0; t < m.TriangleCount; t++)
            {
                var (a, b, c) = m.Triangle(t); int ia = Id(a), ib = Id(b), ic = Id(c);
                foreach (var (u, v) in new[] { (ia, ib), (ib, ic), (ic, ia) }) { cnt.TryGetValue((u, v), out int n); cnt[(u, v)] = n + 1; }
            }
            int open = cnt.Count(kv => !cnt.ContainsKey((kv.Key.Item2, kv.Key.Item1)));
            Assert.Equal(0, open, $"{f}: {open} open half edges (cracks between faces)");
        }
    }

    [Test]
    public static void MissingFileThrowsMeaningfulError()
    {
        Assert.Throws<FileNotFoundException>(() => StepReader.Read(Path.Combine(Path.GetTempPath(), "does_not_exist_apex.step")));
    }

    [Test]
    public static void GarbageInputFailsCleanly()
    {
        var bytes = System.Text.Encoding.ASCII.GetBytes("this is not a step file");
        using var ms = new MemoryStream(bytes);
        var ex = Assert.Throws<InvalidDataException>(() => StepReader.Read(ms, "junk.step"));
        Assert.True(ex.Message.Length > 0);
    }

    [Test]
    public static void StreamAndPathAgree()
    {
        var path = Ref.DataFile("cylinder.step");
        var a = StepReader.Read(path);
        using var fs = File.OpenRead(path);
        var b = StepReader.Read(fs, "cylinder.step");
        Assert.Equal(a.BodyCount, b.BodyCount);
        Assert.Near(Ref.Bodies(a).Single().Body.Mesh.Volume(), Ref.Bodies(b).Single().Body.Mesh.Volume(), 1e-9);
    }

    [Test]
    public static void CancellationIsHonoured()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => StepReader.Read(Ref.DataFile("perf_plate.step"), null, null, cts.Token));
    }

    [Test]
    public static void ProgressReachesOne()
    {
        double last = 0; var prog = new Progress0(v => last = Math.Max(last, v));
        StepReader.Read(Ref.DataFile("perf_plate.step"), null, prog);
        Assert.Near(1.0, last, 1e-9);
    }

    private sealed class Progress0 : IProgress<double> { private readonly Action<double> _a; public Progress0(Action<double> a) { _a = a; } public void Report(double v) => _a(v); }

    [Test]
    public static void LargestFileTiming()
    {
        var file = Directory.GetFiles(Ref.DataDir, "*.step").OrderByDescending(f => new FileInfo(f).Length).First();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var doc = StepReader.Read(file);
        double t = sw.Elapsed.TotalSeconds;
        var mb = new FileInfo(file).Length / 1048576.0;
        int tris = Ref.Bodies(doc).Sum(b => b.Body.Mesh.TriangleCount);
        Console.WriteLine($"    [perf] {Path.GetFileName(file)}: {mb:F2} MB, {tris} triangles in {t:F3}s");
        Assert.True(t < 30, "largest reference file should read in well under 30 s");
    }
}
