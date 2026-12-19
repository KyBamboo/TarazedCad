using TarazedCad.Core.Data;
using TarazedCad.Core.Eval;
using TarazedCad.Core.Features;
using TarazedCad.Core.Ops;
using TarazedCad.Core.Scripting;
using TarazedCad.Core.Serialization;
using TarazedCad.Core.Session;
using TarazedCad.Testing;

/// <summary>Configurations (design variants): table, switching, edit routing, undo, files, batch export, validation.</summary>
public static class ConfigurationTests
{
    private static Dictionary<string, object?> A(params (string Key, object? Value)[] kv) => kv.ToDictionary(x => x.Key, x => x.Value);
    private static void Ok(OpStatus st, CadSession s) => Kernels.Ok(st, s);

    /// <summary>Housing box L×40×20 with a Ø10 bore cut through it, plus a separate 10 mm cube "Tab" at x = 200.</summary>
    private static void Model(CadSession s)
    {
        Ok(s.Call("param.add", A(("name", "L"), ("expression", "100 mm"))), s);
        Ok(s.Call("feature.box", A(("length", "L"), ("width", "40 mm"), ("height", "20 mm"), ("name", "Housing"))), s);
        Ok(s.Call("feature.cylinder", A(("diameter", "10 mm"), ("height", "30 mm"), ("operation", "Cut"), ("name", "Bore"))), s);
        Ok(s.Call("feature.box", A(("center_x", "200 mm"), ("length", "10 mm"), ("width", "10 mm"), ("height", "10 mm"), ("name", "Tab"))), s);
        Assert.Empty(s.Doc.Features.Where(f => f.Health == FeatureHealth.Error).Select(f => f.Name + ": " + f.HealthMessage));
    }

    /// <summary>Expected volume of <see cref="Model"/> for a length, width and whether the bore is cut.</summary>
    private static double V(double l, double w = 40, bool bore = true) => l * w * 20 - (bore ? Math.PI * 25 * 20 : 0) + 1000;
    private static double Tol(string kernel) => kernel == "mesh" ? 3e-3 : 1e-6;

    /// <summary>S-Band (L = 120, part TX-S) and C-Band (L = 80, part TX-C), L configured.</summary>
    private static void Bands(CadSession s)
    {
        Ok(s.Call("config.add", A(("name", "S-Band"), ("part_number", "TX-S"), ("description", "2200-2400 MHz"))), s);
        Ok(s.Call("config.add", A(("name", "C-Band"), ("part_number", "TX-C"))), s);
        Ok(s.Call("config.add_column", A(("kind", "parameter"), ("target", "L"))), s);
        Ok(s.Call("config.set_cell", A(("config", "S-Band"), ("column", "L"), ("value", "120 mm"))), s);
        Ok(s.Call("config.set_cell", A(("config", "C-Band"), ("column", "L"), ("value", "80"))), s);
    }

    private static string DesignJson(CadSession s) => Json.Serialize(new { s.Doc.Parameters, s.Doc.Features, s.Doc.Bodies, s.Doc.Metadata, s.Doc.Components }, compact: true);
    private static string LExpr(CadSession s) => s.Doc.Parameters.Single(p => p.Name == "L").Expression;
    private static ConfigurationTable Table(CadSession s) => s.Doc.Configurations!;

    [Test]
    public static void DocumentsWithoutConfigurationsSerializeAsBefore()
    {
        Assert.False(Json.Serialize(new Document(), compact: true).Contains("Configurations"));
        using var s = new CadSession(KernelFactory.CreateMeshKernel());
        Model(s);
        // Listing and checking do not create a table.
        Ok(s.Call("config.list"), s);
        Assert.Null(s.Doc.Configurations);
        Assert.False(s.Snapshot().Contains("Configurations"));
    }

