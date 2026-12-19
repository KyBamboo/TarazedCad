using TarazedCad.Core.Data;
using TarazedCad.Core.Features;
using TarazedCad.Core.Session;
using TarazedCad.Kernel;
using TarazedCad.Testing;

/// <summary>
/// An inserted file sits under one component named after the file; deleting the insert (or that component) takes its
/// components and bodies along, and empty imported components left by older versions are cleaned up.
/// </summary>
public static class ImportTreeTests
{
    /// <summary>Exports two boxes to STEP and inserts the file into a new design.</summary>
    private static string InsertTwoBoxes(CadSession s, string name)
    {
        Kernels.Ok(s.Call("feature.box", new Dictionary<string, object?> { ["length"] = "10 mm" }), s);
        Kernels.Ok(s.Call("feature.box", new Dictionary<string, object?> { ["x"] = "40 mm", ["operation"] = "NewBody" }), s);
        var path = Path.Combine(Path.GetTempPath(), $"Bracket-{name}-{Guid.NewGuid():N}.step");
        Kernels.Ok(s.Call("export.file", new { FilePath = path }), s);
        s.New();
        try { Kernels.Ok(s.Call("insert.file", new { FilePath = path }), s); }
        finally { File.Delete(path); }
        return Path.GetFileNameWithoutExtension(path);
    }

    [Test]
    public static void InsertedFileIsOneComponentNamedAfterTheFile()
    {
        Kernels.ForEach((s, name) =>
        {
            var stem = InsertTwoBoxes(s, name);
            var top = s.Doc.Components.Where(c => c.ParentId == s.Doc.Root.Id).ToList();
            Assert.Equal(1, top.Count, $"one top-level component, got {string.Join(", ", top.Select(c => c.Name))}");
            Assert.Equal(stem, top[0].Name);
            var tree = ComponentTree.Subtree(s.Doc, top[0].Id);
            Assert.Equal(2, s.State.Bodies.Count);
            Assert.True(s.State.Bodies.All(b => tree.Contains(b.ComponentId)), "every body is under the file's component");
        });
    }

    [Test]
    public static void DeletingTheInsertTakesItsComponents()
    {
        Kernels.ForEach((s, name) =>
        {
            InsertTwoBoxes(s, name);
            var imp = s.Doc.Features.OfType<ImportFeature>().Single();
            Kernels.Ok(s.Call("timeline.delete_feature", new { Feature = imp.Id }), s);
            Assert.Equal(1, s.Doc.Components.Count, $"only the root is left: {string.Join(", ", s.Doc.Components.Select(c => c.Name))}");
            Assert.Equal(0, s.State.Bodies.Count);
        });
    }

    [Test]
    public static void DeletingTheFileComponentDeletesTheInsert()
    {
        Kernels.ForEach((s, name) =>
        {
            InsertTwoBoxes(s, name);
            var file = s.Doc.Components.Single(c => c.ParentId == s.Doc.Root.Id);
            s.Selection.Set(new SelItem(SelKind.Component, file.Id));
            Kernels.Ok(s.Call("body.delete"), s); // the Delete key
            Assert.Equal(0, s.Doc.Features.Count, "the insert left the timeline");
            Assert.Equal(1, s.Doc.Components.Count);
            Assert.Equal(0, s.State.Bodies.Count);
        });
    }

    [Test]
    public static void DeletingAPartOfAnInsertRemovesOnlyThatPart()
    {
        using var s = new CadSession(KernelFactory.CreateMeshKernel());
        InsertTwoBoxes(s, "mesh");
        // The mesh kernel writes each body as its own part: File ▸ Body1, Body2.
        var part = s.Doc.Components.First(c => c.Name == "Body2");
        var keep = s.State.Bodies.Single(b => b.ComponentId != part.Id).Key;
        Kernels.Ok(s.Call("component.delete", new Dictionary<string, object?> { ["components"] = new List<string> { part.Id } }), s);
        Assert.Null(s.Doc.FindComponent(part.Id));
        Assert.Equal(1, s.State.Bodies.Count);
        Assert.Equal(keep, s.State.Bodies.Single().Key);
        Assert.Equal(1, s.Doc.Features.OfType<ImportFeature>().Count());
    }

    [Test]
    public static void MeshFilesGetAComponentToo()
    {
        using var s = new CadSession(KernelFactory.CreateMeshKernel());
        Kernels.Ok(s.Call("feature.sphere", new Dictionary<string, object?> { ["diameter"] = "20 mm" }), s);
        var path = Path.Combine(Path.GetTempPath(), $"Knob-{Guid.NewGuid():N}.stl");
        try
        {
            Kernels.Ok(s.Call("export.file", new { FilePath = path }), s);
            s.New();
            Kernels.Ok(s.Call("insert.file", new { FilePath = path }), s);
        }
        finally { File.Delete(path); }
        var comp = s.Doc.Components.Single(c => c.ParentId == s.Doc.Root.Id);
        Assert.Equal(Path.GetFileNameWithoutExtension(path), comp.Name);
        Assert.Equal(comp.Id, s.State.Bodies.Single().ComponentId);
    }

    [Test]
    public static void ImportedMeshBodiesFollowTheTessellationSettings()
    {
        // The mesh kernel reads STEP into triangle meshes, made with the session's tessellation options; a finer setting
        // must re-read the file rather than reuse the first import's triangles.
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !File.Exists(Path.Combine(d.FullName, "testdata", "step", "cylinder.step"))) d = d.Parent;
        Assert.NotNull(d, "testdata/step/cylinder.step");
        using var s = new CadSession(KernelFactory.CreateMeshKernel());
        Kernels.Ok(s.Call("insert.file", new { FilePath = Path.Combine(d!.FullName, "testdata", "step", "cylinder.step") }), s);
        int Triangles() => s.State.Bodies.Sum(b => b.Mesh(s.Kernel, s.Evaluator.Tessellation).TriangleCount);
        var coarse = Triangles();
        s.Evaluator.Tessellation = new TessellationOptions { LinearDeflection = 0.002, AngularDeflection = 0.05 };
        s.Recompute();
        var fine = Triangles();
        Assert.True(fine > coarse, $"finer tessellation: {fine} triangles, was {coarse}");
        s.Evaluator.Tessellation = TessellationOptions.Default;
        s.Recompute();
        Assert.Equal(coarse, Triangles());
    }

    [Test]
    public static void EmptyImportedComponentsAreCleanedUp()
    {
        var doc = new Document();
        doc.Components.Add(new ComponentData { Id = "c1", Name = "Body1", ParentId = "root", IsImported = true });
        doc.Components.Add(new ComponentData { Id = "c2", Name = "Body2", ParentId = "root", IsImported = true });
        doc.Components.Add(new ComponentData { Id = "c3", Name = "Mine", ParentId = "c2" });
        doc.Components.Add(new ComponentData { Id = "c4", Name = "Bolt", ParentId = "root", IsImported = true });
        doc.Features.Add(new ImportFeature { Id = "f1", NodeComponents = { ["0"] = "c4" } });
        Assert.Equal(2, ComponentTree.PruneOrphans(doc));
        Assert.Equal("root,c3,c4", string.Join(",", doc.Components.Select(c => c.Id)));
        Assert.Equal("root", doc.FindComponent("c3")!.ParentId);
    }
}
