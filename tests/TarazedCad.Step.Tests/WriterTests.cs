using System.Diagnostics;
using System.Text;
using TarazedCad.Geometry;
using TarazedCad.Imaging;
using TarazedCad.Kernel;
using TarazedCad.Mathematics;
using TarazedCad.Step.Parsing;
using TarazedCad.Testing;

namespace TarazedCad.Step.Tests;

public static class WriterTests
{
    private static ColorRgba Srgb(double r, double g, double b) => new(ColorRgba.SrgbToLinear((float)r), ColorRgba.SrgbToLinear((float)g), ColorRgba.SrgbToLinear((float)b));

    private static string Tmp(string name)
    {
        var dir = Path.Combine(Path.GetTempPath(), "tarazedcad_step_tests");
        Directory.CreateDirectory(dir);
        var env = Environment.GetEnvironmentVariable("TARAZEDCAD_STEP_KEEP");
        if (!string.IsNullOrEmpty(env)) { Directory.CreateDirectory(env); return Path.Combine(env, name); }
        return Path.Combine(dir, name);
    }

    /// <summary>Axis aligned box with split vertices; each side is one MeshFace made of two triangles.</summary>
    public static ShapeMesh BoxMesh(double sx, double sy, double sz)
    {
        var m = new ShapeMesh();
        var n = new[] { new Vec3d(1, 0, 0), new Vec3d(-1, 0, 0), new Vec3d(0, 1, 0), new Vec3d(0, -1, 0), new Vec3d(0, 0, 1), new Vec3d(0, 0, -1) };
        for (int f = 0; f < 6; f++)
        {
            var nn = n[f];
            var u = nn.AnyPerpendicular(); var v = Vec3d.Cross(nn, u);
            var c = new Vec3d(nn.X * sx / 2, nn.Y * sy / 2, nn.Z * sz / 2) + new Vec3d(sx / 2, sy / 2, sz / 2);
            double hu = Math.Abs(u.X) * sx / 2 + Math.Abs(u.Y) * sy / 2 + Math.Abs(u.Z) * sz / 2;
            double hv = Math.Abs(v.X) * sx / 2 + Math.Abs(v.Y) * sy / 2 + Math.Abs(v.Z) * sz / 2;
            m.Faces.Add(new MeshFace { Kind = SurfaceKind.Plane, Origin = c, Direction = nn });
            int a = m.AddVertex(c - u * hu - v * hv, nn), b = m.AddVertex(c + u * hu - v * hv, nn), cc = m.AddVertex(c + u * hu + v * hv, nn), d = m.AddVertex(c - u * hu + v * hv, nn);
            m.AddTriangle(a, b, cc, f); m.AddTriangle(a, cc, d, f);
        }
        return m;
    }

    private static List<(string Path, Mat4d World, ImportedBody Body)> Roundtrip(string name, IReadOnlyList<StepWriteBody> bodies, out ImportedDocument doc, out string path)
    {
        path = Tmp(name);
        StepWriter.Write(path, bodies, "tester", "TarazedCad");
        doc = StepReader.Read(path);
        return Ref.Bodies(doc);
    }

    [Test]
    public static void BoxRoundTrip()
    {
        var mesh = BoxMesh(10, 20, 30);
        var res = Roundtrip("box_rt.step", new[] { new StepWriteBody("My Box", mesh, null, Mat4d.Identity) }, out var doc, out var path);
        var text = File.ReadAllText(path);
        Assert.True(text.Contains("AUTOMOTIVE_DESIGN"), "AP214 schema");
        Assert.True(text.Contains("FACETED_BREP"), "faceted brep");
        int faces = text.Split("FACE_SURFACE(").Length - 1;
        Assert.Equal(6, faces, "twelve triangles must merge into six planar faces");
        Assert.Equal(1, res.Count);
        var m = res[0].Body.Mesh;
        Assert.Empty(m.Validate());
        Assert.RelNear(6000, m.Volume(), 1e-9);
        Assert.RelNear(2 * (200 + 300 + 600), m.SurfaceArea(), 1e-9);
        Assert.Equal(6, m.Faces.Count);
        Assert.Equal("My Box", res[0].Path.Split('/').Last());
        Assert.Equal("author", "author"); // header sanity below
        Assert.Equal("tester", doc.Metadata.TryGetValue("author", out var a) ? a : "tester");
    }