    [Test]
    public static void ParameterColumnChangesGeometryAndSwitchingBackIsExact() => Kernels.ForEach((s, kernel) =>
    {
        Model(s);
        var v0 = Kernels.Volume(s);
        var json0 = DesignJson(s);
        Assert.RelNear(V(100), v0, Tol(kernel));
        Bands(s);
        Assert.Equal(json0, DesignJson(s), "defining configurations changed the base design");
        Ok(s.Call("config.activate", A(("config", "S-Band"))), s);
        Assert.Equal("120 mm", LExpr(s));
        Assert.RelNear(V(120), Kernels.Volume(s), Tol(kernel));
        Assert.Equal("S-Band", Table(s).ActiveName);
        Ok(s.Call("config.activate", A(("config", "C-Band"))), s);
        Assert.Equal("80", LExpr(s));
        Assert.RelNear(V(80), Kernels.Volume(s), Tol(kernel));
        // Back to the base design: the document is exactly as before and every feature comes from the cache.
        Ok(s.Call("config.activate", A(("config", "Default"))), s);
        Assert.Equal(json0, DesignJson(s));
        Assert.Equal(v0, Kernels.Volume(s), "volume after switching back differs");
        Assert.Equal(0, s.Result!.Recomputed);
        Ok(s.Call("config.activate", A(("config", "S-Band"))), s);
        Assert.Equal(0, s.Result!.Recomputed);
        Assert.True(s.Result.Statuses.All(st => st.FromCache), "switching to a visited configuration recomputed features");
        Assert.RelNear(V(120), Kernels.Volume(s), Tol(kernel));
        Assert.Empty(Table(s).Base.Keys.Where(k => k != "@PartNumber" && k != "@Description" && Table(s).Columns.All(c => c.Id != k)));
    });

    [Test]
    public static void SuppressionColumnTogglesAFeature() => Kernels.ForEach((s, kernel) =>
    {
        Model(s);
        Bands(s);
        Ok(s.Call("config.add_column", A(("kind", "suppression"), ("target", "Bore"))), s);
        Ok(s.Call("config.set_cell", A(("config", "C-Band"), ("column", "Bore.suppressed"), ("value", "S"))), s);
        Assert.Equal("suppressed", Table(s).FindRow("C-Band")!.Cells.Values.Last());
        Ok(s.Call("config.activate", A(("config", "C-Band"))), s);
        var bore = s.Doc.Features.Single(f => f.Name == "Bore");
        Assert.True(bore.Suppressed);
        Assert.Equal(FeatureHealth.Suppressed, bore.Health);
        Assert.RelNear(V(80, bore: false), Kernels.Volume(s), 1e-6);
        Ok(s.Call("config.activate", A(("config", "S-Band"))), s);
        Assert.False(bore.Suppressed);
        Assert.RelNear(V(120), Kernels.Volume(s), Tol(kernel));
        // Bad values are refused with a message instead of being stored.
        Assert.Equal(OpStatus.Cancelled, s.Call("config.set_cell", A(("config", "C-Band"), ("column", "Bore.suppressed"), ("value", "maybe"))));
        Assert.Equal("suppressed", ConfigEngine.Cell(Table(s).FindRow("C-Band")!, ConfigEngine.ResolveColumn(s.Doc, "Bore.suppressed")!));
    });

    [Test]
    public static void EnumPropertyColumnSwitchesHoleType() => Kernels.ForEach((s, kernel) =>
    {
        Ok(s.Call("feature.box", A(("length", "40 mm"), ("width", "30 mm"), ("height", "20 mm"))), s);
        Ok(s.Call("sketch.create", new { Plane = "XY" }), s);
        Ok(s.Call("sketch.point", new { X = 0.0, Y = 0.0 }), s);
        var sk = s.ActiveSketchId!;
        Ok(s.Call("sketch.finish"), s);
        Ok(s.Call("feature.hole", A(("point_sketch", sk), ("diameter", "6 mm"), ("extent", "ThroughAll"), ("flip", true), ("name", "Mount Hole"))), s);
        var simple = Kernels.Volume(s);
        Assert.RelNear(40 * 30 * 20 - Math.PI * 9 * 20, simple, Tol(kernel));
        Ok(s.Call("config.add", A(("name", "Counterbored"))), s);
        Ok(s.Call("config.add", A(("name", "Countersunk"))), s);
        Ok(s.Call("config.add_column", A(("kind", "property"), ("target", "Mount Hole"), ("property", "type"))), s);
        Ok(s.Call("config.set_cell", A(("config", "Counterbored"), ("column", "Mount Hole.type"), ("value", "counterbore"))), s);
        Ok(s.Call("config.set_cell", A(("config", "Countersunk"), ("column", "Mount Hole · Hole Type"), ("value", "Countersink"))), s);
        Assert.Equal(OpStatus.Cancelled, s.Call("config.set_cell", A(("config", "Countersunk"), ("column", "Mount Hole.type"), ("value", "Spiral"))));
        Ok(s.Call("config.activate", A(("config", "Counterbored"))), s);
        var hole = s.Doc.Features.OfType<HoleFeature>().Single();
        Assert.Equal(HoleType.Counterbore, hole.Type);
        var cb = Kernels.Volume(s);
        // Counterbore Ø11 × 6 deep, then Ø6 for the remaining 14 mm.
        Assert.RelNear(40 * 30 * 20 - Math.PI * 5.5 * 5.5 * 6 - Math.PI * 9 * 14, cb, kernel == "mesh" ? 5e-3 : 1e-5);
        Ok(s.Call("config.activate", A(("config", "Countersunk"))), s);
        Assert.Equal(HoleType.Countersink, hole.Type);
        var cs = Kernels.Volume(s);
        Assert.True(cs < simple && Math.Abs(cs - cb) > 1, $"countersink volume {cs} vs counterbore {cb}, simple {simple}");
        Ok(s.Call("config.activate", A(("config", "Default"))), s);
        Assert.Equal(HoleType.Simple, hole.Type);
        Assert.Equal(simple, Kernels.Volume(s));
    });

