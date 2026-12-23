using System.IO.Compression;
using System.Text.Json.Nodes;
using TarazedCad.Core.Data;
using TarazedCad.Core.Features;
using TarazedCad.Core.Ops;
using TarazedCad.Core.Registry;
using TarazedCad.Core.Serialization;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>
/// Designs that use a feature type TarazedCad does not have still open: each such feature becomes a placeholder that
/// keeps its place and inputs, makes nothing and says why. And a design saved with a feature type that has come back
/// works again from its saved inputs.
/// </summary>
/// <remarks>
/// <para>
/// Sheet metal was removed in November 2026 and began to come back in December 2026: Flange, Edge Flange and Flat
/// Pattern came back first, then Contour Flange, Hem, Bend, Unfold and Refold; only Sheet Cut is still a placeholder.
/// </para>
/// <para>
/// Data/old_sheet_metal.apx was saved by TarazedCad just before the removal (Data/old_sheet_metal.json is its
/// document.json): a sheet metal rule "Fixture 2 mm" (thickness 2, bend radius 2, K-factor 0.4), Sketch1 (60 × 40
/// rectangle on XY), Plate (Flange from it), Lip (25 mm Edge Flange on the back edge), Flat (Flat Pattern of Body1),
/// Tab (10 × 10 × 5 box joined to Body1) and Block (20 × 20 × 10 box of its own), with the history of every step.
/// </para>
/// </remarks>
public static class RetiredFeatureTests
{
    private const string NotBack = RemovedSheetCutFeature.Why;
    private static readonly string[] Back = { "sheet_flange", "sheet_contour_flange", "sheet_edge_flange", "sheet_bend", "sheet_hem", "sheet_unfold", "sheet_refold", "sheet_flat_pattern" };
    private static readonly string[] StillRetired = { "sheet_cut" };

    private static string Data(string name) => Path.Combine(AppContext.BaseDirectory, "Data", name);

    /// <summary>The saved JSON of the sheet metal features of a document, by feature id.</summary>
    private static Dictionary<string, JsonNode> SheetFeatures(string documentJson) =>
        JsonNode.Parse(documentJson)!["Features"]!.AsArray().Where(f => f!["$type"]!.GetValue<string>().StartsWith("sheet_", StringComparison.Ordinal))
            .ToDictionary(f => f!["Id"]!.GetValue<string>(), f => f!);

    /// <summary>
    /// Every input the old file had is in the new one with the same value (the new one may have more), all the way down:
    /// a pick within a list may have more as well (v195: an old profile pick found exactly as it was made is filled in
    /// with the sketch curves around it, "Curves"), but nothing it had may change or go.
    /// </summary>
    private static void KeepsEveryOldInput(JsonNode before, JsonNode after, string id)
    {
        foreach (var (key, value) in before.AsObject())
            Assert.True(Keeps(value, after[key]), $"{id}.{key}: {value?.ToJsonString()} became {after[key]?.ToJsonString() ?? "nothing"}");
    }

    private static bool Keeps(JsonNode? before, JsonNode? after) => (before, after) switch
    {
        (JsonObject b, JsonObject a) => b.All(kv => a.ContainsKey(kv.Key) && Keeps(kv.Value, a[kv.Key])),
        (JsonArray b, JsonArray a) => b.Count == a.Count && b.Zip(a).All(p => Keeps(p.First, p.Second)),
        _ => JsonNode.DeepEquals(before, after),
    };

    private static string DocumentJson(string apx)
    {
        using var zip = ZipFile.OpenRead(apx);
        using var r = new StreamReader(zip.GetEntry("document.json")!.Open());
        return r.ReadToEnd();
    }

