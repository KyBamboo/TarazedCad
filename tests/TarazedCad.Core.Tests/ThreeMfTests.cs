using System.IO.Compression;
using System.Xml.Linq;
using TarazedCad.Core.Data;
using TarazedCad.Core.IO;
using TarazedCad.Core.Ops;
using TarazedCad.Core.Session;
using TarazedCad.Kernel;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>3MF export (closed, welded meshes in millimetres, one object per body) and 3D Print (file + slicer lookup).</summary>
public static class ThreeMfTests
{
    private static readonly XNamespace Ns = ThreeMf.CoreNamespace;

    private sealed record Parsed(string Unit, List<(string Name, List<Vec3d> Verts, List<(int A, int B, int C)> Tris, string? Color)> Objects, int BuildItems, HashSet<string> Entries);

    private static Parsed Read(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        var entries = zip.Entries.Select(e => e.FullName).ToHashSet();
        XDocument doc;
        using (var s = zip.GetEntry("3D/3dmodel.model")!.Open()) doc = XDocument.Load(s);
        var model = doc.Root!;
        var colors = model.Element(Ns + "resources")!.Element(Ns + "basematerials")?.Elements(Ns + "base").Select(b => (string?)b.Attribute("displaycolor")).ToList() ?? new();
        var objects = model.Element(Ns + "resources")!.Elements(Ns + "object").Select(o =>
        {
            var mesh = o.Element(Ns + "mesh")!;
            var verts = mesh.Element(Ns + "vertices")!.Elements(Ns + "vertex")
                .Select(v => new Vec3d((double)v.Attribute("x")!, (double)v.Attribute("y")!, (double)v.Attribute("z")!)).ToList();
            var tris = mesh.Element(Ns + "triangles")!.Elements(Ns + "triangle")
                .Select(t => ((int)t.Attribute("v1")!, (int)t.Attribute("v2")!, (int)t.Attribute("v3")!)).ToList();
            var pindex = (int?)o.Attribute("pindex");
            return ((string)o.Attribute("name")!, verts, tris, pindex is { } i && i < colors.Count ? colors[i] : null);
        }).ToList();
        return new Parsed((string)model.Attribute("unit")!, objects, model.Element(Ns + "build")!.Elements(Ns + "item").Count(), entries);
    }

    private static double SignedVolume(List<Vec3d> v, List<(int A, int B, int C)> tris) =>
        tris.Sum(t => Vec3d.Dot(v[t.A], Vec3d.Cross(v[t.B], v[t.C]))) / 6;

    private static string TempFile(string ext) => Path.Combine(Path.GetTempPath(), $"tarazed-3mf-{Guid.NewGuid():N}{ext}");

    [Test]
    public static void ExportWritesClosedMeshesInMillimetres()
    {
        Kernels.ForEach((s, name) =>
        {
            Kernels.Block(s, 30, 20, "10 mm");
            Kernels.Ok(s.Call("feature.cylinder", new Dictionary<string, object?> { ["diameter"] = "12 mm", ["height"] = "15 mm", ["center_x"] = "60 mm", ["operation"] = "NewBody" }), s);
            var path = TempFile(".3mf");
            try
            {
                Kernels.Ok(s.Call("export.file", new { FilePath = path }), s);
                var m = Read(path);
                Assert.True(m.Entries.SetEquals(new[] { "[Content_Types].xml", "_rels/.rels", "3D/3dmodel.model" }), $"[{name}] package parts: {string.Join(", ", m.Entries)}");
                Assert.Equal("millimeter", m.Unit);
                Assert.Equal(2, m.Objects.Count, $"[{name}] one object per body");
                Assert.Equal(2, m.BuildItems);
                foreach (var o in m.Objects)
                {
                    Assert.Equal(0, ThreeMf.OpenEdges(o.Tris), $"[{name}] {o.Name} is closed after welding");
                    Assert.True(SignedVolume(o.Verts, o.Tris) > 0, $"[{name}] {o.Name} is wound outward");
                    Assert.True(o.Color is { Length: 7 } c && c[0] == '#', $"[{name}] display colour {o.Color}");
                    Assert.True(o.Verts.Count < o.Tris.Count, $"[{name}] vertices are shared ({o.Verts.Count} for {o.Tris.Count} triangles)");
                }
                var total = m.Objects.Sum(o => SignedVolume(o.Verts, o.Tris));
                Assert.RelNear(30 * 20 * 10 + Math.PI * 36 * 15, total, 1e-2, $"[{name}] volume");
                var block = m.Objects.Select(o => o.Verts).Single(v => v.Max(p => p.X) < 40);
                Assert.Near(30, block.Max(p => p.X) - block.Min(p => p.X), 1e-6, $"[{name}] millimetres");
                Assert.Near(10, block.Max(p => p.Z) - block.Min(p => p.Z), 1e-6);
            }
            finally { File.Delete(path); }
        });
    }

    [Test]
    public static void WeldingSharesVerticesWithinTheTolerance()
    {
        using var s = new CadSession(KernelFactory.CreateMeshKernel());
        Kernels.Ok(s.Call("feature.box", new Dictionary<string, object?> { ["length"] = "10 mm", ["width"] = "10 mm", ["height"] = "10 mm" }), s);
        var mesh = s.Kernel.Tessellate(s.State.Bodies.Single().Shape!, new TessellationOptions());
        Assert.True(mesh.Positions.Count > 8, "the CAD mesh repeats corners per face");
        var (v, t) = ThreeMf.Weld(mesh, ThreeMf.WeldTolerance);
        Assert.Equal(8, v.Count);
        Assert.Equal(12, t.Count);
        Assert.Equal(0, ThreeMf.OpenEdges(t));
        // A corner nudged by less than the tolerance still welds; one moved 1 µm does not.
        var nudged = mesh.Clone();
        nudged.Positions[0] += new Vec3d(2e-5, 0, 0);
        Assert.Equal(8, ThreeMf.Weld(nudged, ThreeMf.WeldTolerance).Vertices.Count);
        var moved = mesh.Clone();
        moved.Positions[0] += new Vec3d(1e-3, 0, 0);
        var (mv, mt) = ThreeMf.Weld(moved, ThreeMf.WeldTolerance);
        Assert.Equal(9, mv.Count);
        Assert.True(ThreeMf.OpenEdges(mt) > 0, "a crack shows as open edges");
    }