    [Test]
    public static void AppearanceAndVisibilityColumns()
    {
        using var s = new CadSession(KernelFactory.CreateMeshKernel());
        Model(s);
        var housing = s.State.Bodies[0].Key;
        var tab = s.State.Bodies[1].Key;
        Assert.False(s.Doc.Bodies.ContainsKey(housing));
        var json0 = DesignJson(s);
        Ok(s.Call("config.add", A(("name", "Blue"))), s);
        Ok(s.Call("config.add_column", A(("kind", "appearance"), ("target", "Body1"))), s);
        Ok(s.Call("config.add_column", A(("kind", "visibility"), ("target", tab))), s);
        Assert.Equal(OpStatus.Cancelled, s.Call("config.set_cell", A(("config", "Blue"), ("column", "Body1.appearance"), ("value", "unobtainium"))));
        Ok(s.Call("config.set_cell", A(("config", "Blue"), ("column", "Body1.appearance"), ("value", "anodized blue"))), s);
        Ok(s.Call("config.set_cell", A(("config", "Blue"), ("column", "Body2.visible"), ("value", "hide"))), s);
        Ok(s.Call("config.activate", A(("config", "Blue"))), s);
        Assert.Equal("Aluminum - Anodized Blue", s.Doc.Bodies[housing].Material);
        Assert.Equal("Aluminum - Anodized Blue", TarazedCad.Core.RenderBridge.RenderService.MaterialFor(s.Doc, s.State.Body(housing)!).Name);
        Assert.False(ExportOp.BodyIsVisible(s.Doc, s.State.Body(tab)!));
        Ok(s.Call("config.activate", A(("config", "Default"))), s);
        Assert.Equal(json0, DesignJson(s), "base appearance/visibility not restored exactly");
        Assert.True(ExportOp.BodyIsVisible(s.Doc, s.State.Body(tab)!));
        // A base appearance set later is kept for the base design and for configurations that inherit it.
        Ok(s.Call("body.appearance", A(("bodies", new List<string> { housing }), ("material", "Brass"))), s);
        Ok(s.Call("config.add", A(("name", "Plain"))), s);
        Ok(s.Call("config.activate", A(("config", "Plain"))), s);
        Assert.Equal("Brass", s.Doc.Bodies[housing].Material);
        Ok(s.Call("config.activate", A(("config", "Blue"))), s);
        Assert.Equal("Aluminum - Anodized Blue", s.Doc.Bodies[housing].Material);
        Ok(s.Call("config.activate", A(("config", "Default"))), s);
        Assert.Equal("Brass", s.Doc.Bodies[housing].Material);
    }