    // The old design, by hand. Rule: T 2, R 2, K 0.4. The lip is 25 to the outside corner with the wall inside the
    // old edge: the plate is cut back 4 to 60 × 36, the wall is 21.
    //   folded: 60 × 36 × 2 + 60 × 3 pi + 60 × 21 × 2 = 4320 + 565.4866776461628 + 2520 = 7405.486677646163 mm³
    //   flat:   36 + (pi/2)(2 + 0.8) + 21 = 61.39822971502571 long, 60 wide, 2 thick = 7367.787565803085 mm³
    private const double Folded = 7405.486677646163, FlatLength = 61.39822971502571, FlatVolume = 7367.787565803085;

    [Test]
    public static void TheOldSheetMetalDesignWorksAgainFromItsSavedInputs()
    {
        Kernels.ForEach((s, kernel) =>
        {
            bool exact = kernel != "mesh";
            double tol = exact ? 1e-9 : 3e-3;
            s.Open(Data("old_sheet_metal.apx"));
            Assert.Equal("Sketch1 Plate Lip Flat Tab Block", string.Join(" ", s.Doc.Features.Select(f => f.Name)));
            Assert.True(s.Doc.Features[1] is SheetFlangeFeature && s.Doc.Features[2] is SheetEdgeFlangeFeature && s.Doc.Features[3] is SheetFlatPatternFeature,
                string.Join(" ", s.Doc.Features.Select(f => f.GetType().Name)));
            foreach (var name in new[] { "Sketch1", "Plate", "Lip", "Tab", "Block" })
            {
                var f = s.Doc.Features.First(x => x.Name == name);
                Assert.Equal(FeatureHealth.Ok, f.Health, $"{name}: {f.HealthMessage}");
            }
            // The body: the plate and lip with the tab joined on. Bounds: 60 wide, 40 deep (the wall's outside face is
            // the old edge), 25 high.
            var body = s.State.Bodies.First();
            Assert.RelNear(Folded + 500, s.Kernel.MassProperties(body.Shape!).Volume, tol);
            var box = s.Kernel.Bounds(body.Shape!);
            Assert.True(Vec3d.Distance(box.Min, new Vec3d(0, 0, 0)) < 1e-6 && Vec3d.Distance(box.Max, new Vec3d(60, 40, 25)) < 1e-6, $"{box.Min} to {box.Max}");
            // The flat pattern was made before the tab was joined on, so it is the plate and lip laid flat.
            var flat = s.Doc.Features.First(x => x.Name == "Flat");
            if (exact)
            {
                Assert.Equal(FeatureHealth.Ok, flat.Health, flat.HealthMessage);
                Assert.Equal(3, s.State.Bodies.Count);
                var pattern = s.State.FlatPatterns[flat.Id];
                Assert.Near(60, pattern.Bounds.Size.X, 1e-9); Assert.Near(FlatLength, pattern.Bounds.Size.Y, 1e-9);
                Assert.RelNear(FlatVolume, s.Kernel.MassProperties(s.State.Bodies.First(b => b.CreatedBy == flat.Id).Shape!).Volume, 1e-9);
                Assert.RelNear(Folded + 500 + FlatVolume + 4000, Kernels.Volume(s), 1e-9);
            }
            else
            {
                // Triangles only: the folded part is made; the flat pattern says what it needs.
                Assert.Equal(FeatureHealth.Error, flat.Health);
                Assert.True(flat.HealthMessage!.Contains("needs exact faces"), flat.HealthMessage);
                Assert.Equal(2, s.State.Bodies.Count);
            }

            // States in the file's history (all saved with sheet metal) restore the same way, and undo comes back.
            s.RestoreHistory(s.History.Entries.First(e => e.Label == "Edge Flange").Id);
            Assert.Equal("Sketch1 Plate Lip", string.Join(" ", s.Doc.Features.Select(f => f.Name)));
            Assert.True(s.Doc.Features.All(f => f.Health == FeatureHealth.Ok), string.Join(" | ", s.Doc.Features.Select(f => f.HealthMessage)));
            Assert.Equal(1, s.State.Bodies.Count);
            Assert.RelNear(Folded, Kernels.Volume(s), tol);
            Assert.True(s.UndoStep());
            Assert.Equal(6, s.Doc.Features.Count);
            Assert.Equal(exact ? 3 : 2, s.State.Bodies.Count);

            // The lip can be edited like any feature: 35 high is 10 more of wall, 60 × 10 × 2 = 1200 mm³.
            Ok(s.Call("timeline.set_property", new { Feature = "Lip", Property = "height", Value = "35 mm" }), s);
            Assert.RelNear(Folded + 1200 + 500, s.Kernel.MassProperties(s.State.Bodies.First().Shape!).Volume, tol);
            if (exact) Assert.Near(FlatLength + 10, s.State.FlatPatterns[flat.Id].Bounds.Size.Y, 1e-9);
            Assert.True(s.UndoStep());

            // Saving keeps every input the old file had, value for value (the features write a few new ones beside
            // them), the old rule with them, and the file reopens to the same part.
            var path = Path.Combine(Path.GetTempPath(), $"tarazed-test-{Guid.NewGuid():N}.apx");
            try
            {
                s.Save(path);
                var saved = DocumentJson(path);
                var before = SheetFeatures(File.ReadAllText(Data("old_sheet_metal.json")));
                var after = SheetFeatures(saved);
                Assert.Equal(3, before.Count);
                Assert.Equal(string.Join(",", before.Keys), string.Join(",", after.Keys));
                foreach (var (id, node) in before) KeepsEveryOldInput(node, after[id], id);
                KeepsEveryOldInput(JsonNode.Parse(File.ReadAllText(Data("old_sheet_metal.json")))!["SheetMetalRules"]![0]!, JsonNode.Parse(saved)!["SheetMetalRules"]![0]!, "rule");

                s.New();
                s.Open(path);
                Assert.Equal(exact ? 3 : 2, s.State.Bodies.Count);
                Assert.RelNear(Folded + 500, s.Kernel.MassProperties(s.State.Bodies.First().Shape!).Volume, tol);
            }
            finally { File.Delete(path); }
        });
    }
    private static void Ok(OpStatus st, TarazedCad.Core.Session.CadSession s) => Kernels.Ok(st, s);