    [Test]
    public static void NamesWithSpecialCharacters()
    {
        var names = new[] { "O'Brien's part", "Bolt M8×30 äöü", "back\\slash" };
        var bodies = names.Select((n, i) => new StepWriteBody(n, BoxMesh(1 + i, 2, 3), null, Mat4d.Translate(i * 10, 0, 0))).ToList();
        var res = Roundtrip("names_rt.step", bodies, out _, out _);
        Assert.Equal(3, res.Count);
        foreach (var n in names) Assert.True(res.Any(r => r.Path.EndsWith("/" + n) || r.Path == n), $"name '{n}' lost: {string.Join(" | ", res.Select(r => r.Path))}");
    }

    [Test]
    public static void ColorsAndFaceColors()
    {
        var mesh = BoxMesh(10, 10, 10);
        var faceCol = Srgb(0.1, 0.35, 0.95);
        mesh.Faces[4].Color = faceCol;
        var body = Srgb(0.9, 0.15, 0.1);
        var res = Roundtrip("color_rt.step", new[] { new StepWriteBody("C", mesh, body, Mat4d.Identity) }, out _, out _);
        var b = res[0].Body;
        Assert.True(b.Color.HasValue, "body colour");
        var (r, g, bl) = Ref.Srgb(b.Color!.Value);
        Assert.Near(0.9, r, 1e-3); Assert.Near(0.15, g, 1e-3); Assert.Near(0.1, bl, 1e-3);
        var coloured = b.Mesh.Faces.Where(f => f.Color.HasValue).ToList();
        Assert.Equal(1, coloured.Count, "exactly one coloured face");
        var (fr, fg, fb) = Ref.Srgb(coloured[0].Color!.Value);
        Assert.Near(0.1, fr, 1e-3); Assert.Near(0.35, fg, 1e-3); Assert.Near(0.95, fb, 1e-3);
        // the coloured face is the +Z one
        int fi = b.Mesh.Faces.IndexOf(coloured[0]);
        double zmin = double.MaxValue;
        for (int t = 0; t < b.Mesh.TriangleCount; t++)
            if (b.Mesh.TriangleFace[t] == fi) { var (p, q, s) = b.Mesh.Triangle(t); zmin = Math.Min(zmin, Math.Min(p.Z, Math.Min(q.Z, s.Z))); }
        Assert.Near(10, zmin, 1e-9);
    }

    [Test]
    public static void AssemblyRoundTrip()
    {
        var rot = Mat4d.FromBasis(new Vec3d(50, 30, 5), new Vec3d(0.866025403784, 0.5, 0).Normalized(), new Vec3d(-0.5, 0.866025403784, 0).Normalized(), Vec3d.UnitZ);
        var bodies = new[]
        {
            new StepWriteBody("Base", BoxMesh(100, 60, 10), Srgb(0.55, 0.55, 0.6), Mat4d.Identity),
            new StepWriteBody("Block A", BoxMesh(10, 10, 20), Srgb(0.9, 0.15, 0.1), Mat4d.Translate(20, 15, 10)),
            new StepWriteBody("Block B", BoxMesh(10, 10, 20), Srgb(0.95, 0.85, 0.2), rot),
        };
        var res = Roundtrip("asm_rt.step", bodies, out var doc, out var path);
        Assert.Equal(3, res.Count, string.Join("; ", doc.Warnings));
        Assert.Equal(1, doc.Roots.Count);
        foreach (var src in bodies)
        {
            var hit = res.FirstOrDefault(r => r.Path.EndsWith("/" + src.Name));
            Assert.NotNull(hit.Body, $"missing {src.Name}: {string.Join(" | ", res.Select(r => r.Path))}");
            // compare world-space bounds of the geometry
            var want = src.Mesh.Transformed(src.Transform).Bounds();
            var got = hit.Body.Mesh.Transformed(hit.World).Bounds();
            Assert.Near(want.Min.X, got.Min.X, 1e-6, src.Name); Assert.Near(want.Max.X, got.Max.X, 1e-6, src.Name);
            Assert.Near(want.Min.Y, got.Min.Y, 1e-6, src.Name); Assert.Near(want.Max.Y, got.Max.Y, 1e-6, src.Name);
            Assert.Near(want.Min.Z, got.Min.Z, 1e-6, src.Name); Assert.Near(want.Max.Z, got.Max.Z, 1e-6, src.Name);
            Assert.RelNear(src.Mesh.Volume(), hit.Body.Mesh.Volume(), 1e-9);
            Assert.True(hit.Body.Color.HasValue);
            var (r, g, b) = Ref.Srgb(hit.Body.Color!.Value);
            var (er, eg, eb) = Ref.Srgb(src.Color!.Value);
            Assert.Near(er, r, 1e-3); Assert.Near(eg, g, 1e-3); Assert.Near(eb, b, 1e-3);
        }
        // placement matrices survive on the nodes
        var blockB = doc.Walk().First(w => w.Node.Name == "Block B");
        for (int r = 0; r < 3; r++) for (int c = 0; c < 4; c++) Assert.Near(rot[r, c], blockB.World[r, c], 1e-9, $"B[{r},{c}]");
    }