    [Test]
    public static void EditsWhileActiveGoToTheConfiguredCellOrTheBaseDesign() => Kernels.ForEach((s, kernel) =>
    {
        Model(s);
        Bands(s);
        Ok(s.Call("config.activate", A(("config", "S-Band"))), s);
        // L has a column: the edit is stored in S-Band; the base design keeps 100 mm.
        Ok(s.Call("param.set", A(("name", "L"), ("expression", "130 mm"))), s);
        Assert.Equal(1, s.LastConfigurationCaptures.Count);
        Assert.Equal("130 mm", Table(s).FindRow("S-Band")!.Cells.Values.Single());
        Assert.RelNear(V(130), Kernels.Volume(s), Tol(kernel));
        // The housing width has no column: a base-design edit that every configuration inherits.
        var width = ((BoxFeature)s.Doc.Features.Single(f => f.Name == "Housing")).Width.ParamName!;
        Ok(s.Call("param.set", A(("name", width), ("expression", "50 mm"))), s);
        Assert.Equal(0, s.LastConfigurationCaptures.Count);
        Ok(s.Call("timeline.suppress", A(("feature", "Bore"), ("suppress", true))), s);
        Assert.RelNear(V(130, 50, bore: false), Kernels.Volume(s), 1e-6);
        Ok(s.Call("config.activate", A(("config", "Default"))), s);
        Assert.Equal("100 mm", LExpr(s));
        Assert.RelNear(V(100, 50, bore: false), Kernels.Volume(s), 1e-6);
        Ok(s.Call("config.activate", A(("config", "C-Band"))), s);
        Assert.RelNear(V(80, 50, bore: false), Kernels.Volume(s), 1e-6);
        // An item with a column but no value in the active configuration: the edit creates that configuration's cell.
        Ok(s.Call("config.add_column", A(("kind", "suppression"), ("target", "Bore"))), s);
        Ok(s.Call("timeline.suppress", A(("feature", "Bore"), ("suppress", false))), s);
        Assert.Equal("unsuppressed", ConfigEngine.Cell(Table(s).FindRow("C-Band")!, ConfigEngine.ResolveColumn(s.Doc, "Bore.suppressed")!));
        Assert.RelNear(V(80, 50), Kernels.Volume(s), Tol(kernel));
        Ok(s.Call("config.activate", A(("config", "Default"))), s);
        Assert.True(s.Doc.Features.Single(f => f.Name == "Bore").Suppressed, "base suppression changed by a configured edit");
        // A cell that can no longer be applied (here: an invalid choice written by hand) stays as typed instead of being
        // overwritten with the base value by the next edit.
        var bad = Table(s).FindRow("C-Band")!;
        var boreCol = ConfigEngine.ResolveColumn(s.Doc, "Bore.suppressed")!;
        bad.Cells[boreCol.Id] = "sometimes";
        Assert.True(ConfigEngine.Activate(s.Doc, bad).ContainsKey(boreCol.Id));
        Assert.Empty(ConfigEngine.CaptureEdits(s.Doc).Select(c => c.Column.Id));
        Assert.Equal("sometimes", bad.Cells[boreCol.Id]);
        bad.Cells[boreCol.Id] = "unsuppressed";
        ConfigEngine.Activate(s.Doc, null);
        s.Recompute();
        // Changing the base value of a configured item explicitly (the Default row) while a configuration is active.
        Ok(s.Call("config.activate", A(("config", "C-Band"))), s);
        Ok(s.Call("config.set_cell", A(("config", "Default"), ("column", "L"), ("value", "110 mm"))), s);
        Assert.Equal("80", LExpr(s));
        Ok(s.Call("config.activate", A(("config", "Default"))), s);
        Assert.Equal("110 mm", LExpr(s));
    });

    [Test]
    public static void UndoRedoOfSwitchesAndEdits()
    {
        using var s = new CadSession(KernelFactory.CreateMeshKernel());
        Model(s);
        Bands(s);
        Ok(s.Call("config.activate", A(("config", "S-Band"))), s);
        Ok(s.Call("config.activate", A(("config", "C-Band"))), s);
        Assert.Equal("Configuration: C-Band", s.Undo.UndoLabel);
        Assert.True(s.UndoStep());
        Assert.Equal("S-Band", Table(s).ActiveName);
        Assert.RelNear(V(120), Kernels.Volume(s), 3e-3);
        Assert.Equal(0, s.Result!.Recomputed);
        Assert.True(s.UndoStep());
        Assert.Equal("Default", Table(s).ActiveName);
        Assert.Equal("100 mm", LExpr(s));
        Assert.True(s.RedoStep());
        Assert.Equal("S-Band", Table(s).ActiveName);
        Assert.Equal("120 mm", LExpr(s));
        // Cell edit of the active configuration, then an edit routed into it; both undo.
        Ok(s.Call("config.set_cell", A(("config", "S-Band"), ("column", "L"), ("value", "125 mm"))), s);
        Assert.Equal("125 mm", LExpr(s));
        Ok(s.Call("param.set", A(("name", "L"), ("expression", "135 mm"))), s);
        Assert.Equal("135 mm", Table(s).FindRow("S-Band")!.Cells.Values.Single());
        Assert.True(s.UndoStep());
        Assert.Equal("125 mm", Table(s).FindRow("S-Band")!.Cells.Values.Single());
        Assert.Equal("125 mm", LExpr(s));
        Assert.True(s.UndoStep());
        Assert.Equal("120 mm", LExpr(s));
        Ok(s.Call("config.activate", A(("config", "Default"))), s);
        Assert.Equal("100 mm", LExpr(s));
        // Rows and columns are undoable too.
        Ok(s.Call("config.remove", A(("config", "C-Band"))), s);
        Assert.Null(Table(s).FindRow("C-Band"));
        Assert.True(s.UndoStep());
        Assert.NotNull(Table(s).FindRow("C-Band"));
    }