    [Test]
    public static void SheetCutTheOneKindThatDidNotComeBackOpensAsAPlaceholderThatDoesNothing()
    {
        // The old design with its lip and its flat pattern saved as Sheet Cuts: the one kind that is not a tool again.
        var json = File.ReadAllText(Data("old_sheet_metal.json")).Replace("\"$type\": \"sheet_edge_flange\"", "\"$type\": \"sheet_cut\"").Replace("\"$type\": \"sheet_flat_pattern\"", "\"$type\": \"sheet_cut\"");
        Assert.Equal(3, json.Split("sheet_cut").Length, "the test's edit of the old file");
        Assert.Equal("Sheet Cut is no longer a tool of its own: an ordinary Extrude cut does it.", NotBack);
        var old = Path.Combine(Path.GetTempPath(), $"tarazed-test-{Guid.NewGuid():N}.apx");
        var path = Path.Combine(Path.GetTempPath(), $"tarazed-test-{Guid.NewGuid():N}.apx");
        try
        {
            File.Copy(Data("old_sheet_metal.apx"), old);
            using (var zip = ZipFile.Open(old, ZipArchiveMode.Update))
            {
                zip.GetEntry("document.json")!.Delete();
                using var w = new StreamWriter(zip.CreateEntry("document.json").Open());
                w.Write(json);
            }
            Kernels.ForEach((s, kernel) =>
            {
                s.Open(old);
                Assert.Equal("Sketch1 Plate Lip Flat Tab Block", string.Join(" ", s.Doc.Features.Select(f => f.Name)));
                foreach (var name in new[] { "Lip", "Flat" })
                {
                    var f = s.Doc.Features.First(x => x.Name == name);
                    Assert.True(f is RemovedSheetCutFeature, $"{name} is a {f.GetType().Name}");
                    Assert.Equal(FeatureHealth.Error, f.Health, name);
                    Assert.Equal(NotBack, f.HealthMessage);
                    Assert.False(s.State.Bodies.Any(b => b.CreatedBy == f.Id), $"{name} made a body");
                }
                // The rest computes: the plate (60 × 40 × 2) with the tab joined on, and the block.
                foreach (var name in new[] { "Sketch1", "Plate", "Tab", "Block" }) Assert.Equal(FeatureHealth.Ok, s.Doc.Features.First(x => x.Name == name).Health, name);
                Assert.Equal(2, s.State.Bodies.Count);
                Assert.RelNear(4800 + 500 + 4000, Kernels.Volume(s), kernel == "mesh" ? 1e-3 : 1e-9);

                // Double-clicking a placeholder says why instead of opening an empty dialog.
                Assert.Equal(OpStatus.Cancelled, s.Call("timeline.edit_feature", new { Feature = "Lip" }));
                Assert.Equal("Lip cannot be edited. " + NotBack, s.Journal.Entries.Last(j => j.Operator == "report").Message);

                // Saving writes the placeholders back with their type tag and saved inputs unchanged, and the file reopens.
                s.Save(path);
                var saved = DocumentJson(path);
                var before = SheetFeatures(json);
                var after = SheetFeatures(saved);
                foreach (var id in before.Keys.Where(id => before[id]["$type"]!.GetValue<string>() != "sheet_flange"))
                    Assert.True(JsonNode.DeepEquals(before[id], after[id]), $"{id}: {after[id].ToJsonString()}");
                Assert.False(saved.Contains("\"Reason\""), "the placeholder's message is not saved");
                s.New();
                s.Open(path);
                Assert.Equal(2, s.Doc.Features.Count(f => f is RemovedSheetCutFeature && f.HealthMessage == NotBack));
                Assert.Equal(2, s.State.Bodies.Count);
            });
        }
        finally { File.Delete(old); File.Delete(path); }
    }