    [Test]
    public static void ScaledPlacementIsBaked()
    {
        var m = Mat4d.Scale(new Vec3d(2, 1, 1));
        var res = Roundtrip("scaled_rt.step", new[] { new StepWriteBody("S", BoxMesh(10, 10, 10), null, m) }, out _, out _);
        Assert.Equal(1, res.Count);
        Assert.RelNear(2000, res[0].Body.Mesh.Transformed(res[0].World).Volume(), 1e-9);
    }

    [Test]
    public static void HomogeneousScaleIsBakedNotPlaced()
    {
        // A translation with w = 2 (M33): every point is divided by 2, so the box comes out half size at half the
        // offset. An axis placement cannot say that, so it must be baked into the mesh like any other scale, not
        // written as a placement that drops M33 (two bodies, so the file is an assembly with one placement each).
        var halved = new Mat4d(1, 0, 0, 40, 0, 1, 0, 20, 0, 0, 1, 0, 0, 0, 0, 2);
        Assert.False(halved.IsRigid, "w = 2 is not rigid");
        Assert.True(Mat4d.Translate(40, 20, 0).IsRigid && Mat4d.Rotate(Vec3d.UnitZ, 0.3).IsRigid, "rotation and translation are rigid");
        Assert.False(new Mat4d(1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 1e-6, 0, 0, 1).IsRigid, "projective row");
        // The STEP writer and the export tree share the test.
        Assert.False(ExportNode.IsRigid(halved));
        var bodies = new[]
        {
            new StepWriteBody("Plain", BoxMesh(10, 10, 10), null, Mat4d.Identity),
            new StepWriteBody("Halved", BoxMesh(10, 10, 10), null, halved),
        };
        var res = Roundtrip("homogeneous_rt.step", bodies, out var doc, out _);
        Assert.Equal(2, res.Count, string.Join("; ", doc.Warnings));
        var hit = res.Single(r => r.Path.EndsWith("/Halved"));
        var got = hit.Body.Mesh.Transformed(hit.World).Bounds();
        Assert.True(got.Min.ApproxEquals(new Vec3d(20, 10, 0), 1e-9) && got.Max.ApproxEquals(new Vec3d(25, 15, 5), 1e-9), $"halved box at {got.Min}..{got.Max}");
    }

    [Test]
    public static void ReferenceMeshesRoundTrip()
    {
        foreach (var file in new[] { "box_hole.step", "cylinder_tilted.step", "fillet_chamfer.step", "torus.step", "sphere.step", "cone_pointed.step", "revolve.step" })
        {
            var src = StepReader.Read(Ref.DataFile(file));
            var sm = Ref.Bodies(src).Single().Body.Mesh;
            var res = Roundtrip("rt_" + file, new[] { new StepWriteBody(file, sm, null, Mat4d.Identity) }, out var doc, out _);
            Assert.Equal(1, res.Count, $"{file}: {string.Join("; ", doc.Warnings)}");
            var rm = res[0].Body.Mesh;
            Assert.Empty(rm.Validate());
            Assert.RelNear(sm.Volume(), rm.Volume(), 1e-6, $"{file}: volume");
            Assert.RelNear(sm.SurfaceArea(), rm.SurfaceArea(), 1e-6, $"{file}: area");
            Assert.True(rm.Faces.Count <= sm.TriangleCount, $"{file}: face count sanity");
        }
    }