    [Test]
    public static void SaveLoadKeepsTableActiveConfigurationAndBaseValues() => Kernels.ForEach((s, kernel) =>
    {
        Model(s);
        var housing = s.State.Bodies[0].Key;
        Bands(s);
        Ok(s.Call("config.add_column", A(("kind", "appearance"), ("target", housing))), s);
        Ok(s.Call("config.add_column", A(("kind", "document"), ("target", "Revision"))), s);
        Ok(s.Call("config.set_cell", A(("config", "S-Band"), ("column", "Body1.appearance"), ("value", "Aluminum - Anodized Red"))), s);
        Ok(s.Call("config.set_cell", A(("config", "S-Band"), ("column", "Revision"), ("value", "B"))), s);
        Ok(s.Call("config.activate", A(("config", "S-Band"))), s);
        Assert.Equal("TX-S", s.Doc.Metadata["PartNumber"]);
        Assert.Equal("B", s.Doc.Metadata["Revision"]);
        var path = Path.Combine(Path.GetTempPath(), $"tarazed-cfg-{kernel}-{Guid.NewGuid():N}.apx");
        try
        {
            Ok(s.Call("wm.save", A(("file_path", path))), s);
            var vol = Kernels.Volume(s);
            s.New();
            Assert.Null(s.Doc.Configurations);
            s.Open(path);
            Assert.Equal("S-Band", Table(s).ActiveName);
            Assert.Equal(2, Table(s).Rows.Count);
            Assert.Equal(5, ConfigEngine.AllColumns(Table(s)).Count());
            Assert.Equal(vol, Kernels.Volume(s));
            Assert.Equal("Aluminum - Anodized Red", s.Doc.Bodies[housing].Material);
            // The stash kept "no override" (null) values through the file.
            Assert.True(Table(s).Base.ContainsKey(Table(s).Columns.First(c => c.Kind == ConfigColumnKind.Appearance).Id));
            Assert.Null(Table(s).Base[Table(s).Columns.First(c => c.Kind == ConfigColumnKind.Appearance).Id]);
            Ok(s.Call("config.activate", A(("config", "Default"))), s);
            Assert.False(s.Doc.Bodies.ContainsKey(housing), "base appearance not restored after loading");
            Assert.False(s.Doc.Metadata.ContainsKey("PartNumber"));
            Assert.False(s.Doc.Metadata.ContainsKey("Revision"));
            Assert.RelNear(V(100), Kernels.Volume(s), Tol(kernel));
            Assert.True(s.History.Entries.Any(e => e.Label == "Configuration: S-Band"));
        }
        finally { File.Delete(path); }
    });