    [Test]
    public static void OldSheetMetalJsonReadsIntoRealFeaturesAndPlaceholders()
    {
        // The same JSON goes through undo snapshots, history and configurations, so the document round trip is what counts.
        var json = File.ReadAllText(Data("old_sheet_metal.json"));
        var doc = Json.Deserialize<Document>(json);
        Assert.True(doc.Features[1] is SheetFlangeFeature { Rule: "Fixture 2 mm", Side: SheetSide.Side1 }, doc.Features[1].GetType().Name);
        Assert.True(doc.Features[2] is SheetEdgeFlangeFeature { Datum: SheetHeightDatum.Outer, Position: SheetFlangePosition.MaterialInside, WidthMode: SheetFlangeWidth.FullEdge, Flip: false }, doc.Features[2].GetType().Name);
        Assert.True(doc.Features[3] is SheetFlatPatternFeature { Placement: SheetFlatPlacement.Beside }, doc.Features[3].GetType().Name);
        var lip = (SheetEdgeFlangeFeature)doc.Features[2];
        Assert.Equal("Lip", lip.Name);
        Assert.Equal("25 mm", lip.Height.Text);
        Assert.Equal("d1", lip.Height.ParamName);
        Assert.True(lip.RuleRadius, "an old flange had no radius of its own: the rule's");
        Assert.Equal("Fixture 2 mm", doc.SheetMetalRules.Single().Name);
        Assert.Equal("0.4", doc.SheetMetalRules.Single().KFactor);
        foreach (var compact in new[] { false, true })
        {
            var after = SheetFeatures(Json.Serialize(doc, compact));
            foreach (var (id, node) in SheetFeatures(json)) KeepsEveryOldInput(node, after[id], id);
        }
        // An option of the old Edge Flange that no longer exists reads as the default and does not stop the file.
        var odd = Json.Deserialize<Document>(json.Replace("\"Position\": \"MaterialInside\"", "\"Position\": \"Tangent\""));
        Assert.Equal(SheetFlangePosition.MaterialInside, ((SheetEdgeFlangeFeature)odd.Features[2]).Position);

        // A hem of an old design reads into the real Hem: its length with its parameter name, its kind; what the
        // tool no longer uses is kept and written back.
        const string hem = "{\"$type\":\"sheet_hem\",\"Id\":\"h1\",\"Name\":\"Hem1\",\"Suppressed\":false,\"ComponentId\":\"root\",\"Length\":{\"n\":\"d9\",\"e\":\"6 mm\"},\"Type\":\"Open\",\"Relief\":\"Round\"}";
        var h = Json.Deserialize<Feature>(hem);
        Assert.True(h is SheetHemFeature { Type: SheetHemKind.Open }, h.GetType().Name);
        Assert.Equal("6 mm", ((SheetHemFeature)h).Length.Text);
        Assert.Equal("d9", ((SheetHemFeature)h).Length.ParamName);
        Assert.Equal("Hem", h.Info.DisplayName);
        KeepsEveryOldInput(JsonNode.Parse(hem)!, JsonNode.Parse(Json.Serialize<Feature>(h, compact: true))!, "hem");
        foreach (var id in new[] { "sheet_contour_flange", "sheet_bend", "sheet_hem", "sheet_unfold", "sheet_refold" })
        {
            var revived = Json.Deserialize<Feature>("{\"$type\":\"" + id + "\",\"Id\":\"x1\",\"Name\":\"Old\",\"Suppressed\":false,\"ComponentId\":\"root\",\"Legacy\":{\"a\":1}}");
            Assert.False(revived is RetiredFeature, id);
            Assert.True(Json.Serialize<Feature>(revived, compact: true).Contains("\"Legacy\":{\"a\":1}"), id + " keeps an input it does not know");
        }

        // The kind that is not back: a placeholder that keeps what was saved, and writes it back unchanged.
        const string cut = "{\"$type\":\"sheet_cut\",\"Id\":\"c1\",\"Name\":\"Cut1\",\"Suppressed\":false,\"ComponentId\":\"root\",\"Depth\":{\"n\":\"d9\",\"e\":\"6 mm\"},\"Type\":\"Through\"}";
        var f = Json.Deserialize<Feature>(cut);
        Assert.True(f is RemovedSheetCutFeature, f.GetType().Name);
        Assert.Equal("6 mm", ((RetiredFeature)f).Saved!["Depth"].GetProperty("e").GetString());
        Assert.Equal("Sheet Cut (removed)", f.Info.DisplayName);
        Assert.Empty(f.ExpressionProps(), "no model parameters from a placeholder");
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(cut), JsonNode.Parse(Json.Serialize<Feature>(f, compact: true))), Json.Serialize<Feature>(f, compact: true));
    }

    [Test]
    public static void EightSheetMetalToolsAreBackAndSheetCutIsNot()
    {
        foreach (var id in StillRetired)
        {
            Assert.Null(FeatureRegistry.Find(id), id);
            Assert.Null(OperatorRegistry.Find("feature." + id), id);
            Assert.Throws<KeyNotFoundException>(() => FeatureRegistry.Create(id));
        }
        foreach (var id in Back)
        {
            Assert.NotNull(FeatureRegistry.Find(id), id);
            Assert.NotNull(OperatorRegistry.Find("feature." + id), id);
            Assert.Equal("Sheet Metal", FeatureRegistry.Find(id)!.Category);
        }
        Assert.Equal("sheet_flange sheet_contour_flange sheet_edge_flange sheet_bend sheet_hem sheet_unfold sheet_refold sheet_flat_pattern", string.Join(" ", FeatureRegistry.All.Where(f => f.Category == "Sheet Metal").OrderBy(f => f.Order).Select(f => f.IdName)));
        Assert.Empty(FeatureRegistry.All.Where(f => f.Type.IsSubclassOf(typeof(RetiredFeature))).Select(f => f.IdName));
        // One toolbar group in the Design workspace, and a Sheet Metal menu under Create; nothing in the others.
        var group = UiRegistry.Toolbar("Design").Single(g => g.Name == "SHEET METAL");
        Assert.Equal("sheet.rule feature.sheet_flange feature.sheet_contour_flange feature.sheet_edge_flange feature.sheet_bend feature.sheet_hem feature.sheet_unfold feature.sheet_refold feature.sheet_flat_pattern export.flat_pattern", string.Join(" ", group.Operators));
        foreach (var o in group.Operators) Assert.NotNull(OperatorRegistry.Find(o), o);
        foreach (var ws in new[] { "Sketch", "Drawing", "Render" })
            Assert.Empty(UiRegistry.Toolbar(ws).Where(g => g.Name.Contains("SHEET METAL") || g.Operators.Any(o => o.Contains("sheet_"))).Select(g => g.Name));
        Assert.Equal("sheet.rule | feature.sheet_flange feature.sheet_contour_flange feature.sheet_edge_flange feature.sheet_bend feature.sheet_hem feature.sheet_unfold feature.sheet_refold feature.sheet_flat_pattern | sheet.flat_report export.flat_pattern",
            string.Join(" ", UiRegistry.Menu("sheetmetal").Select(m => m.Separator ? "|" : m.OperatorId)));
        Assert.True(UiRegistry.Menu("create").Any(m => m.SubMenu == "sheetmetal" && m.Label == "Sheet Metal"));
        // Nothing offers a tool that is not there.
        foreach (var menu in UiRegistry.MenuIds)
            Assert.Empty(UiRegistry.Menu(menu).Where(m => m.OperatorId != null && OperatorRegistry.Find(m.OperatorId) == null && StillRetired.Any(id => m.OperatorId.EndsWith(id, StringComparison.Ordinal))).Select(m => menu + ": " + m.Label));
    }

    [Test]
    public static void AFeatureTypeRegisteredUnderARetiredIdTakesOverItsFiles()
    {
        // An add-on bringing a removed tool back registers a live type under the old id: files then open into it, and the
        // retired stand-in no longer claims the tag (one tag naming two types would break every save).
        FeatureRegistry.Register(typeof(RetiredTestFeature));
        const string json = "{\"$type\":\"retired_feature_test\",\"Id\":\"f1\",\"Name\":\"Old\",\"Size\":\"5 mm\"}";
        var old = Json.Deserialize<Feature>(json);
        Assert.True(old is RetiredTestFeature, old.GetType().Name);
        Assert.Null(FeatureRegistry.Find("retired_feature_test"));
        Assert.True(Json.Serialize<Feature>(old).Contains("\"Size\": \"5 mm\""), Json.Serialize<Feature>(old));

        FeatureRegistry.Register(typeof(RevivedTestFeature));
        var revived = Json.Deserialize<Feature>(json);
        Assert.True(revived is RevivedTestFeature { Size: "5 mm" }, revived.GetType().Name);
        Assert.NotNull(OperatorRegistry.Find("feature.retired_feature_test"));
        Assert.True(Json.Serialize<Feature>(revived).Contains("\"$type\": \"retired_feature_test\""));
    }
}

[Feature("retired_feature_test", "Test (removed)", Retired = true)]
public sealed class RetiredTestFeature : RetiredFeature
{
    public RetiredTestFeature() : base("Removed for the test.") { }
}

[Feature("retired_feature_test", "Test (add-on)", Hidden = true)]
public sealed class RevivedTestFeature : Feature
{
    [TarazedCad.Core.Rna.Prop("Size")] public string Size { get; set; } = "";
    public override void Evaluate(TarazedCad.Core.Eval.EvalContext ctx) { }
}