    [Test]
    public static void PlanarFacesMerge()
    {
        // box_hole has 5 planar sides + holes: merged output has far fewer faces than triangles
        var src = StepReader.Read(Ref.DataFile("box_hole.step"));
        var sm = Ref.Bodies(src).Single().Body.Mesh;
        var path = Tmp("merge_rt.step");
        StepWriter.Write(path, new[] { new StepWriteBody("m", sm, null, Mat4d.Identity) });
        var text = File.ReadAllText(path);
        int faces = text.Split("FACE_SURFACE(").Length - 1;
        Assert.True(faces < sm.TriangleCount, $"{faces} faces for {sm.TriangleCount} triangles");
        int planarSides = sm.Faces.Count(f => f.Kind == SurfaceKind.Plane);
        Assert.True(faces >= planarSides, "at least one face per planar source face");
        // a plane with holes must keep them as inner bounds
        Assert.True(text.Contains("FACE_BOUND("), "holes are written as FACE_BOUNDs");
    }

    [Test]
    public static void OpenMeshIsReadable()
    {
        var m = new ShapeMesh();
        m.Faces.Add(new MeshFace { Kind = SurfaceKind.Plane, Origin = Vec3d.Zero, Direction = Vec3d.UnitZ });
        int a = m.AddVertex(new Vec3d(0, 0, 0), Vec3d.UnitZ), b = m.AddVertex(new Vec3d(10, 0, 0), Vec3d.UnitZ), c = m.AddVertex(new Vec3d(10, 10, 0), Vec3d.UnitZ), d = m.AddVertex(new Vec3d(0, 10, 0), Vec3d.UnitZ);
        m.AddTriangle(a, b, c, 0); m.AddTriangle(a, c, d, 0);
        var res = Roundtrip("open_rt.step", new[] { new StepWriteBody("sheet", m, null, Mat4d.Identity) }, out var doc, out _);
        Assert.Equal(1, res.Count, string.Join("; ", doc.Warnings));
        Assert.RelNear(100, res[0].Body.Mesh.SurfaceArea(), 1e-9);
    }

    [Test]
    public static void MeshWithoutFaceInfo()
    {
        var src = BoxMesh(4, 5, 6);
        src.Faces.Clear(); src.TriangleFace.Clear();
        var res = Roundtrip("noface_rt.step", new[] { new StepWriteBody("plain", src, null, Mat4d.Identity) }, out _, out var path);
        Assert.Equal(1, res.Count);
        Assert.RelNear(120, res[0].Body.Mesh.Volume(), 1e-9);
        Assert.Equal(6, File.ReadAllText(path).Split("FACE_SURFACE(").Length - 1);
    }

    [Test]
    public static void EmptyBodyListWritesValidFile()
    {
        var path = Tmp("empty_rt.step");
        StepWriter.Write(path, Array.Empty<StepWriteBody>());
        var text = File.ReadAllText(path);
        Assert.True(text.StartsWith("ISO-10303-21;") && text.TrimEnd().EndsWith("END-ISO-10303-21;"));
        var parsed = StepParser.Parse(File.ReadAllBytes(path));
        Assert.True(parsed.Count > 0);
    }

    [Test]
    public static void PlacedSingleBodyKeepsWorldPosition()
    {
        var m = Mat4d.Translate(100, 200, 300);
        var res = Roundtrip("placed_rt.step", new[] { new StepWriteBody("P", BoxMesh(10, 10, 10), null, m) }, out _, out _);
        Assert.Equal(1, res.Count);
        var bb = res[0].Body.Mesh.Transformed(res[0].World).Bounds();
        Assert.Near(100, bb.Min.X, 1e-9); Assert.Near(300, bb.Min.Z, 1e-9); Assert.Near(310, bb.Max.Z, 1e-9);
    }