    [Test]
    public static void ExportSelectedOnly()
    {
        using var s = new CadSession(KernelFactory.CreateMeshKernel());
        Kernels.Block(s, 30, 20, "10 mm");
        Kernels.Ok(s.Call("feature.cylinder", new Dictionary<string, object?> { ["diameter"] = "12 mm", ["height"] = "15 mm", ["center_x"] = "60 mm", ["operation"] = "NewBody" }), s);
        var cyl = s.State.Bodies[1].Key;
        s.Selection.Set(new SelItem(SelKind.Body, cyl));
        var path = TempFile(".3mf");
        try
        {
            Kernels.Ok(s.Call("export.file", new { FilePath = path, SelectedOnly = true }), s);
            var m = Read(path);
            Assert.Equal(1, m.Objects.Count);
            Assert.RelNear(Math.PI * 36 * 15, SignedVolume(m.Objects[0].Verts, m.Objects[0].Tris), 1e-2);
        }
        finally { File.Delete(path); }
    }

    [Test]
    public static void ThreeDPrintWritesTheSelectedBodyNamedAfterIt()
    {
        using var s = new CadSession(KernelFactory.CreateMeshKernel());
        Kernels.Block(s, 30, 20, "10 mm");
        Kernels.Ok(s.Call("feature.cylinder", new Dictionary<string, object?> { ["diameter"] = "12 mm", ["height"] = "15 mm", ["center_x"] = "60 mm", ["operation"] = "NewBody" }), s);
        var cyl = s.State.Bodies[1];
        s.Selection.Set(new SelItem(SelKind.Body, cyl.Key));
        var op = new ThreeDPrintOp { OpenInSlicer = false };
        Assert.Equal(OpStatus.Finished, op.Execute(new OpContext(s)));
        try
        {
            Assert.True(op.WrittenPath != null && File.Exists(op.WrittenPath), op.WrittenPath ?? "(none)");
            Assert.Equal(cyl.DefaultName + ".3mf", Path.GetFileName(op.WrittenPath!));
            Assert.True(op.WrittenPath!.Contains("3D Print"), "in the temporary 3D Print folder");
            var m = Read(op.WrittenPath);
            Assert.Equal(1, m.Objects.Count);
            Assert.Equal(cyl.DefaultName, m.Objects[0].Name);
            Assert.Equal(0, ThreeMf.OpenEdges(m.Objects[0].Tris));
            // Nothing selected: every visible body, named after the design.
            s.Selection.Clear();
            var all = new ThreeDPrintOp { OpenInSlicer = false };
            Assert.Equal(OpStatus.Finished, all.Execute(new OpContext(s)));
            Assert.Equal(2, Read(all.WrittenPath!).Objects.Count);
            Assert.Equal(s.Doc.Name + ".3mf", Path.GetFileName(all.WrittenPath!));
            File.Delete(all.WrittenPath!);
        }
        finally { if (op.WrittenPath != null) File.Delete(op.WrittenPath); }
    }

    [Test]
    public static void SlicerLookupOrderAndPreference()
    {
        var root = Path.Combine(Path.GetTempPath(), $"tarazed-slicers-{Guid.NewGuid():N}");
        void Touch(string rel) { var p = Path.Combine(root, rel); Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllText(p, ""); }
        try
        {
            Touch("Prusa3D/PrusaSlicer/prusa-slicer.exe");
            Touch("UltiMaker Cura 5.7.0/UltiMaker-Cura.exe");
            Touch("UltiMaker Cura 5.8.1/UltiMaker-Cura.exe");
            var found = Slicers.FindInFolders(new[] { root });
            Assert.Equal("PrusaSlicer,UltiMaker Cura", string.Join(",", found.Select(f => f.Name)));
            Assert.True(found[1].Path.Contains("5.8.1"), $"the newest Cura: {found[1].Path}");
            Touch("OrcaSlicer/orca-slicer.exe");
            found = Slicers.FindInFolders(new[] { Path.Combine(root, "missing"), root });
            Assert.Equal("OrcaSlicer", found[0].Name);
            Assert.Equal("OrcaSlicer", Slicers.Resolve("", found, out _)!.Name);
            // A preference wins, and a known program keeps its name.
            var cura = found.Single(f => f.Name == "UltiMaker Cura").Path;
            Assert.Equal("UltiMaker Cura", Slicers.Resolve($"\"{cura}\"", found, out _)!.Name);
            Assert.True(Slicers.Resolve(Path.Combine(root, "nope.exe"), found, out var problem) == null && problem!.Contains("not found"), problem ?? "");
            Assert.True(Slicers.Resolve("", new List<SlicerApp>(), out problem) == null && problem!.Contains("No slicer found"), problem ?? "");
            // Linux: commands on the PATH.
            Touch("bin/prusa-slicer");
            Assert.Equal("PrusaSlicer", Slicers.FindOnPath(new[] { Path.Combine(root, "bin") }).Single().Name);
        }
        finally { Directory.Delete(root, true); }
    }
}