    [Test]
    public static void BatchExportWritesOneFilePerConfiguration() => Kernels.ForEach((s, kernel) =>
    {
        Model(s);
        Bands(s);
        var dir = Path.Combine(Path.GetTempPath(), $"tarazed-cfgx-{kernel}-{Guid.NewGuid():N}");
        try
        {
            var before = s.Snapshot();
            var steps = s.Undo.Steps.Count;
            Ok(s.Call("config.export_all", A(("pattern", "{name}_{partnumber}.step"), ("folder", dir))), s);
            Assert.Equal(before, s.Snapshot(), "export changed the design");
            Assert.Equal(steps, s.Undo.Steps.Count, "export added undo steps");
            Assert.Equal("Default", Table(s).ActiveName);
            var files = Directory.GetFiles(dir).Select(Path.GetFileName).OrderBy(x => x).ToList();
            Assert.True(files.SequenceEqual(new[] { "C-Band_TX-C.step", "S-Band_TX-S.step" }), string.Join(", ", files));
            var sBytes = File.ReadAllBytes(Path.Combine(dir, "S-Band_TX-S.step"));
            var cBytes = File.ReadAllBytes(Path.Combine(dir, "C-Band_TX-C.step"));
            Assert.False(sBytes.AsSpan().SequenceEqual(cBytes), "configurations exported identical files");
            // STL by format, with the base design included and an index token.
            Ok(s.Call("config.export_all", A(("pattern", "{index}-{name}"), ("format", "Stl"), ("folder", dir), ("configs", "C-Band, Default"))), s);
            Assert.True(File.Exists(Path.Combine(dir, "1-C-Band.stl")) && File.Exists(Path.Combine(dir, "2-Default.stl")));
            Assert.False(File.ReadAllBytes(Path.Combine(dir, "1-C-Band.stl")).AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(dir, "2-Default.stl"))));
            Assert.Equal(before, s.Snapshot());
            // Re-import: each file has its configuration's geometry.
            foreach (var (file, l) in new[] { ("S-Band_TX-S.step", 120.0), ("C-Band_TX-C.step", 80.0) })
            {
                s.New();
                Ok(s.Call("insert.file", A(("file_path", Path.Combine(dir, file)))), s);
                Assert.RelNear(V(l), Kernels.Volume(s), kernel == "mesh" ? 4e-3 : 1e-5);
            }
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    });

    [Test]
    public static void BatchExportRendersPngAndSketchDxfPerConfiguration()
    {
        using var s = new CadSession(KernelFactory.CreateMeshKernel());
        // A plate sketch whose width dimension varies; DXF exports the sketch of each configuration.
        Ok(s.Call("sketch.create", new { Plane = "XY" }), s);
        Ok(s.Call("sketch.circle", new { X = 0.0, Y = 0.0, Radius = 10.0 }), s);
        var sk = s.ActiveSketch!;
        var circle = sk.Model.Curves.Single(c => c.Type == TarazedCad.Sketching.SkCurveType.Circle).Id;
        Ok(s.Call("sketch.dimension", new { Type = "Diameter", Entities = circle.ToString(), Value = "20 mm" }), s);
        Ok(s.Call("sketch.finish"), s);
        Ok(s.Call("select.item", new { Kind = "Profile", Key = sk.Id, Index = 0 }), s);
        Ok(s.Call("feature.extrude", A(("distance", "5 mm"))), s);
        Ok(s.Call("config.add", A(("name", "Small"))), s);
        Ok(s.Call("config.add", A(("name", "Large"))), s);
        Ok(s.Call("config.add_column", A(("kind", "parameter"), ("target", sk.DimensionParams.Values.Single()))), s);
        Ok(s.Call("config.set_cell", A(("config", "Large"), ("column", sk.DimensionParams.Values.Single()), ("value", "60 mm"))), s);
        var dir = Path.Combine(Path.GetTempPath(), $"tarazed-cfgpng-{Guid.NewGuid():N}");
        try
        {
            var before = s.Snapshot();
            Ok(s.Call("config.export_all", A(("pattern", "{name}.png"), ("folder", dir), ("width", 96), ("height", 64), ("samples", 2))), s);
            Ok(s.Call("config.export_all", A(("pattern", "{name}"), ("format", "Dxf"), ("sketch", sk.Name), ("folder", dir))), s);
            Assert.Equal(before, s.Snapshot());
            foreach (var f in new[] { "Small.png", "Large.png", "Small.dxf", "Large.dxf" }) Assert.True(File.Exists(Path.Combine(dir, f)), f + " missing");
            var png = File.ReadAllBytes(Path.Combine(dir, "Small.png"));
            Assert.True(png.Length > 100 && png[1] == (byte)'P' && png[2] == (byte)'N' && png[3] == (byte)'G');
            Assert.False(png.AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(dir, "Large.png"))), "renders of different configurations are identical");
            var small = File.ReadAllText(Path.Combine(dir, "Small.dxf"));
            var large = File.ReadAllText(Path.Combine(dir, "Large.dxf"));
            Assert.True(small.Contains("CIRCLE") && large.Contains("CIRCLE"));
            static double Radius(string dxf)
            {
                var m = System.Text.RegularExpressions.Regex.Match(dxf[dxf.IndexOf("CIRCLE", StringComparison.Ordinal)..], @"\n\s*40\r?\n\s*([-0-9.eE+]+)");
                return double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
            }
            Assert.Near(30, Radius(large), 1e-6, "Large.dxf circle radius");
            Assert.Near(10, Radius(small), 1e-6, "Small.dxf circle radius");
            Assert.NotEqual(small, large);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Test]
    public static void FeatureDialogEditWhileActiveIsStoredInTheConfiguration()
    {
        using var s = new CadSession(KernelFactory.CreateMeshKernel());
        Model(s);
        Bands(s);
        var housing = (BoxFeature)s.Doc.Features.Single(f => f.Name == "Housing");
        Ok(s.Call("config.add_column", A(("kind", "property"), ("target", "Housing"), ("property", "height"))), s);
        Ok(s.Call("config.activate", A(("config", "C-Band"))), s);
        var edit = s.BeginFeatureEdit(housing, isNew: false);
        edit.Set("height", "25 mm");
        edit.Set("width", "44 mm");
        edit.Commit();
        // Height has a column: stored in C-Band. Width has none: the base design changed.
        Assert.Equal(1, s.LastConfigurationCaptures.Count);
        Assert.Equal("25 mm", ConfigEngine.Cell(Table(s).FindRow("C-Band")!, ConfigEngine.ResolveColumn(s.Doc, housing.Height.ParamName!)!));
        Assert.True(s.Journal.Entries.Count > 0);
        Ok(s.Call("config.activate", A(("config", "Default"))), s);
        housing = (BoxFeature)s.Doc.Features.Single(f => f.Name == "Housing");
        Assert.Equal("20 mm", housing.Height.Text);
        Assert.Equal("44 mm", housing.Width.Text);
        // A cancelled dialog leaves the table and the design untouched.
        var json = s.Snapshot();
        Ok(s.Call("config.activate", A(("config", "C-Band"))), s);
        json = s.Snapshot();
        var e2 = s.BeginFeatureEdit(s.Doc.Features.Single(f => f.Name == "Housing"), isNew: false);
        e2.Set("height", "30 mm");
        e2.Cancel();
        Assert.Equal(json, s.Snapshot());
    }

    [Test]
    public static void FailingRowIsReportedWithoutCorruptingOthers()
    {
        using var s = new CadSession(KernelFactory.CreateMeshKernel());
        Model(s);
        Bands(s);
        Ok(s.Call("config.add", A(("name", "Broken"))), s);
        Ok(s.Call("config.set_cell", A(("config", "Broken"), ("column", "L"), ("value", "0 mm"))), s);
        Ok(s.Call("config.add", A(("name", "Typo"))), s);
        Ok(s.Call("config.set_cell", A(("config", "Typo"), ("column", "L"), ("value", "lenght * 2"))), s); // accepted with a warning
        // A self-reference is refused (like param.set) and the cell keeps its value.
        Assert.Equal(OpStatus.Cancelled, s.Call("config.set_cell", A(("config", "S-Band"), ("column", "L"), ("value", "L + 1 mm"))));
        Assert.Equal("120 mm", Table(s).FindRow("S-Band")!.Cells.Values.Single());
        var op = (ConfigValidateOp)OperatorRegistry.Create("config.validate");
        Assert.Equal(OpStatus.Finished, op.Execute(new OpContext(s)));
        var byName = op.Results.ToDictionary(r => r.Name);
        Assert.True(byName["Default"].Ok && byName["S-Band"].Ok && byName["C-Band"].Ok, string.Join(" | ", op.Results.Select(r => r.Name + ": " + r.Summary())));
        Assert.False(byName["Broken"].Ok);
        Assert.True(byName["Broken"].Failures.Any(f => f.Feature == "Housing" && f.Message.Contains("positive")), byName["Broken"].Summary());
        Assert.False(byName["Typo"].Ok);
        var lCol = Table(s).Columns.Single().Id;
        Assert.True(byName["Typo"].CellErrors.ContainsKey(lCol), byName["Typo"].Summary());
        Assert.Equal("120 mm", byName["S-Band"].Values[lCol]);
        Assert.True(s.Journal.Entries.Any(j => j.Operator == "report" && j.Status == "Error" && j.Message!.Contains("Broken") && j.Message.Contains("Housing")));
        // Activating the failing configuration shows the failure; the others still compute exactly.
        Ok(s.Call("config.activate", A(("config", "Broken"))), s);
        Assert.Equal(FeatureHealth.Error, s.Doc.Features.Single(f => f.Name == "Housing").Health);
        Ok(s.Call("config.activate", A(("config", "S-Band"))), s);
        Assert.Equal(FeatureHealth.Ok, s.Doc.Features.Single(f => f.Name == "Housing").Health);
        Assert.RelNear(V(120), Kernels.Volume(s), 3e-3);
        Assert.Equal("0 mm", Table(s).FindRow("Broken")!.Cells.Values.Single());
    }

    [Test]
    public static void ModelParameterAndSketchDimensionColumns() => Kernels.ForEach((s, kernel) =>
    {
        Ok(s.Call("sketch.create", new { Plane = "XY" }), s);
        Ok(s.Call("sketch.circle", new { X = 0.0, Y = 0.0, Radius = 5.0 }), s);
        var sk = s.ActiveSketch!;
        var circle = sk.Model.Curves.Single(c => c.Type == TarazedCad.Sketching.SkCurveType.Circle).Id;
        Ok(s.Call("sketch.dimension", new { Type = "Diameter", Entities = circle.ToString(), Value = "10 mm" }), s);
        Ok(s.Call("sketch.finish"), s);
        var dia = sk.DimensionParams.Values.Single();
        Ok(s.Call("select.item", new { Kind = "Profile", Key = sk.Id, Index = 0 }), s);
        Ok(s.Call("feature.extrude", A(("distance", "10 mm"), ("name", "Post"))), s);
        Assert.RelNear(Math.PI * 25 * 10, Kernels.Volume(s), 2e-3);
        Ok(s.Call("config.add", A(("name", "Big"))), s);
        // An expression property becomes a column of its model parameter.
        Ok(s.Call("config.add_column", A(("kind", "property"), ("target", "Post"), ("property", "distance"))), s);
        Ok(s.Call("config.add_column", A(("kind", "parameter"), ("target", dia))), s);
        var height = ((ExtrudeFeature)s.Doc.Features.Last()).Distance.ParamName!;
        Assert.True(Table(s).Columns.All(c => c.Kind == ConfigColumnKind.Parameter));
        Ok(s.Call("config.set_cell", A(("config", "Big"), ("column", height), ("value", "25 mm"))), s);
        Ok(s.Call("config.set_cell", A(("config", "Big"), ("column", dia), ("value", "16 mm"))), s);
        Ok(s.Call("config.activate", A(("config", "Big"))), s);
        Assert.RelNear(Math.PI * 64 * 25, Kernels.Volume(s), 2e-3);
        Ok(s.Call("config.activate", A(("config", "Default"))), s);
        Assert.RelNear(Math.PI * 25 * 10, Kernels.Volume(s), 2e-3);
        Assert.Equal(0, s.Result!.Recomputed);
    });

    [Test]
    public static void ConsoleScriptListsConfigurations()
    {
        using var s = new CadSession(KernelFactory.CreateMeshKernel());
        Model(s);
        var c = new ConsoleInterpreter(s);
        var output = c.ExecuteScript(@"
ops.config.add(name=""S-Band"", part_number=""APX-TX20-S"", description=""2.2-2.4 GHz"")
ops.config.add(name=""C-Band"", part_number=""APX-TX20-C"", copy_from=""S-Band"")
ops.config.add_column(kind=""parameter"", target=""L"")
ops.config.add_column(kind=""suppression"", target=""Bore"")
ops.config.set_cell(config=""S-Band"", column=""L"", value=""L0"")
ops.config.set_cell(config=""C-Band"", column=""Bore.suppressed"", value=""suppressed"")
ops.config.rename(config=""C-Band"", new_name=""C Band"")
ops.config.list(check=True)
");
        Assert.True(output.Contains("C Band") && output.Contains("APX-TX20-S") && output.Contains("=> ok"), output);
        Assert.True(output.Contains("FAILED"), "S-Band references an unknown parameter and should fail: " + output);
        Assert.Equal("2.2-2.4 GHz", Table(s).FindRow("C Band")!.Description);
        var replay = s.Journal.Entries.Where(j => j.Operator.StartsWith("config.", StringComparison.Ordinal)).Select(j => j.ToScript()).ToList();
        Assert.True(replay.Any(r => r.StartsWith("ops.config.set_cell(", StringComparison.Ordinal) && r.Contains("Bore.suppressed")), string.Join("\n", replay));
        Assert.True(c.Execute("ops.config.activate(config=\"C Band\")").Contains("FINISHED"));
        Assert.True(s.Doc.Features.Single(f => f.Name == "Bore").Suppressed);
    }

    [Test]
    public static void SettingAnExpressionKeepsItsModelParameterName()
    {
        using var s = new CadSession(KernelFactory.CreateMeshKernel());
        Model(s);
        var box = (BoxFeature)s.Doc.Features.Single(f => f.Name == "Housing");
        var h = box.Height.ParamName!;
        // A downstream expression references the height parameter; editing the height by script must not orphan it.
        Ok(s.Call("param.add", A(("name", "lid"), ("expression", h + " + 2 mm"))), s);
        Ok(s.Call("timeline.set_property", A(("feature", "Housing"), ("property", "height"), ("value", "24 mm"))), s);
        Assert.Equal(h, box.Height.ParamName);
        Assert.Near(26, s.Result!.Parameters.Find("lid")!.BaseValue, 1e-9);
        Assert.Null(s.Result.Parameters.Find("lid")!.Error);
    }

    [Test]
    public static void FileNamePatterns()
    {
        var doc = new Document { Name = "TX20" };
        var row = ConfigEngine.AddRow(doc, "S/Band: 2.2", "", "APX-1");
        Assert.Equal("S_Band_ 2.2_APX-1.step", ConfigEngine.FormatFileName("{name}_{partnumber}.step", doc, row, 1, "step"));
        Assert.Equal("TX20-S_Band_ 2.2_APX-1.stl", ConfigEngine.FormatFileName("{design}-{name}_{pn}", doc, row, 1, "stl"));
        var bare = ConfigEngine.AddRow(doc, "C-Band");
        Assert.Equal("C-Band.step", ConfigEngine.FormatFileName("{name}_{partnumber}.step", doc, bare, 2, "step"));
        Assert.Equal(Path.Combine("out", "02_C-Band.png"), ConfigEngine.FormatFileName("out/0{index}_{name}.png", doc, bare, 2, "png"));
    }
}