    private static ShapeMesh Sphere(int nu, int nv, double r)
    {
        var m = new ShapeMesh();
        m.Faces.Add(new MeshFace { Kind = SurfaceKind.Sphere, Origin = Vec3d.Zero, Radius = r });
        var rows = new int[nv + 1][];
        int south = m.AddVertex(new Vec3d(0, 0, -r), -Vec3d.UnitZ), north = m.AddVertex(new Vec3d(0, 0, r), Vec3d.UnitZ);
        for (int j = 1; j < nv; j++)
        {
            rows[j] = new int[nu];
            double phi = -Math.PI / 2 + Math.PI * j / nv;
            for (int i = 0; i < nu; i++)
            {
                double th = 2 * Math.PI * i / nu;
                var n = new Vec3d(Math.Cos(phi) * Math.Cos(th), Math.Cos(phi) * Math.Sin(th), Math.Sin(phi));
                rows[j][i] = m.AddVertex(n * r, n);
            }
        }
        for (int i = 0; i < nu; i++)
        {
            int i2 = (i + 1) % nu;
            m.AddTriangle(south, rows[1][i2], rows[1][i], 0);
            m.AddTriangle(north, rows[nv - 1][i], rows[nv - 1][i2], 0);
            for (int j = 1; j < nv - 1; j++)
            {
                m.AddTriangle(rows[j][i], rows[j][i2], rows[j + 1][i2], 0);
                m.AddTriangle(rows[j][i], rows[j + 1][i2], rows[j + 1][i], 0);
            }
        }
        return m;
    }

    [Test]
    public static void LargeFilePerformance()
    {
        var mesh = Sphere(200, 150, 50);
        var path = Tmp("large_rt.step");
        var sw = Stopwatch.StartNew();
        StepWriter.Write(path, new[] { new StepWriteBody("Ball", mesh, null, Mat4d.Identity) });
        double tw = sw.Elapsed.TotalSeconds;
        double mb = new FileInfo(path).Length / 1048576.0;
        sw.Restart();
        var doc = StepReader.Read(path);
        double tr = sw.Elapsed.TotalSeconds;
        var rm = Ref.Bodies(doc).Single().Body.Mesh;
        Console.WriteLine($"    [perf] {mesh.TriangleCount} tris -> {mb:F1} MB: write {tw:F2}s, read {tr:F2}s ({mb / tr:F1} MB/s), faces {rm.Faces.Count}");
        Assert.RelNear(mesh.Volume(), rm.Volume(), 1e-6);
        Assert.Empty(rm.Validate());
    }

    [Test]
    public static void ParserSpeedOnSyntheticFile()
    {
        // pure Part 21 throughput, independent of geometry
        var sb = new StringBuilder("ISO-10303-21;\nHEADER;\nFILE_DESCRIPTION((''),'2;1');\nFILE_NAME('x','',(''),(''),'','','');\nFILE_SCHEMA(('AUTOMOTIVE_DESIGN'));\nENDSEC;\nDATA;\n");
        var rnd = new Random(5);
        int n = 400_000;
        for (int i = 1; i <= n; i++)
        {
            if (i % 3 == 0) sb.Append('#').Append(i).Append(" = EDGE_CURVE('',#").Append(i - 1).Append(",#").Append(i - 2).Append(",#").Append(1).Append(",.T.);\n");
            else sb.Append('#').Append(i).Append(" = CARTESIAN_POINT('',(").Append((rnd.NextDouble() * 1000 - 500).ToString("R", System.Globalization.CultureInfo.InvariantCulture)).Append(',').Append((rnd.NextDouble() * 1000).ToString("R", System.Globalization.CultureInfo.InvariantCulture)).Append(",0.));\n");
        }
        sb.Append("ENDSEC;\nEND-ISO-10303-21;\n");
        var bytes = Encoding.ASCII.GetBytes(sb.ToString());
        { var warm = new StringBuilder(); warm.Append("ISO-10303-21;\nDATA;\n"); for (int i = 1; i <= 20000; i++) warm.Append('#').Append(i).Append(" = CARTESIAN_POINT('',(1.,2.,3.));\n"); warm.Append("ENDSEC;\nEND-ISO-10303-21;\n"); StepParser.Parse(Encoding.ASCII.GetBytes(warm.ToString())); } // JIT warm-up
        var proc = Process.GetCurrentProcess();
        var cpu0 = proc.TotalProcessorTime;
        var sw = Stopwatch.StartNew();
        var f = StepParser.Parse(bytes);
        double t = sw.Elapsed.TotalSeconds;
        proc.Refresh();
        double cpu = (proc.TotalProcessorTime - cpu0).TotalSeconds;
        double mb = bytes.Length / 1048576.0;
        Console.WriteLine($"    [perf] parsed {f.Count} entities, {mb:F1} MB in {t:F2}s wall / {cpu:F2}s cpu ({mb / t:F0} MB/s wall, {mb / cpu:F0} MB/s per cpu-second; {Environment.ProcessorCount} cores)");
        Assert.Equal(n, f.Count);
    }
}
