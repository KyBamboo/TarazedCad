using TarazedCad.Core.Data;
using TarazedCad.Core.Eval;
using TarazedCad.Core.Expressions;
using TarazedCad.Core.Features;
using TarazedCad.Core.IO;
using TarazedCad.Core.Ops;
using TarazedCad.Core.Rna;
using TarazedCad.Core.Scripting;
using TarazedCad.Core.Serialization;
using TarazedCad.Core.Session;
using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Mathematics;
using TarazedCad.Testing;
using TarazedCad.Util;

return TestRunner.Run(args);

/// <summary>Creates sessions on every available kernel so end-to-end tests cover both.</summary>
public static class Kernels
{
    /// <summary>Whether OpenCascade's library is there to be loaded (looked for once).</summary>
    public static readonly bool HasOpenCascade = Probe();
    private static bool Probe()
    {
        if (!TarazedCad.Kernel.Occt.OcctKernel.TryCreate(out var k, out _) || k == null) return false;
        k.Dispose();
        return true;
    }

    public static IEnumerable<(string Name, Func<IGeometryKernel> Create)> All()
    {
        yield return ("mesh", () => KernelFactory.CreateMeshKernel());
        // The Tarazed kernel with nothing behind it (what TarazedCad is without OpenCascade). Asked for with
        // TARAZEDCAD_TEST_TARAZED_ONLY=1 until every test passes on it: what fails then is what is still missing.
        // And always where OpenCascade is not there at all (v155): that is the kernel TarazedCad then runs on, so a
        // suite run without OpenCascade's library tests the exact kernel and not the mesh kernel only.
        if (Environment.GetEnvironmentVariable("TARAZEDCAD_TEST_TARAZED_ONLY") == "1" || !HasOpenCascade) yield return ("tarazed-only", () => KernelFactory.Create(KernelChoice.TarazedOnly, out _));
    }

    public static void ForEach(Action<CadSession, string> test)
    {
        foreach (var (name, create) in All())
        {
            using var s = new CadSession(create());
            try { test(s, name); }
            catch (Exception e) { throw new AssertionException($"[{name} kernel] {e.Message}\n{e.StackTrace}"); }
        }
    }

    public static double Volume(CadSession s) => s.State.Bodies.Where(b => b.Shape != null).Sum(b => s.Kernel.MassProperties(b.Shape!).Volume);

    public static void Ok(OpStatus st, CadSession s)
    {
        if (st != OpStatus.Finished)
            throw new AssertionException($"Operator returned {st}: {string.Join(" | ", s.Journal.Entries.Where(j => j.Operator == "report").TakeLast(3).Select(j => j.Message))}");
    }

    /// <summary>Sketch a w×h rectangle on XY (corner at origin) and extrude it by depth.</summary>
    public static ExtrudeFeature Block(CadSession s, double w, double h, string depth)
    {
        Ok(s.Call("sketch.create", new { Plane = "XY" }), s);
        Ok(s.Call("sketch.rectangle", new { X1 = 0.0, Y1 = 0.0, X2 = w, Y2 = h }), s);
        var sketchId = s.ActiveSketchId!;
        Ok(s.Call("sketch.finish"), s);
        Ok(s.Call("select.item", new { Kind = "Profile", Key = sketchId, Index = 0 }), s);
        Ok(s.Call("feature.extrude", new Dictionary<string, object?> { ["distance"] = depth }), s);
        var f = (ExtrudeFeature)s.Doc.Features.Last();
        Assert.Equal(FeatureHealth.Ok, f.Health, $"extrude: {f.HealthMessage}");
        return f;
    }
}

public static class ExpressionTests
{
    static double L(string s) => ExpressionEvaluator.EvaluateConstant(s, UnitKind.Length);
    static double A(string s) => ExpressionEvaluator.EvaluateConstant(s, UnitKind.Angle);

    [Test]
    public static void UnitsAndBareNumbers()
    {
        Assert.Near(10, L("10"), 1e-12);
        Assert.Near(25.4, L("1 in"), 1e-12);
        Assert.Near(25.4, L("1in"), 1e-12);
        Assert.Near(1000, L("1 m"), 1e-9);
        Assert.Near(35, L("10 mm + 25"), 1e-12);      // bare number adopts mm
        Assert.Near(50.8 + 5, L("2 in + 5 mm"), 1e-9);
        Assert.Near(Math.PI / 4, A("45"), 1e-12);     // bare angle = degrees
        Assert.Near(Math.PI / 4, A("pi/4"), 1e-12);   // derived unitless = radians
        Assert.Near(Math.PI / 2, A("45 deg * 2"), 1e-12);
        Assert.Near(10, L("20 mm * sin(30 deg)"), 1e-9);
        Assert.Near(5, L("sqrt(25 mm * 1 mm)"), 1e-12);
        Assert.Near(7, L("max(3 mm, 7, 2 mm)"), 1e-12);
        Assert.Near(4, L("if(2 > 1, 4 mm, 9 mm)"), 1e-12);
        Assert.Near(-3, L("-(1+2)"), 1e-12);
        Assert.Near(8, L("2^3"), 1e-12);
    }

    [Test]
    public static void Errors()
    {
        Assert.Throws<ExpressionException>(() => L("10 mm + 5 deg"));
        Assert.Throws<ExpressionException>(() => L("10 mm * 2 mm"));
        Assert.Throws<ExpressionException>(() => L("foo + 1"));
        Assert.Throws<ExpressionException>(() => L("(1 + 2"));
        Assert.Throws<ExpressionException>(() => L("1 / 0"));
        Assert.Throws<ExpressionException>(() => A("10 mm"));
    }

    [Test]
    public static void ReferencesSkipUnitsAndFunctions()
    {
        var refs = ExpressionEvaluator.References("width * 2 + 3 mm + sin(angle) - 1in");
        Assert.True(refs.SequenceEqual(new[] { "width", "angle" }), string.Join(",", refs));
    }

    [Test]
    public static void ParameterTableEvaluatesAndDetectsCycles()
    {
        var doc = new Document();
        doc.Parameters.Add(new UserParameter { Name = "width", Expression = "40 mm" });
        doc.Parameters.Add(new UserParameter { Name = "half", Expression = "width / 2" });
        doc.Parameters.Add(new UserParameter { Name = "ang", Expression = "30", Unit = UnitKind.Angle });
        doc.Parameters.Add(new UserParameter { Name = "a", Expression = "b + 1" });
        doc.Parameters.Add(new UserParameter { Name = "b", Expression = "a + 1" });
        var t = ParameterTable.Build(doc);
        Assert.Near(20, t.Find("half")!.BaseValue, 1e-12);
        Assert.Near(MathX.Rad(30), t.Find("ang")!.BaseValue, 1e-12);
        Assert.NotNull(t.Find("a")!.Error);
        Assert.True(t.WouldCycle("width", "half * 2"));
        Assert.False(t.WouldCycle("half", "10 mm"));
        Assert.Near(25, t.Evaluate("half + 5", UnitKind.Length), 1e-12);
    }
}

public static class RnaTests
{
    [Test]
    public static void ExtrudeFeatureReflection()
    {
        var s = RnaStruct.For<ExtrudeFeature>();
        var dist = s.Get("distance");
        Assert.True(dist.IsExpr);
        Assert.Equal(UnitKind.Length, dist.UnitKind);
        var f = new ExtrudeFeature();
        dist.Set(f, "25 mm");
        Assert.Equal("25 mm", f.Distance.Text);
        s.Get("operation").Set(f, "Cut");
        Assert.Equal(FeatureOperation.Cut, f.Operation);
        s.Get("extent").Set(f, "TwoSides");
        Assert.True(s.Get("distance2").IsVisible(f));
        s.Get("extent").Set(f, "Distance");
        Assert.False(s.Get("distance2").IsVisible(f));
        Assert.Equal("taper_angle", RnaProperty.ToSnake("TaperAngle"));
    }

    [Test]
    public static void ApplyRejectsUnknownProperty()
    {
        Assert.Throws<ArgumentException>(() => Rna.Apply(new BoxFeature(), new Dictionary<string, object?> { ["nope"] = 1 }));
    }

    [Test]
    public static void DocumentJsonRoundTripKeepsFeatureTypes()
    {
        var doc = new Document { Name = "RT" };
        doc.InsertFeature(new BoxFeature { Length = "12 mm" });
        doc.InsertFeature(new FilletFeature { Edges = new() { new BodyTopoRef("b1", new TopoRef(TopoKind.Edge, 3, new Vec3d(1, 2, 3), Vec3d.UnitX)) } });
        doc.Parameters.Add(new UserParameter { Name = "w", Expression = "3 mm" });
        var json = Json.Serialize(doc);
        var back = Json.Deserialize<Document>(json);
        Assert.Equal(2, back.Features.Count);
        Assert.True(back.Features[0] is BoxFeature);
        var fil = (FilletFeature)back.Features[1];
        Assert.Equal(3, fil.Edges[0].Topo.Index);
        Assert.True(fil.Edges[0].Topo.Hint.ApproxEquals(new Vec3d(1, 2, 3)));
        Assert.Equal(((BoxFeature)doc.Features[0]).Length.ParamName, ((BoxFeature)back.Features[0]).Length.ParamName);
        Assert.Equal(json, Json.Serialize(back));
    }
}

public static class SessionTests
{
    [Test]
    public static void SketchExtrudeFillet()
    {
        Kernels.ForEach((s, name) =>
        {
            Kernels.Block(s, 40, 30, "20 mm");
            Assert.Equal(1, s.State.Bodies.Count);
            Assert.RelNear(40 * 30 * 20, Kernels.Volume(s), 1e-3);
            // Fillet one vertical edge (straight edge between two planar faces → both kernels).
            var body = s.State.Bodies[0];
            var mesh = body.Mesh(s.Kernel, s.Evaluator.Tessellation);
            var e = mesh.Edges.FindIndex(x => x.Kind == CurveKind.Line && Math.Abs(x.Direction.Z) > 0.99);
            Assert.True(e >= 0, "vertical edge not found");
            Kernels.Ok(s.Call("select.item", new { Kind = "Edge", Key = body.Key, Index = e }), s);
            Kernels.Ok(s.Call("feature.fillet", new Dictionary<string, object?> { ["radius"] = "4 mm", ["tangent_chain"] = false }), s);
            var f = s.Doc.Features.Last();
            Assert.Equal(FeatureHealth.Ok, f.Health, f.HealthMessage);
            var removed = (16 - Math.PI * 16 / 4) * 20;
            Assert.RelNear(40 * 30 * 20 - removed, Kernels.Volume(s), name == "mesh" ? 5e-3 : 1e-4);
        });
    }

    [Test]
    public static void ParametersDriveGeometry()
    {
        Kernels.ForEach((s, _) =>
        {
            Kernels.Ok(s.Call("param.add", new { Name = "depth", Expression = "15 mm" }), s);
            var ext = Kernels.Block(s, 10, 10, "depth * 2");
            Assert.RelNear(10 * 10 * 30, Kernels.Volume(s), 1e-4);
            Kernels.Ok(s.Call("param.set", new { Name = "depth", Expression = "5 mm" }), s);
            Assert.RelNear(10 * 10 * 10, Kernels.Volume(s), 1e-4);
            // Model parameter of the extrude.
            Assert.NotNull(ext.Distance.ParamName);
            Kernels.Ok(s.Call("param.set", new { Name = ext.Distance.ParamName, Expression = "7 mm" }), s);
            Assert.RelNear(10 * 10 * 7, Kernels.Volume(s), 1e-4);
            // A cycle is refused: d1 = depth * 2 and depth = d1 + 1.
            Kernels.Ok(s.Call("param.set", new { Name = ext.Distance.ParamName, Expression = "depth * 2" }), s);
            Assert.Equal(OpStatus.Cancelled, s.Call("param.set", new { Name = "depth", Expression = ext.Distance.ParamName + " + 1" }));
            Assert.RelNear(10 * 10 * 10, Kernels.Volume(s), 1e-4);
        });
    }

    [Test]
    public static void UndoRedoAndHistoryRestore()
    {
        Kernels.ForEach((s, _) =>
        {
            Kernels.Block(s, 20, 20, "10 mm");
            var v1 = Kernels.Volume(s);
            Kernels.Ok(s.Call("timeline.set_property", new { Feature = s.Doc.Features.Last().Id, Property = "distance", Value = "30 mm" }), s);
            var v2 = Kernels.Volume(s);
            Assert.RelNear(3 * v1, v2, 1e-6);
            Assert.True(s.UndoStep());
            Assert.RelNear(v1, Kernels.Volume(s), 1e-9);
            Assert.True(s.RedoStep());
            Assert.RelNear(v2, Kernels.Volume(s), 1e-9);
            // Undo, then a different edit creates a branch; the undone state is still in history.
            s.UndoStep();
            var abandoned = s.History.Entries.First(e => e.Label.StartsWith("Edit", StringComparison.Ordinal) || e.Label.Contains("Set Feature"));
            Kernels.Ok(s.Call("timeline.set_property", new { Feature = s.Doc.Features.Last().Id, Property = "distance", Value = "5 mm" }), s);
            Assert.RelNear(v1 / 2, Kernels.Volume(s), 1e-6);
            var stateCount = s.History.Entries.Count;
            s.RestoreHistory(abandoned.Id);
            Assert.RelNear(v2, Kernels.Volume(s), 1e-6);
            Assert.Equal(stateCount + 1, s.History.Entries.Count);
            Assert.True(s.Undo.CanUndo);
        });
    }

    /// <summary>
    /// Two small things seen in a real window (v87). A sketch that could not be made (on a round face) used up a
    /// number, so the next one was Sketch3; and a design whose own name is still "Untitled" was shown under that
    /// name with a named file open.
    /// </summary>
    [Test]
    public static void AFailedSketchUsesNoNameAndAnUntitledDesignTakesItsFilesName()
    {
        using var s = new CadSession(KernelFactory.CreateMeshKernel());
        Kernels.Ok(s.Call("feature.cylinder", new Dictionary<string, object?> { ["diameter"] = "20 mm", ["height"] = "10 mm" }), s);
        Kernels.Ok(s.Call("select.faces", new { Body = s.State.Bodies[0].Key, Normal = "cylinder" }), s);
        int features = s.Doc.Features.Count;
        for (int i = 0; i < 2; i++) Assert.True(s.Call("sketch.create") != OpStatus.Finished, "a round face is no place to sketch");
        Assert.Equal(features, s.Doc.Features.Count, "nothing is left behind by the tries");
        s.Selection.Clear();
        Kernels.Ok(s.Call("sketch.create", new { Plane = "XY" }), s);
        Assert.Equal("Sketch1", s.Doc.Features.Last().Name, "and they used up no number");
        Kernels.Ok(s.Call("sketch.finish"), s);

        var path = Path.Combine(Path.GetTempPath(), $"tarazed-named-{Guid.NewGuid():N}.apx");
        try
        {
            s.Doc.Name = "Untitled";
            TarazedCad.Core.IO.ApxArchive.Write(path, s.Doc, s.History, s.Journal, null);
            s.New();
            s.Open(path);
            Assert.Equal(Path.GetFileNameWithoutExtension(path), s.Doc.Name, "named after its file");
            Assert.False(s.IsDirty, "which is not a change to save");
            // A name of its own is kept.
            s.Doc.Name = "Bracket";
            TarazedCad.Core.IO.ApxArchive.Write(path, s.Doc, s.History, s.Journal, null);
            s.New();
            s.Open(path);
            Assert.Equal("Bracket", s.Doc.Name);
        }
        finally { File.Delete(path); }
    }

    [Test]
    public static void EvaluatorCachesUnchangedFeatures()
    {
        using var s = new CadSession(KernelFactory.CreateMeshKernel());
        Kernels.Block(s, 10, 10, "10 mm");
        Kernels.Ok(s.Call("feature.box", new Dictionary<string, object?> { ["center_x"] = "30 mm" }), s);
        Kernels.Ok(s.Call("feature.cylinder", new Dictionary<string, object?> { ["center_x"] = "-30 mm" }), s);
        var r = s.Recompute();
        Assert.Equal(0, r.Recomputed);
        Kernels.Ok(s.Call("timeline.set_property", new { Feature = s.Doc.Features.Last().Id, Property = "height", Value = "12 mm" }), s);
        Assert.Equal(1, s.Result!.Recomputed);
        s.UndoStep();
        Assert.Equal(0, s.Result!.Recomputed);
    }

    [Test]
    public static void TimelineMarkerSuppressDelete()
    {
        Kernels.ForEach((s, _) =>
        {
            Kernels.Block(s, 10, 10, "10 mm");
            Kernels.Ok(s.Call("feature.box", new Dictionary<string, object?> { ["center_x"] = "40 mm" }), s);
            Assert.Equal(2, s.State.Bodies.Count);
            Kernels.Ok(s.Call("timeline.move_marker", new { Position = 2 }), s); // sketch + extrude
            Assert.Equal(1, s.State.Bodies.Count);
            Assert.Equal(FeatureHealth.RolledBack, s.Doc.Features.Last().Health);
            Kernels.Ok(s.Call("timeline.move_marker", new { Position = -1 }), s);
            Assert.Equal(2, s.State.Bodies.Count);
            var ext = s.Doc.Features[1];
            Kernels.Ok(s.Call("timeline.suppress", new { Feature = ext.Id, Suppress = true }), s);
            Assert.Equal(1, s.State.Bodies.Count);
            Kernels.Ok(s.Call("timeline.suppress", new { Feature = ext.Id, Suppress = false }), s);
            // Deleting the sketch makes the extrude fail but the rest still computes.
            Kernels.Ok(s.Call("timeline.delete_feature", new { Feature = s.Doc.Features[0].Id }), s);
            Assert.Equal(FeatureHealth.Error, s.Doc.Features[0].Health);
            Assert.Equal(1, s.State.Bodies.Count);
        });
    }

    [Test]
    public static void ReorderKeepsFeaturesAfterTheBodiesTheyUse()
    {
        // A feature that only names another feature's bodies ("<id>.<n>", or "<key>/<id>.<n>" for a piece split off by
        // it) depends on that feature just as much as one that names its id.
        using var s = new CadSession(KernelFactory.CreateMeshKernel());
        Kernels.Ok(s.Call("feature.box", new Dictionary<string, object?> { ["length"] = "40 mm", ["width"] = "10 mm", ["height"] = "10 mm" }), s);
        Kernels.Ok(s.Call("feature.box", new Dictionary<string, object?> { ["center_x"] = "60 mm", ["operation"] = "NewBody" }), s);
        // A thin cut through the middle splits the bar in two: the second piece is "<bar>/<cut>.1".
        Kernels.Ok(s.Call("feature.box", new Dictionary<string, object?> { ["length"] = "2 mm", ["width"] = "50 mm", ["height"] = "50 mm", ["z"] = "-20 mm", ["operation"] = "Cut" }), s);
        var (bar, other, cut) = (s.Doc.Features[0], s.Doc.Features[1], s.Doc.Features[2]);
        var piece = s.State.Bodies.Single(b => b.Key.Contains('/')).Key;
        Assert.True(piece.EndsWith("/" + cut.Id + ".1", StringComparison.Ordinal), piece);
        var mesh = s.State.Body(piece)!.Mesh(s.Kernel, s.Evaluator.Tessellation);
        var edge = mesh.Edges.FindIndex(x => x.Kind == CurveKind.Line && Math.Abs(x.Direction.Z) > 0.99);
        Kernels.Ok(s.Call("select.item", new { Kind = "Edge", Key = piece, Index = edge }), s);
        Kernels.Ok(s.Call("feature.fillet", new Dictionary<string, object?> { ["radius"] = "1 mm", ["tangent_chain"] = false }), s);
        var fillet = s.Doc.Features[3];
        Assert.Equal(FeatureHealth.Ok, fillet.Health, fillet.HealthMessage);
        Kernels.Ok(s.Call("feature.combine", new Dictionary<string, object?> { ["target"] = new List<string> { other.Id + ".0" }, ["tools"] = new List<string> { bar.Id + ".0" }, ["keep_tools"] = true }), s);
        var combine = s.Doc.Features[4];
        Assert.Equal(FeatureHealth.Ok, combine.Health, combine.HealthMessage);

        // The fillet uses a piece the cut made, so it cannot move before the cut, nor the cut after it.
        Assert.Equal(OpStatus.Cancelled, s.Call("timeline.reorder", new { Feature = fillet.Id, Index = 2 }));
        Assert.Equal(OpStatus.Cancelled, s.Call("timeline.reorder", new { Feature = cut.Id, Index = 3 }));
        // Combine names both boxes' bodies.
        Assert.Equal(OpStatus.Cancelled, s.Call("timeline.reorder", new { Feature = combine.Id, Index = 1 }));
        Assert.Equal(OpStatus.Cancelled, s.Call("timeline.reorder", new { Feature = other.Id, Index = 4 }));
        Assert.Equal(string.Join(",", bar.Id, other.Id, cut.Id, fillet.Id, combine.Id), string.Join(",", s.Doc.Features.Select(f => f.Id)));
        // Unrelated features still move past each other: the fillet does not use the second box.
        Kernels.Ok(s.Call("timeline.reorder", new { Feature = other.Id, Index = 3 }), s);
        Assert.Equal(string.Join(",", bar.Id, cut.Id, fillet.Id, other.Id, combine.Id), string.Join(",", s.Doc.Features.Select(f => f.Id)));
        Assert.True(s.Doc.Features.All(f => f.Health == FeatureHealth.Ok), string.Join("; ", s.Doc.Features.Select(f => $"{f.Name}: {f.HealthMessage}")));
    }

    [Test]
    public static void BooleanOperationsAndPatterns()
    {
        Kernels.ForEach((s, name) =>
        {
            Kernels.Ok(s.Call("feature.box", new Dictionary<string, object?> { ["length"] = "40 mm", ["width"] = "40 mm", ["height"] = "10 mm" }), s);
            Kernels.Ok(s.Call("feature.cylinder", new Dictionary<string, object?> { ["diameter"] = "10 mm", ["height"] = "30 mm", ["operation"] = "Cut" }), s);
            var expected = 40 * 40 * 10 - Math.PI * 25 * 10;
            Assert.RelNear(expected, Kernels.Volume(s), name == "mesh" ? 3e-3 : 1e-6);
            var key = s.State.Bodies[0].Key;
            Kernels.Ok(s.Call("feature.circular_pattern", new Dictionary<string, object?> { ["bodies"] = new List<string> { key }, ["count"] = "3", ["total_angle"] = "90 deg" }), s);
            Assert.Equal(3, s.State.Bodies.Count);
            Kernels.Ok(s.Call("feature.mirror", new Dictionary<string, object?> { ["bodies"] = new List<string> { key }, ["plane"] = "{\"Kind\":\"OriginYZ\"}" }), s);
            Assert.Equal(4, s.State.Bodies.Count);
        });
    }

    /// <summary>
    /// Cancel restores the parts of the document a feature dialog can change (features, marker, parameters,
    /// components, name counters, body overrides). This checks, for every feature type, that nothing else changes:
    /// the whole document after Cancel equals the one before the dialog opened, for a new feature started from a
    /// selection and for edits of existing features (components, a joint, hardware, an appearance in the design).
    /// </summary>
    /// <summary>
    /// A command run while a feature dialog is open (here hiding a body) records no undo step of its own: that step would
    /// hold the dialog's unfinished feature, and undo or redo after Cancel could bring the cancelled feature back.
    /// </summary>
    [Test]
    public static void CommandsDuringAFeatureDialogDoNotKeepItsFeature()
    {
        using var s = new CadSession(KernelFactory.CreateMeshKernel());
        Kernels.Ok(s.Call("feature.box", new Dictionary<string, object?> { ["length"] = "20 mm", ["width"] = "20 mm", ["height"] = "10 mm" }), s);
        var body = s.State.Bodies.Single().Key;
        var hide = new Dictionary<string, object?> { ["bodies"] = new List<string> { body }, ["toggle"] = false, ["visible"] = false };
        int steps = s.Undo.Steps.Count;

        // Cancel: the dialog's box is gone from every step, also after undo and redo.
        var cancelled = new BoxFeature();
        var edit = s.BeginFeatureEdit(cancelled, isNew: true);
        Kernels.Ok(s.Call("body.visibility", hide), s);
        Assert.Equal(steps, s.Undo.Steps.Count, "no step while the dialog is open");
        edit.Cancel();
        Assert.True(s.Undo.Steps.All(st => !st.Json.Contains($"\"{cancelled.Id}\"")), "no step holds the cancelled box");
        Assert.True(s.Doc.Meta(body).Visible, "Cancel restores the bodies as they were, shown");
        s.UndoStep(); s.RedoStep();
        Assert.Equal(1, s.Doc.Features.Count, "undo and redo do not bring the cancelled box back");

        // OK: the hide is part of the dialog's one step.
        var kept = new BoxFeature();
        var e2 = s.BeginFeatureEdit(kept, isNew: true);
        Kernels.Ok(s.Call("body.visibility", hide), s);
        e2.Commit();
        Assert.Equal(steps + 1, s.Undo.Steps.Count, "one step for the dialog");
        Assert.False(s.Doc.Meta(body).Visible);
        s.UndoStep();
        Assert.Equal(1, s.Doc.Features.Count);
        Assert.True(s.Doc.Meta(body).Visible, "undoing the dialog's step undoes the hide too");
    }

    /// <summary>
    /// While a Fillet dialog is open the design already shows the rounded body. Its inputs are edges of the body as
    /// it was before the round: that body (CadSession.InputState) is what the viewport picks from and marks the
    /// selection on. Picked on the preview instead, a second edge is numbered among the preview's edges, which are
    /// not the box's — the wrong edges lit up, and the borders of the round could be picked as if they were edges
    /// of the box.
    /// </summary>
    [Test]
    public static void AFeatureDialogPicksItsInputsOnTheBodyBeforeTheFeature()
    {
        Kernels.ForEach((s, kernel) =>
        {
            Kernels.Ok(s.Call("feature.box", new Dictionary<string, object?> { ["length"] = "40 mm", ["width"] = "30 mm", ["height"] = "20 mm" }), s);
            Assert.True(ReferenceEquals(s.InputState, s.State), "no dialog open: inputs come from the design as it is");
            var box = s.State.Bodies.Single();
            var boxMesh = box.Mesh(s.Kernel, s.Evaluator.Tessellation);
            // The four upright edges of the box, as indices into its mesh.
            var upright = Enumerable.Range(0, boxMesh.Edges.Count).Where(i => !boxMesh.Edges[i].IsSeam && Math.Abs(boxMesh.Edges[i].Direction.Z) > 0.99).ToList();
            Assert.Equal(4, upright.Count);
            BodyTopoRef Pick(int edge) => new(box.Key, TopoRef.Edge(s.InputState.Body(box.Key)!.Mesh(s.Kernel, s.Evaluator.Tessellation), edge));

            var fillet = new FilletFeature { Radius = "3 mm", TangentChain = false };
            fillet.Edges.Add(Pick(upright[0]));
            var edit = s.BeginFeatureEdit(fillet, isNew: true);
            Assert.Equal(FeatureHealth.Ok, fillet.Health, fillet.HealthMessage ?? "");
            // The design now holds the preview: another body object under the same key, with the round's own edges.
            var preview = s.State.Body(box.Key)!;
            Assert.False(ReferenceEquals(preview, box), "the preview replaced the body");
            var previewMesh = preview.Mesh(s.Kernel, s.Evaluator.Tessellation);
            Assert.True(previewMesh.Edges.Count(e => !e.IsSeam) > boxMesh.Edges.Count(e => !e.IsSeam), "the preview has edges the box has not");
            // The inputs are still picked on the box itself.
            Assert.True(ReferenceEquals(s.InputState.Body(box.Key), box), "inputs come from the body before the fillet");
            Assert.False(ReferenceEquals(s.InputState, s.State));

            // The other three edges, picked one by one while the preview changes under them: each is found again by its
            // own number, and the body ends with all four corners rounded.
            double sharp = s.Kernel.MassProperties(box.Shape!).Volume;
            for (int i = 1; i < 4; i++)
            {
                fillet.Edges.Add(Pick(upright[i]));
                // The picked edge as the viewport holds it: it stays selected although the preview no longer has it.
                s.Selection.Add(new SelItem(SelKind.Edge, box.Key, upright[i], fillet.Edges[^1].Topo));
                edit.Preview();
                Assert.Equal(FeatureHealth.Ok, fillet.Health, fillet.HealthMessage ?? "");
                Assert.True(ReferenceEquals(s.InputState.Body(box.Key), box), "still the box after another preview");
                Assert.Equal(i, s.Selection.Count, "picked edges stay selected through the preview");
            }
            // Four quarter-round corners of radius 3 over the height 20: (4 − π)·r²·h less than the sharp box.
            double expected = sharp - (4 - Math.PI) * 9 * 20;
            double rounded = Kernels.Volume(s);
            // (The mesh kernel's round is made of flat facets: a looser bound there.)
            Assert.True(Math.Abs(rounded - expected) < (kernel == "mesh" ? 2.0 : 1e-6), $"volume {rounded:R}, expected {expected:R}");

            edit.Commit();
            Assert.True(ReferenceEquals(s.InputState, s.State), "dialog closed: back to the design as it is");
            Assert.Equal(0, s.Selection.Count);

            // Editing the fillet later: its inputs are again the box, not the rounded body.
            var again = s.BeginFeatureEdit(s.Doc.Features.OfType<FilletFeature>().Single(), isNew: false);
            Assert.True(ReferenceEquals(s.InputState.Body(box.Key), box), "editing: inputs from before the fillet");
            again.Cancel();
            Assert.True(ReferenceEquals(s.InputState, s.State));
        });
    }

    /// <summary>
    /// A full round: both long edges of a plate's end face rounded with half the plate's thickness, so the two rounds
    /// meet and the end face is used up. The Tarazed kernel makes it exactly (one half-cylinder, volume by the formula).
    /// OpenCascade's fillet refuses a radius that leaves nothing of the face, and says so; a hair less (5.999 mm of 6)
    /// works there. The mesh kernel makes it in facets.
    /// </summary>
    [Test]
    public static void AFullRoundOnTheEndOfAPlate()
    {
        Kernels.ForEach((s, kernel) =>
        {
            Kernels.Ok(s.Call("feature.box", new Dictionary<string, object?> { ["length"] = "40 mm", ["width"] = "30 mm", ["height"] = "12 mm" }), s);
            Kernels.Ok(s.Call("select.edges", new Dictionary<string, object?> { ["body"] = "Body1", ["kind"] = "Y", ["near"] = "20, 0, 12" }), s);
            Kernels.Ok(s.Call("select.edges", new Dictionary<string, object?> { ["body"] = "Body1", ["kind"] = "Y", ["near"] = "20, 0, 0", ["extend"] = true }), s);
            s.Call("feature.fillet", new Dictionary<string, object?> { ["radius"] = "6 mm" });
            var fillet = s.Doc.Features.OfType<FilletFeature>().Single();
            // Two quarter rounds of radius 6 along the 30 mm edge: 2·(1 − π/4)·r²·30 less than the block.
            double expected = 40 * 30 * 12 - 2 * (1 - Math.PI / 4) * 36 * 30;
            if (kernel == "occt")
            {
                // If a later OpenCascade does make it, it has to be right; until then the refusal has to be a clear one.
                if (fillet.Health == FeatureHealth.Ok) Assert.True(Math.Abs(Kernels.Volume(s) - expected) < 1e-6, $"volume {Kernels.Volume(s):R}");
                else Assert.True(fillet.HealthMessage!.StartsWith("Fillet failed: the radius is too large"), fillet.HealthMessage);
                return;
            }
            Assert.Equal(FeatureHealth.Ok, fillet.Health, fillet.HealthMessage ?? "");
            Assert.True(Math.Abs(Kernels.Volume(s) - expected) < (kernel == "mesh" ? 5.0 : 1e-9), $"volume {Kernels.Volume(s):R}, expected {expected:R}");
        });
    }

    /// <summary>
    /// The log names what was done and what failed: a finished command as its script line, a feature that fails with
    /// its message and settings (also in a dialog that is then cancelled, which leaves nothing else behind), and the
    /// cancel itself. A failure is written once, not once per recompute of the preview.
    /// </summary>
    [Test]
    public static void TheLogSaysWhatWasDoneAndWhatFailed()
    {
        using var s = new CadSession(KernelFactory.CreateMeshKernel());
        var text = new StringWriter();
        _ = new ActivityLog(s, text);
        Kernels.Ok(s.Call("feature.box", new Dictionary<string, object?> { ["length"] = "40 mm", ["width"] = "30 mm", ["height"] = "20 mm" }), s);
        Assert.True(text.ToString().Contains("ops.feature.box("), text.ToString());

        var box = s.State.Bodies.Single();
        var mesh = box.Mesh(s.Kernel, s.Evaluator.Tessellation);
        int edge = Enumerable.Range(0, mesh.Edges.Count).First(i => !mesh.Edges[i].IsSeam);
        var fillet = new FilletFeature { Radius = "2 mm" };
        fillet.Edges.Add(new BodyTopoRef(box.Key, TopoRef.Edge(mesh, edge)));
        var edit = s.BeginFeatureEdit(fillet, isNew: true);
        Assert.False(text.ToString().Contains("FAILED"), text.ToString());
        // A radius the feature refuses, previewed twice: one failure line with the message and the settings.
        edit.Set("radius", "-1 mm");
        edit.Preview();
        var log = text.ToString();
        Assert.Equal(1, log.Split("FAILED").Length - 1, log);
        Assert.True(log.Contains("(in its dialog) FAILED: Fillet radius must be positive.") && log.Contains("radius=\"-1 mm\""), log);
        // Put right again, then cancelled.
        edit.Set("radius", "2 mm");
        Assert.True(text.ToString().Contains("ok now"), text.ToString());
        edit.Cancel();
        Assert.True(text.ToString().Contains("Fillet dialog cancelled; it had") && text.ToString().TrimEnd().EndsWith("tangent_chain=True"), text.ToString());

        // Committed: the command itself is the line.
        int before = text.ToString().Length;
        var kept = new FilletFeature { Radius = "2 mm" };
        kept.Edges.Add(new BodyTopoRef(box.Key, TopoRef.Edge(mesh, edge)));
        s.BeginFeatureEdit(kept, isNew: true).Commit();
        Assert.True(text.ToString()[before..].Contains("ops.feature.fillet("), text.ToString()[before..]);
    }

    [Test]
    public static void CancelledFeatureDialogsLeaveTheWholeDocumentAsItWas()
    {
        static string Diff(string a, string b)
        {
            int i = 0;
            while (i < Math.Min(a.Length, b.Length) && a[i] == b[i]) i++;
            int from = Math.Max(0, i - 60);
            return $"…{a.Substring(from, Math.Min(160, a.Length - from))}  /  …{b.Substring(from, Math.Min(160, b.Length - from))}";
        }
        using var s = new CadSession(KernelFactory.CreateMeshKernel());
        Kernels.Ok(s.Call("feature.box", new Dictionary<string, object?> { ["length"] = "40 mm", ["width"] = "30 mm", ["height"] = "10 mm", ["name"] = "Base box" }), s);
        Kernels.Ok(s.Call("component.from_bodies", new Dictionary<string, object?> { ["name"] = "Base", ["bodies"] = new List<string> { "Base box" } }), s);
        Kernels.Ok(s.Call("component.ground", new { Component = "Base" }), s);
        Kernels.Ok(s.Call("feature.box", new Dictionary<string, object?> { ["center_x"] = "100 mm", ["length"] = "20 mm", ["width"] = "20 mm", ["height"] = "5 mm", ["operation"] = "NewBody", ["name"] = "Lid box" }), s);
        Kernels.Ok(s.Call("component.from_bodies", new Dictionary<string, object?> { ["name"] = "Lid", ["bodies"] = new List<string> { "Lid box" } }), s);
        Kernels.Ok(s.Call("assembly.joint", new Dictionary<string, object?> { ["type"] = "Rigid", ["component1"] = "Lid", ["origin1"] = "face -Z", ["component2"] = "Base", ["origin2"] = "face +Z" }), s);
        Kernels.Ok(s.Call("sketch.create", new { Plane = "XY" }), s);
        Kernels.Ok(s.Call("sketch.circle", new { X = 5.0, Y = 5.0, Radius = 3.0 }), s);
        Kernels.Ok(s.Call("sketch.point", new { X = -5.0, Y = -5.0 }), s);
        var sk = s.ActiveSketchId!;
        Kernels.Ok(s.Call("sketch.finish"), s);
        Kernels.Ok(s.Call("select.item", new { Kind = "Profile", Key = sk, Index = 0 }), s);
        Kernels.Ok(s.Call("feature.extrude", new Dictionary<string, object?> { ["distance"] = "20 mm", ["operation"] = "Cut" }), s);
        Kernels.Ok(s.Call("select.item", new { Kind = "SketchPoint", Key = sk, Index = s.Doc.FindFeature<SketchFeature>(sk)!.Model.Points.Last().Id }), s);
        Kernels.Ok(s.Call("insert.hardware", new Dictionary<string, object?> { ["part"] = "nut_iso4032", ["size"] = "M4" }), s);
        Kernels.Ok(s.Call("body.appearance", new Dictionary<string, object?> { ["bodies"] = new List<string> { s.State.Bodies[0].Key }, ["material"] = "Brass" }), s);
        Assert.True(s.Doc.Features.All(f => f.Health == FeatureHealth.Ok), string.Join("; ", s.Doc.Features.Select(f => $"{f.Name}: {f.HealthMessage}")));
        var problems = new List<string>();

        // Edits of existing features: change up to two values (a live preview each), then Cancel.
        foreach (var id in s.Doc.Features.Select(f => f.Id).ToList())
        {
            var before = s.Snapshot();
            var f = s.Doc.FindFeature(id)!;
            var edit = s.BeginFeatureEdit(f, isNew: false);
            foreach (var p in edit.Rna.Properties.Where(p => p.IsExpr && p.IsVisible(f)).Take(2))
                edit.Set(p.Identifier, p.UnitKind == UnitKind.Angle ? "7 deg" : "7 mm");
            edit.Cancel();
            if (s.Snapshot() != before) problems.Add($"edit {f.Name}: {Diff(before, s.Snapshot())}");
        }

        // A new feature of every type, its inputs taken from a selection of a face, an edge, a profile and a body.
        var body = s.State.Bodies.First(b => b.Shape != null);
        var mesh = body.Mesh(s.Kernel, s.Evaluator.Tessellation);
        Kernels.Ok(s.Call("select.item", new { Kind = "Face", Key = body.Key, Index = Enumerable.Range(0, mesh.Faces.Count).First(i => mesh.FaceNormal(i).Z > 0.99) }), s);
        Kernels.Ok(s.Call("select.item", new { Kind = "Edge", Key = body.Key, Index = 0, Extend = true }), s);
        Kernels.Ok(s.Call("select.item", new { Kind = "Profile", Key = sk, Index = 0, Extend = true }), s);
        Kernels.Ok(s.Call("select.item", new { Kind = "Body", Key = body.Key, Extend = true }), s);
        var selection = s.Selection.Items.ToArray();
        foreach (var info in FeatureRegistry.All)
        {
            s.Selection.Set(selection);
            var before = s.Snapshot();
            var f = (Feature)Activator.CreateInstance(info.Type)!;
            f.InitFromSelection(s.Selection, s.State, s.Doc);
            s.BeginFeatureEdit(f, isNew: true).Cancel();
            if (s.Snapshot() != before) problems.Add($"new {info.IdName}: {Diff(before, s.Snapshot())}");
        }
        Assert.Empty(problems);
    }

    /// <summary>
    /// "Through all" reaches every body however far the profile is from them: here the profile plane is 500 mm above
    /// a 10 mm cube, or the cube's component is moved 400 mm away (bodies are stored in component coordinates).
    /// </summary>
    [Test]
    public static void ThroughAllReachesFarAndPlacedBodies() => Kernels.ForEach((s, name) =>
    {
        double tol = name == "mesh" ? 3e-3 : 1e-6;
        Kernels.Ok(s.Call("feature.box", new Dictionary<string, object?> { ["length"] = "10 mm", ["width"] = "10 mm", ["height"] = "10 mm", ["name"] = "Cube" }), s);
        Kernels.Ok(s.Call("feature.construction_plane", new Dictionary<string, object?> { ["mode"] = "Offset", ["reference"] = "XY", ["distance"] = "500 mm" }), s);
        var far = s.Doc.Features.Last().Id;
        // Extrude cut from the far plane down through the cube.
        Kernels.Ok(s.Call("sketch.create", new { Plane = far }), s);
        Kernels.Ok(s.Call("sketch.rectangle", new { X1 = -2.0, Y1 = -2.0, X2 = 2.0, Y2 = 2.0 }), s);
        Kernels.Ok(s.Call("sketch.point", new { X = 3.0, Y = 3.0 }), s);
        var sk = s.ActiveSketchId!;
        Kernels.Ok(s.Call("sketch.finish"), s);
        Kernels.Ok(s.Call("select.item", new { Kind = "Profile", Key = sk, Index = 0 }), s);
        Kernels.Ok(s.Call("feature.extrude", new Dictionary<string, object?> { ["extent"] = "ThroughAll", ["flip"] = true, ["operation"] = "Cut" }), s);
        Assert.RelNear(1000 - 160, Kernels.Volume(s), tol, "extrude from 500 mm above");
        // A through hole drilled from the far sketch's point (into the material = against the sketch normal).
        Kernels.Ok(s.Call("feature.hole", new Dictionary<string, object?> { ["point_sketch"] = sk, ["diameter"] = "2 mm", ["extent"] = "ThroughAll" }), s);
        Assert.RelNear(1000 - 160 - Math.PI * 10, Kernels.Volume(s), name == "mesh" ? 5e-3 : 1e-6, "hole from 500 mm above");

        // Both ways from the XY plane, with the cube's component moved 400 mm up and 300 mm along X.
        s.New();
        Kernels.Ok(s.Call("feature.box", new Dictionary<string, object?> { ["length"] = "10 mm", ["width"] = "10 mm", ["height"] = "10 mm", ["name"] = "Cube" }), s);
        Kernels.Ok(s.Call("component.from_bodies", new Dictionary<string, object?> { ["name"] = "Part", ["bodies"] = new List<string> { "Cube" } }), s);
        Kernels.Ok(s.Call("component.move", new { Component = s.Doc.Components.Single(c => c.Name == "Part").Id, X = 300.0, Y = 0.0, Z = 400.0 }), s);
        Kernels.Ok(s.Call("sketch.create", new { Plane = "YZ" }), s);
        // On YZ the sketch x runs along world Y and y along world Z: a 4 × 4 square through the cube's middle.
        Kernels.Ok(s.Call("sketch.rectangle", new { X1 = -2.0, Y1 = 403.0, X2 = 2.0, Y2 = 407.0 }), s);
        sk = s.ActiveSketchId!;
        Kernels.Ok(s.Call("sketch.finish"), s);
        Kernels.Ok(s.Call("select.item", new { Kind = "Profile", Key = sk, Index = 0 }), s);
        Kernels.Ok(s.Call("feature.extrude", new Dictionary<string, object?> { ["extent"] = "ThroughAll", ["operation"] = "Cut" }), s);
        Assert.RelNear(1000 - 160, Kernels.Volume(s), tol, "extrude towards a moved component");
        Kernels.Ok(s.Call("timeline.set_property", new { Feature = s.Doc.Features.Last().Id, Property = "flip", Value = "True" }), s);
        Assert.RelNear(1000, Kernels.Volume(s), tol, "flipped away from it: nothing to cut");
        Kernels.Ok(s.Call("timeline.set_property", new { Feature = s.Doc.Features.Last().Id, Property = "extent", Value = "ThroughAllBothSides" }), s);
        Assert.RelNear(1000 - 160, Kernels.Volume(s), tol, "both sides");
    });

    [Test]
    public static void IntersectLeavesBodiesItOnlyOverlapsByBoundingBox() => Kernels.ForEach((s, name) =>
    {
        double tol = name == "mesh" ? 5e-3 : 1e-6;
        // A ring: 40 × 40 × 10 plate with a Ø30 hole. A Ø5 cylinder in the hole lies inside the ring's bounding box but
        // does not touch its material, so an automatic Intersect must leave the ring alone (as Fusion does).
        Kernels.Ok(s.Call("feature.box", new Dictionary<string, object?> { ["length"] = "40 mm", ["width"] = "40 mm", ["height"] = "10 mm" }), s);
        Kernels.Ok(s.Call("feature.cylinder", new Dictionary<string, object?> { ["diameter"] = "30 mm", ["height"] = "10 mm", ["operation"] = "Cut" }), s);
        var ring = s.State.Bodies.Single().Key;
        var v0 = Kernels.Volume(s);
        Kernels.Ok(s.Call("feature.cylinder", new Dictionary<string, object?> { ["diameter"] = "5 mm", ["height"] = "10 mm", ["operation"] = "Intersect" }), s);
        Assert.Equal(ring, s.State.Bodies.Single().Key, "the ring is still there");
        Assert.RelNear(v0, Kernels.Volume(s), 1e-9);
        Assert.Equal(FeatureHealth.Warning, s.Doc.Features.Last().Health, "nothing to intersect is reported");
        // A tool that does overlap still intersects: the corner square [10, 20]² less the bit of it inside the hole.
        Kernels.Ok(s.Call("feature.box", new Dictionary<string, object?> { ["center_x"] = "15 mm", ["center_y"] = "15 mm", ["length"] = "10 mm", ["width"] = "10 mm", ["height"] = "10 mm", ["operation"] = "Intersect" }), s);
        var expected = 10 * (100 - SquareInsideDisc(15));
        Assert.Equal(ring, s.State.Bodies.Single().Key);
        Assert.RelNear(expected, Kernels.Volume(s), tol);
        // An explicitly chosen target is not skipped: intersecting it with a tool it does not overlap is reported
        // (OpenCascade removes the body with a warning, the mesh kernel fails the feature).
        Kernels.Ok(s.Call("feature.cylinder", new Dictionary<string, object?> { ["diameter"] = "5 mm", ["height"] = "10 mm", ["operation"] = "Intersect", ["target_bodies"] = new List<string> { ring } }), s);
        Assert.NotEqual(FeatureHealth.Ok, s.Doc.Features.Last().Health);
    });

    [Test]
    public static void JoinLeavesBodiesItOnlyOverlapsByBoundingBox() => Kernels.ForEach((s, name) =>
    {
        // The ring of the Intersect test, and a Ø5 peg in its hole joined automatically: the peg touches nothing, so it
        // becomes a body of its own and the ring keeps its key and volume (as in Fusion).
        Kernels.Ok(s.Call("feature.box", new Dictionary<string, object?> { ["length"] = "40 mm", ["width"] = "40 mm", ["height"] = "10 mm" }), s);
        Kernels.Ok(s.Call("feature.cylinder", new Dictionary<string, object?> { ["diameter"] = "30 mm", ["height"] = "10 mm", ["operation"] = "Cut" }), s);
        var ring = s.State.Bodies.Single().Key;
        double Vol(string key) => s.Kernel.MassProperties(s.State.Bodies.Single(b => b.Key == key).Shape!).Volume;
        var v0 = Vol(ring);
        Kernels.Ok(s.Call("feature.cylinder", new Dictionary<string, object?> { ["diameter"] = "5 mm", ["height"] = "10 mm", ["operation"] = "Join" }), s);
        Assert.Equal(2, s.State.Bodies.Count(b => b.Shape != null), "the peg is a body of its own");
        Assert.RelNear(v0, Vol(ring), 1e-9, "the ring is as it was, under its own key");
        var peg = s.State.Bodies.Single(b => b.Key != ring).Key;
        // A block across the ring's corner and over its hole joins the ring only (the peg is out of its reach).
        Kernels.Ok(s.Call("feature.box", new Dictionary<string, object?> { ["center_x"] = "15 mm", ["center_y"] = "15 mm", ["length"] = "10 mm", ["width"] = "10 mm", ["height"] = "10 mm", ["operation"] = "Join" }), s);
        Assert.Equal(2, s.State.Bodies.Count(b => b.Shape != null));
        Assert.RelNear(v0 + 10 * SquareInsideDisc(15), Vol(ring), name == "mesh" ? 5e-3 : 1e-6, "the ring with the block's part over its hole");
        Assert.RelNear(Math.PI * 2.5 * 2.5 * 10, Vol(peg), name == "mesh" ? 1e-2 : 1e-9, "the peg untouched");
    });

    /// <summary>
    /// Join asks first whether tool and body are plainly apart by their meshes (EvalContext.PlainlyApart), which
    /// saves a whole union when they are; the answers must be the ones the union gave. An L-shaped body and blocks
    /// in its notch, where every block's box overlaps the L's box: well clear of it, a hair clear of it (too near
    /// for the meshes to say, the union decides), touching it, and one wholly inside its solid.
    /// </summary>
    [Test]
    public static void JoinToldApartByMeshIsAsTheUnionTellsIt() => Kernels.ForEach((s, name) =>
    {
        Kernels.Ok(s.Call("feature.box", new Dictionary<string, object?> { ["length"] = "40 mm", ["width"] = "40 mm", ["height"] = "10 mm" }), s);
        Kernels.Ok(s.Call("feature.box", new Dictionary<string, object?> { ["center_x"] = "10 mm", ["center_y"] = "10 mm", ["length"] = "20 mm", ["width"] = "20 mm", ["height"] = "10 mm", ["operation"] = "Cut" }), s);
        var ell = s.State.Bodies.Single().Key;
        double Vol(string key) => s.Kernel.MassProperties(s.State.Bodies.Single(b => b.Key == key).Shape!).Volume;
        double tol = name == "mesh" ? 1e-6 : 1e-9;
        Assert.RelNear(12000, Vol(ell), tol);
        void Block(string x, string y, string size) =>
            Kernels.Ok(s.Call("feature.box", new Dictionary<string, object?> { ["center_x"] = x, ["center_y"] = y, ["length"] = size, ["width"] = size, ["height"] = "10 mm", ["operation"] = "Join" }), s);
        Block("14 mm", "14 mm", "6 mm");
        Assert.Equal(2, s.State.Bodies.Count(b => b.Shape != null), "11 mm clear of both walls of the notch: a body of its own");
        Assert.RelNear(12000, Vol(ell), tol, "and the L as it was");
        Block("3.2 mm", "10 mm", "6 mm");
        Assert.Equal(3, s.State.Bodies.Count(b => b.Shape != null), "0.2 mm clear of a wall: still a body of its own");
        Assert.RelNear(12000, Vol(ell), tol);
        Block("-10 mm", "-10 mm", "4 mm");
        Assert.Equal(3, s.State.Bodies.Count(b => b.Shape != null), "wholly inside the L's solid: taken into the L");
        Assert.RelNear(12000, Vol(ell), tol);
        Block("5 mm", "-20 mm", "10 mm");
        Assert.Equal(3, s.State.Bodies.Count(b => b.Shape != null), "half in the L and half out below it: joined to the L");
        Assert.RelNear(12000 + 500, Vol(ell), tol, "the half that was outside");
    });

    /// <summary>Area of the square [10, 20]² that lies inside a circle of radius r centred on the origin.</summary>
    private static double SquareInsideDisc(double r)
    {
        // Numerical: midpoint rule over x, the circle's height clipped to [10, 20].
        int n = 200000; double a = 0, h = 10.0 / n;
        for (int i = 0; i < n; i++)
        {
            var x = 10 + (i + 0.5) * h;
            var y = x < r ? Math.Sqrt(r * r - x * x) : 0;
            a += Math.Clamp(y - 10, 0, 10) * h;
        }
        return a;
    }

    [Test]
    public static void SaveLoadKeepsHistoryAndGeometry()
    {
        Kernels.ForEach((s, _) =>
        {
            Kernels.Block(s, 25, 15, "8 mm");
            var path = Path.Combine(Path.GetTempPath(), $"tarazed-test-{Guid.NewGuid():N}.apx");
            try
            {
                Kernels.Ok(s.Call("wm.save", new { FilePath = path, Comment = "first" }), s);
                Kernels.Ok(s.Call("timeline.set_property", new { Feature = s.Doc.Features.Last().Id, Property = "distance", Value = "16 mm" }), s);
                Kernels.Ok(s.Call("wm.save", new { FilePath = path }), s);
                var states = s.History.Entries.Count;
                var vol = Kernels.Volume(s);
                s.New();
                Assert.Equal(0, s.State.Bodies.Count);
                s.Open(path);
                Assert.RelNear(vol, Kernels.Volume(s), 1e-9);
                Assert.True(s.History.Entries.Count >= states, $"history {s.History.Entries.Count} < {states}");
                Assert.Equal(2, s.History.VersionCount);
                var v1 = s.History.Entries.First(e => e.Version == "v1");
                Assert.Equal("first", v1.Comment);
                s.RestoreHistory(v1.Id);
                Assert.RelNear(25 * 15 * 8, Kernels.Volume(s), 1e-6);
                Assert.True(s.Journal.Entries.Any(j => j.Operator == "feature.extrude"));
            }
            finally { File.Delete(path); }
        });
    }

    [Test]
    public static void StepExportImportRoundTrip()
    {
        Kernels.ForEach((s, name) =>
        {
            Kernels.Block(s, 30, 20, "10 mm");
            Kernels.Ok(s.Call("feature.box", new Dictionary<string, object?> { ["center_x"] = "60 mm", ["operation"] = "NewBody" }), s);
            var vol = Kernels.Volume(s);
            var path = Path.Combine(Path.GetTempPath(), $"tarazed-rt-{name}-{Guid.NewGuid():N}.step");
            try
            {
                Kernels.Ok(s.Call("export.file", new { FilePath = path }), s);
                Assert.True(new FileInfo(path).Length > 1000);
                s.New();
                Kernels.Ok(s.Call("insert.file", new { FilePath = path }), s);
                Assert.Equal(2, s.State.Bodies.Count);
                Assert.RelNear(vol, Kernels.Volume(s), name == "mesh" ? 1e-3 : 1e-5);
                // Imported bodies are editable: cut them, chosen under Bodies (an inserted part is changed only when
                // chosen, the author's ruling of 21 Dec 2026).
                Kernels.Ok(s.Call("feature.cylinder", new Dictionary<string, object?> { ["diameter"] = "4 mm", ["height"] = "50 mm", ["operation"] = "Cut", ["center_x"] = "15 mm", ["center_y"] = "10 mm", ["target_bodies"] = s.State.Bodies.Select(b => b.Key).ToList() }), s);
                Assert.True(Kernels.Volume(s) < vol);
            }
            finally { File.Delete(path); }
        });
    }

    [Test]
    public static void StlExportImport()
    {
        using var s = new CadSession(KernelFactory.CreateMeshKernel());
        Kernels.Ok(s.Call("feature.sphere", new Dictionary<string, object?> { ["diameter"] = "20 mm" }), s);
        var path = Path.Combine(Path.GetTempPath(), $"tarazed-{Guid.NewGuid():N}.stl");
        try
        {
            Kernels.Ok(s.Call("export.file", new { FilePath = path }), s);
            s.New();
            Kernels.Ok(s.Call("insert.file", new { FilePath = path }), s);
            Assert.Equal(1, s.State.Bodies.Count);
            var v = s.State.Bodies[0].Shape != null ? s.Kernel.MassProperties(s.State.Bodies[0].Shape!).Volume : s.State.Bodies[0].CachedMesh!.Volume();
            Assert.RelNear(4.0 / 3 * Math.PI * 1000, v, 0.02);
        }
        finally { File.Delete(path); }
    }

    [Test]
    public static void ConsoleScript()
    {
        Kernels.ForEach((s, _) =>
        {
            var c = new ConsoleInterpreter(s);
            var outText = c.ExecuteScript(@"
param w = 30 mm
param h = w / 2
ops.sketch.create(plane=""XY"")
ops.sketch.rectangle(x1=0, y1=0, x2=w, y2=h)
ops.sketch.finish()
ops.select.item(kind=""Profile"", key=""Sketch1"", index=0)
ops.feature.extrude(distance=""h"", operation=""NewBody"")
= w * h
");
            Assert.False(outText.Contains("Error"), outText);
            Assert.RelNear(30 * 15 * 15, Kernels.Volume(s), 1e-4);
            Assert.True(outText.Contains("450"), outText);
            var replay = s.Journal.Entries.Where(j => j.Operator == "feature.extrude").Select(j => j.ToScript()).First();
            Assert.True(replay.StartsWith("ops.feature.extrude(", StringComparison.Ordinal), replay);
            Assert.True(c.Execute("help ops.feature.fillet").Contains("radius"));
        });
    }

    [Test]
    public static void SketchDimensionsAreModelParameters()
    {
        Kernels.ForEach((s, _) =>
        {
            Kernels.Ok(s.Call("sketch.create", new { Plane = "XY" }), s);
            Kernels.Ok(s.Call("sketch.circle", new { X = 0.0, Y = 0.0, Radius = 5.0 }), s);
            var sk = s.ActiveSketch!;
            var circle = sk.Model.Curves.Single(c => c.Type == TarazedCad.Sketching.SkCurveType.Circle).Id;
            Kernels.Ok(s.Call("param.add", new { Name = "dia", Expression = "18 mm" }), s);
            Kernels.Ok(s.Call("sketch.dimension", new { Type = "Diameter", Entities = circle.ToString(), Value = "dia" }), s);
            Assert.Near(9, sk.Model.Curve(circle).Radius, 1e-6);
            Kernels.Ok(s.Call("sketch.finish"), s);
            var pname = sk.DimensionParams.Values.Single();
            Assert.NotNull(s.Result!.Parameters.Find(pname));
            Kernels.Ok(s.Call("select.item", new { Kind = "Profile", Key = sk.Id, Index = 0 }), s);
            Kernels.Ok(s.Call("feature.extrude", new Dictionary<string, object?> { ["distance"] = "10 mm" }), s);
            Assert.RelNear(Math.PI * 81 * 10, Kernels.Volume(s), 2e-3);
            Kernels.Ok(s.Call("param.set", new { Name = "dia", Expression = "10 mm" }), s);
            Assert.RelNear(Math.PI * 25 * 10, Kernels.Volume(s), 2e-3);
        });
    }

    [Test]
    public static void HoleAndShell()
    {
        Kernels.ForEach((s, name) =>
        {
            Kernels.Ok(s.Call("feature.box", new Dictionary<string, object?> { ["length"] = "40 mm", ["width"] = "40 mm", ["height"] = "20 mm" }), s);
            var body = s.State.Bodies[0];
            var mesh = body.Mesh(s.Kernel, s.Evaluator.Tessellation);
            var top = Enumerable.Range(0, mesh.Faces.Count).First(i => mesh.Faces[i].Kind == SurfaceKind.Plane && mesh.FaceNormal(i).Z > 0.99);
            Kernels.Ok(s.Call("select.item", new { Kind = "Face", Key = body.Key, Index = top }), s);
            Kernels.Ok(s.Call("feature.shell", new Dictionary<string, object?> { ["thickness"] = "2 mm" }), s);
            Assert.Equal(FeatureHealth.Ok, s.Doc.Features.Last().Health, s.Doc.Features.Last().HealthMessage);
            Assert.RelNear(40 * 40 * 20 - 36 * 36 * 18, Kernels.Volume(s), 1e-3);
        });
    }

    [Test]
    public static void FeatureEditSessionPreviewAndCancel()
    {
        using var s = new CadSession(KernelFactory.CreateMeshKernel());
        Kernels.Block(s, 10, 10, "10 mm");
        var before = Json.Serialize(s.Doc, compact: true);
        var f = s.Doc.Features.Last();
        var edit = s.BeginFeatureEdit(f, isNew: false);
        edit.Set("distance", "40 mm");
        Assert.RelNear(4000, Kernels.Volume(s), 1e-6);
        edit.Cancel();
        Assert.RelNear(1000, Kernels.Volume(s), 1e-6);
        Assert.Equal(before, Json.Serialize(s.Doc, compact: true));
        var edit2 = s.BeginFeatureEdit(new BoxFeature(), isNew: true);
        edit2.Set("center_x", "50 mm");
        edit2.Commit();
        Assert.Equal(2, s.State.Bodies.Count);
        Assert.True(s.Undo.UndoLabel == "Box");
    }

    [Test]
    public static void UndoKeepsFileNameAndRepeatSkipsFileCommands()
    {
        using var s = new CadSession(KernelFactory.CreateMeshKernel());
        Kernels.Block(s, 20, 10, "5 mm");
        var path = Path.Combine(Path.GetTempPath(), $"tarazed-name-{Guid.NewGuid():N}.apx");
        try
        {
            Kernels.Ok(s.Call("wm.save", new { FilePath = path }), s);
            var name = Path.GetFileNameWithoutExtension(path);
            Assert.Equal(name, s.Doc.Name);
            // Repeat Last repeats the modelling command, not the save.
            Assert.Equal("feature.extrude", s.LastCall?.IdName);
            Assert.True(s.UndoStep());
            Assert.Equal(name, s.Doc.Name, "undo past the save renamed the design");
            Assert.True(s.RedoStep());
            Assert.Equal(name, s.Doc.Name);
        }
        finally { File.Delete(path); }
    }

    [Test]
    public static void OperatorRegistryHasEverything()
    {
        foreach (var id in new[] { "feature.extrude", "feature.fillet", "feature.shell", "sketch.create", "sketch.constrain_horizontal", "param.add", "history.restore", "wm.save", "export.file", "insert.file" })
            Assert.NotNull(OperatorRegistry.Find(id), $"missing {id}");
        Assert.True(FeatureRegistry.All.Count >= 25, $"{FeatureRegistry.All.Count} features");
    }
}

public static class RenderBridgeTests
{
    [Test]
    public static void ImportedColoursPickElectronicsMaterials()
    {
        string Kind(string hex) => TarazedCad.Core.RenderBridge.RenderService.ImportedColourMaterial(TarazedCad.Imaging.ColorRgba.FromHex(hex)).Name;
        Assert.Equal("Imported gold", Kind("DCB45A"));          // ENIG pads / gold pins
        Assert.Equal("Imported copper", Kind("B8733D"));
        Assert.Equal("Imported metal", Kind("C8C8C8"));         // tin / steel pins, shields
        Assert.Equal("Imported solder mask", Kind("1A5C2E"));   // green board
        Assert.Equal("Imported solder mask", Kind("0F3319"));   // dark green board stays a board
        Assert.Equal("Imported solder mask", Kind("1E3C8C"));   // blue board
        Assert.Equal("Imported black", Kind("262626"));         // moulded package
        Assert.Equal("Imported plastic", Kind("F0F0F0"));       // white connector housing
        Assert.Equal("Imported plastic", Kind("C83228"));       // red plastic
        var gold = TarazedCad.Core.RenderBridge.RenderService.ImportedColourMaterial(TarazedCad.Imaging.ColorRgba.FromHex("DCB45A"));
        Assert.Near(1, gold.Metallic, 1e-6);
    }

    [Test]
    public static void GlbImportKeepsHierarchyMaterialsTexturesAndUvs()
    {
        using var s = new CadSession(KernelFactory.CreateMeshKernel());
        var path = Path.Combine(AppContext.BaseDirectory, "Data", "textured_board.glb");
        Kernels.Ok(s.Call("insert.file", new Dictionary<string, object?> { ["file_path"] = path }), s);
        Assert.Equal(2, s.State.Bodies.Count);
        var board = s.State.Bodies.Single(b => b.SourceName == "Board");
        var chip = s.State.Bodies.Single(b => b.SourceName == "Chip");
        Assert.True(board.SourceMaterial?.BaseColorTexture is { Width: 128, Height: 96 }, "board PNG texture");
        Assert.True(chip.SourceMaterial?.BaseColorTexture is { Width: 64, Height: 32 }, "chip JPEG texture");
        Assert.Near(0.5, board.SourceMaterial!.Roughness, 1e-6);
        Assert.Near(0, board.SourceMaterial.Metallic, 1e-6);
        // Separate components mirror the node tree.
        Assert.True(board.ComponentId != chip.ComponentId, "child node gets its own component");

        var bm = board.Mesh(s.Kernel, s.Evaluator.Tessellation);
        Assert.Equal(bm.Positions.Count, bm.UVs.Count);
        var bb = bm.Bounds();
        // 40 × 30 × 1.6 mm, Z up (glTF Y), glTF depth (Z) along CAD −Y.
        Assert.Near(40, bb.Max.X - bb.Min.X, 1e-4); Assert.Near(30, bb.Max.Y - bb.Min.Y, 1e-4); Assert.Near(1.6, bb.Max.Z - bb.Min.Z, 1e-4);
        Assert.Near(0, bb.Min.Z, 1e-6);
        // Image top-left (uv 0,0) on the top face sits at the back-left corner, so the artwork reads correctly from the top.
        int corner = Enumerable.Range(0, bm.VertexCount).First(i => bm.Normals[i].Z > 0.9 && bm.UVs[i].X < 1e-6 && bm.UVs[i].Y < 1e-6);
        Assert.True(bm.Positions[corner].ApproxEquals(new Vec3d(-20, 15, 1.6), 1e-4), $"uv(0,0) at {bm.Positions[corner]}");

        var cb = chip.Mesh(s.Kernel, s.Evaluator.Tessellation).Bounds();
        Assert.Near(6, cb.Max.X - cb.Min.X, 1e-4); Assert.Near(10, cb.Max.Y - cb.Min.Y, 1e-4);   // rotated 90° about up
        Assert.Near(5, (cb.Max.X + cb.Min.X) / 2, 1e-4); Assert.Near(1.6, cb.Min.Z, 1e-4);

        // The renderer takes the textured materials and UVs (smoke render).
        var cam = TarazedCad.Core.RenderBridge.RenderService.FrameAll(s, new Vec3d(-1, 1.2, -0.8), 0.6, 1.5);
        var scene = TarazedCad.Core.RenderBridge.RenderService.BuildScene(s, cam);
        Assert.True(scene.Instances.All(i => i.Material.BaseColorTexture != null), "instances keep their textures");
        using var tracer = new TarazedCad.Rendering.PathTracer(scene, new TarazedCad.Rendering.RenderSettings { Width = 48, Height = 32, SamplesPerPixel = 2, Denoise = false });
        var img = tracer.Render(CancellationToken.None);
        Assert.True(img.Pixels.Any(v => v > 0), "rendered something");
    }

    [Test]
    public static void DecalsPlaceTextOnBodySidesAndRender()
    {
        using var s = new CadSession(KernelFactory.CreateMeshKernel());
        Kernels.Ok(s.Call("feature.box", new Dictionary<string, object?> { ["length"] = "40 mm", ["width"] = "20 mm", ["height"] = "4 mm" }), s);
        var key = s.State.Bodies.Single().Key;
        Kernels.Ok(s.Call("body.decal", new Dictionary<string, object?> { ["bodies"] = new List<string> { key }, ["text"] = "CHIP01", ["side"] = "+Z", ["size"] = "3 mm", ["offset_x"] = "5 mm", ["finish"] = "LaserMark" }), s);
        Kernels.Ok(s.Call("body.decal", new Dictionary<string, object?> { ["bodies"] = new List<string> { key }, ["text"] = "FRONT", ["side"] = "Front", ["size"] = "1.5 mm" }), s);
        Assert.Equal(2, s.Doc.Decals.Count);
        var mesh = s.State.Bodies.Single().Mesh(s.Kernel, s.Evaluator.Tessellation);
        var decals = TarazedCad.Core.RenderBridge.DecalService.ForBody(s.Doc, key, mesh);
        Assert.Equal(2, decals.Count);
        var top = decals[0];
        var bb = mesh.Bounds();
        Assert.Near(bb.Max.Z, top.Origin.Z, 1e-9);
        Assert.Near((bb.Min.X + bb.Max.X) / 2 + 5, top.Origin.X, 1e-9);
        Assert.True(top.Normal.ApproxEquals(Vec3d.UnitZ, 1e-12), "top decal faces +Z");
        // Set in the system's interface font, so how wide depends on the font: Segoe UI (Windows) makes "CHIP01" 2.85 times
        // as wide as tall, the wider Linux fonts over 3. A decal sized as a square would be 1: twice is the line of text.
        Assert.True(top.Width > top.Height * 2, $"text is wide: {top.Width} × {top.Height}");
        Assert.True(decals[1].Normal.ApproxEquals(-Vec3d.UnitY, 1e-12), "front decal faces −Y");
        // Same decal and mesh → the cached instance comes back (the viewport keys GPU patches on it).
        Assert.True(ReferenceEquals(top, TarazedCad.Core.RenderBridge.DecalService.ForBody(s.Doc, key, mesh)[0]), "decal placement is cached");
        // Patch covers part of the top face only, with UVs inside the artwork.
        var patch = TarazedCad.Rendering.DecalProjector.BuildPatch(mesh, top, 0.01);
        Assert.True(patch.TriangleCount > 0, "decal patch on the top face");
        Assert.True(patch.UVs.All(u => u.X is >= -1e-9 and <= 1 + 1e-9 && u.Y is >= -1e-9 and <= 1 + 1e-9), "patch UVs in range");
        Assert.True(patch.Positions.All(p => Math.Abs(p.Z - (bb.Max.Z + 0.01)) < 1e-6), "patch lies on the top face (lifted)");
        // Undo removes the decal (document data).
        Kernels.Ok(s.Call("ed.undo"), s);
        Assert.Equal(1, s.Doc.Decals.Count);
        // Path-traced: a white decal on a black box brightens the pixels it covers.
        Kernels.Ok(s.Call("ed.redo"), s);
        s.Doc.Meta(key).Material = "Aluminum - Anodized Black";
        s.Doc.Decals[0].Color = TarazedCad.Imaging.ColorRgba.White;
        s.Doc.Decals[0].Size = 8;
        var cam = new TarazedCad.Rendering.RenderCamera { Position = new Vec3d(0, 0, 200), Target = Vec3d.Zero, Up = Vec3d.UnitY, FovY = 0.25 };
        float Mean(bool withDecals)
        {
            var saved = s.Doc.Decals.ToList();
            if (!withDecals) s.Doc.Decals.Clear();
            var scene = TarazedCad.Core.RenderBridge.RenderService.BuildScene(s, cam);
            scene.Environment = TarazedCad.Rendering.PhotoBoxEnvironment.Create("Grey Room");
            using var tracer = new TarazedCad.Rendering.PathTracer(scene, new TarazedCad.Rendering.RenderSettings { Width = 40, Height = 40, SamplesPerPixel = 8, Denoise = false, Seed = 3 });
            var img = tracer.Render(CancellationToken.None);
            s.Doc.Decals.Clear(); s.Doc.Decals.AddRange(saved);
            float sum = 0;
            for (int y = 15; y < 25; y++) for (int x = 12; x < 28; x++) sum += img.Pixels[(y * 40 + x) * 4 + 1];
            return sum;
        }
        Assert.True(Mean(true) > Mean(false) * 1.5f, "decal text shows up in the render");
    }

    private static CadSession ImportFeatures(string animation = "", double time = 0)
    {
        var s = new CadSession(KernelFactory.CreateMeshKernel());
        var path = Path.Combine(AppContext.BaseDirectory, "Data", "features.glb");
        Kernels.Ok(s.Call("insert.file", new Dictionary<string, object?> { ["file_path"] = path }), s);
        if (animation.Length > 0)
        {
            var f = s.Doc.Features.OfType<ImportFeature>().Single();
            f.Animation = animation; f.AnimationTime = time;
            s.Recompute();
        }
        return s;
    }

    private static ShapeMesh MeshOfBody(CadSession s, string name) =>
        s.State.Bodies.Single(b => b.SourceName == name).Mesh(s.Kernel, s.Evaluator.Tessellation);

    [Test]
    public static void GltfVertexColoursTextureTransformAndAlphaMode()
    {
        using var s = ImportFeatures();
        var body = s.State.Bodies.Single(b => b.SourceName == "Quad");
        var mesh = body.Mesh(s.Kernel, s.Evaluator.Tessellation);
        Assert.Equal(mesh.Positions.Count, mesh.Colors.Count);
        Assert.True(mesh.Colors.Any(c => c.R > 0.99f && c.G < 0.01f), "red vertex colour");
        var mat = body.SourceMaterial!;
        Assert.Equal(TarazedCad.Materials.AlphaMode.Mask, mat.AlphaMode);
        var tex = mat.BaseColorTexture!;
        Assert.True(tex.HasUvTransform, "KHR_texture_transform kept");
        // uv' = 2·uv + (0.5, 0): uv.u = 0.125 → 0.75 (opaque half), 0.375 → 1.25 ≡ 0.25 (cut-out half).
        Assert.Near(1, tex.Sample(0.125f, 0.3f).W, 1e-3);
        Assert.Near(0, tex.Sample(0.375f, 0.3f).W, 1e-3);
    }

    [Test]
    public static void GltfMorphTargetsSkinsQuantizationAndAnimationPose()
    {
        using (var s = ImportFeatures())
        {
            // Morph weight 0.5 lifts vertex 2 by 5 mm (glTF +Y = CAD +Z); node translation 50 mm along X.
            var morph = MeshOfBody(s, "Morph");
            Assert.True(morph.Positions.Any(p => p.ApproxEquals(new Vec3d(70, 0, 5), 1e-4)), "morphed vertex at (70, 0, 5)");
            // Skinned arm in the rest pose: straight along X at the skeleton (glTF z 50 mm → CAD y −50); the skinned
            // node's own translation is ignored.
            var arm = MeshOfBody(s, "Arm");
            Assert.True(arm.Positions.Any(p => p.ApproxEquals(new Vec3d(20, -50, 0), 1e-4)), "arm tip at rest");
            Assert.True(arm.Bounds().Max.X < 20.001, "skinned node transform ignored");
            // KHR_mesh_quantization: SHORT positions with node scale 1e-4 m.
            var quant = MeshOfBody(s, "Quant");
            Assert.True(quant.Positions.Any(p => p.ApproxEquals(new Vec3d(130, 0, 0), 1e-4)), "quantized vertex at (130, 0, 0)");
            Assert.True(quant.Positions.Any(p => p.ApproxEquals(new Vec3d(100, 10, 0), 1e-4)), "quantized vertex at (100, 10, 0)");
        }
        using (var s = ImportFeatures("Bend", 1))
        {
            // J1 (at 10 mm) turned 90° about glTF +Z: the tip swings up to (10, −50, 10).
            var arm = MeshOfBody(s, "Arm");
            Assert.True(arm.Positions.Any(p => p.ApproxEquals(new Vec3d(10, -50, 10), 1e-4)), $"bent tip; got {string.Join(" ", arm.Positions)}");
        }
        using (var s = ImportFeatures("Bend", 0.5))
        {
            // Halfway: slerp to 45°.
            var arm = MeshOfBody(s, "Arm");
            double c = 10 * Math.Cos(Math.PI / 4);
            Assert.True(arm.Positions.Any(p => p.ApproxEquals(new Vec3d(10 + c, -50, c), 1e-4)), "tip at 45°");
        }
    }

    /// <summary>Vertex at <paramref name="p"/> of a triangle facing +Z.</summary>
    private static int TopCorner(ShapeMesh m, Vec3d p)
    {
        for (int t = 0; t < m.TriangleCount; t++)
        {
            var (a, b, c) = m.Triangle(t);
            if (Vec3d.Cross(b - a, c - a).Normalized().Z < 0.9) continue;
            for (int k = 0; k < 3; k++) if (m.Positions[m.Indices[3 * t + k]].ApproxEquals(p, 1e-4)) return m.Indices[3 * t + k];
        }
        throw new AssertionException($"no top-facing corner at {p}");
    }

    [Test]
    public static void ConvertedGltfSolidsKeepTheirTextures() => Kernels.ForEach((s, kernel) =>
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Data", "textured_board.glb");
        Kernels.Ok(s.Call("insert.file", new Dictionary<string, object?> { ["file_path"] = path }), s);
        var f = s.Doc.Features.OfType<ImportFeature>().Single();
        f.ConvertMeshes = true;
        s.Recompute();
        var board = s.State.Bodies.Single(b => b.SourceName == "Board");
        Assert.True(board.Shape != null, "converted to a solid");
        var shown = board.Appearance(board.Mesh(s.Kernel, s.Evaluator.Tessellation));
        Assert.Equal(shown.Positions.Count, shown.UVs.Count);
        // The top face keeps the file's mapping: uv (0, 0) at the back-left corner (corners are per triangle after the transfer).
        int corner = TopCorner(shown, new Vec3d(-20, 15, 1.6));
        Assert.True(shown.UVs[corner].ApproxEquals(new Vec2d(0, 0), 1e-6), $"uv at corner {shown.UVs[corner]}");
        // Moving the solid moves its texture with it.
        Kernels.Ok(s.Call("select.item", new { Kind = "Body", Key = board.Key }), s);
        Kernels.Ok(s.Call("feature.move", new Dictionary<string, object?> { ["dx"] = "100 mm" }), s);
        var moved = s.State.Bodies.Single(b => b.Key == board.Key);
        var shownMoved = moved.Appearance(moved.Mesh(s.Kernel, s.Evaluator.Tessellation));
        int c2 = TopCorner(shownMoved, new Vec3d(80, 15, 1.6));
        Assert.True(shownMoved.UVs[c2].ApproxEquals(new Vec2d(0, 0), 1e-6), $"uv after move {shownMoved.UVs[c2]}");
    });

    [Test]
    public static void CompressedGltfVariantsImportLikeTheOriginal()
    {
        (Box3d Bounds, int Triangles, bool Uvs, TarazedCad.Imaging.ImageTexture? Tex)[] Load(string file)
        {
            using var s = new CadSession(KernelFactory.CreateMeshKernel());
            Kernels.Ok(s.Call("insert.file", new Dictionary<string, object?> { ["file_path"] = Path.Combine(AppContext.BaseDirectory, "Data", file) }), s);
            return s.State.Bodies.OrderBy(b => b.SourceName).Select(b =>
            {
                var m = b.Mesh(s.Kernel, s.Evaluator.Tessellation);
                return (m.Bounds(), m.TriangleCount, m.UVs.Count == m.Positions.Count, b.SourceMaterial?.BaseColorTexture);
            }).ToArray();
        }
        var original = Load("textured_board.glb");
        foreach (var variant in new[] { "textured_board_draco.glb", "textured_board_meshopt.glb", "textured_board_webp.glb", "textured_board_ktx2.glb" })
        {
            var v = Load(variant);
            Assert.Equal(original.Length, v.Length);
            for (int i = 0; i < v.Length; i++)
            {
                Assert.True(v[i].Bounds.Min.ApproxEquals(original[i].Bounds.Min, 0.01) && v[i].Bounds.Max.ApproxEquals(original[i].Bounds.Max, 0.01),
                    $"{variant}: bounds {v[i].Bounds.Min}..{v[i].Bounds.Max} vs {original[i].Bounds.Min}..{original[i].Bounds.Max}");
                Assert.Equal(original[i].Triangles, v[i].Triangles);
                Assert.True(v[i].Uvs, $"{variant}: UVs");
                var (a, b) = (original[i].Tex!, v[i].Tex);
                Assert.True(b != null && b.Width == a.Width && b.Height == a.Height, $"{variant}: texture {b?.Width}×{b?.Height}");
                var ca = a.Average(); var cb = b!.Average();
                Assert.True(Math.Abs(ca.X - cb.X) + Math.Abs(ca.Y - cb.Y) + Math.Abs(ca.Z - cb.Z) < 0.05, $"{variant}: texture colour {cb} vs {ca}");
            }
        }
    }

    [Test]
    public static void GltfSecondUvSetOcclusionLightsCamerasAndAnimator()
    {
        using var s = ImportFeatures();
        var quad = s.State.Bodies.Single(b => b.SourceName == "Quad");
        var mesh = quad.Mesh(s.Kernel, s.Evaluator.Tessellation);
        Assert.Equal(mesh.Positions.Count, mesh.UVs2.Count);
        Assert.True(mesh.UVs2.Any(u => u.ApproxEquals(new Vec2d(0.5, 0.5), 1e-6)), "second UV set = first / 2");
        var occ = quad.SourceMaterial!.OcclusionTexture;
        Assert.True(occ != null && occ.UvSet == 1, "occlusion map on UV set 1");
        Assert.Near(0.8, quad.SourceMaterial.OcclusionStrength, 1e-6);

        // Lights in world mm (glTF units kept: candela / lux).
        var spot = s.State.Lights.Single(l => l.Name == "Spot");
        Assert.Equal("spot", spot.Type);
        Assert.True(spot.Position.ApproxEquals(new Vec3d(0, 0, 100), 1e-6), $"spot at {spot.Position}");
        Assert.True(spot.Direction.ApproxEquals(-Vec3d.UnitZ, 1e-6), $"spot points {spot.Direction}");
        Assert.Near(2000, spot.Range, 1e-6); Assert.Near(0.5, spot.OuterCone, 1e-9); Assert.Near(50, spot.Intensity, 1e-9);
        var sun = s.State.Lights.Single(l => l.Name == "Sun");
        Assert.True(sun.Direction.ApproxEquals(Vec3d.UnitY, 1e-6), $"sun direction {sun.Direction}");
        // In renderer units: 50 cd → 50·π/1000·10⁶; 3 lux → 3·π/1000.
        var rl = TarazedCad.Core.RenderBridge.RenderService.SceneLights(s.State.Lights, 1).ToList();
        Assert.Near(50 * Math.PI * 1000, rl.Single(l => l.Name == "Spot").Intensity, 1e-6);
        Assert.Near(3 * Math.PI / 1000, rl.Single(l => l.Name == "Sun").Intensity, 1e-12);
        var cam = TarazedCad.Core.RenderBridge.RenderService.FrameAll(s, new Vec3d(-1, 1, -1), 0.6, 1.5);
        Assert.True(TarazedCad.Core.RenderBridge.RenderService.BuildScene(s, cam).Lights.Count == 2, "scene lights reach the renderer");
        s.Doc.Render.SceneLights = false;
        Assert.True(TarazedCad.Core.RenderBridge.RenderService.BuildScene(s, cam).Lights.Count == 0, "scene lights can be switched off");

        // The camera became a named view.
        var view = s.Doc.Views.Single(v => v.Name == "Front cam");
        Assert.True(view.Eye.ApproxEquals(new Vec3d(10, -200, 10), 1e-6), $"view eye {view.Eye}");
        Assert.True((view.Target - view.Eye).Normalized().ApproxEquals(Vec3d.UnitY, 1e-6), "view looks along +Y");
        Assert.True(view.Up.ApproxEquals(Vec3d.UnitZ, 1e-6), "view up +Z");
        Assert.Near(0.5, view.FovY, 1e-9);

        // Animator: re-poses the skinned arm without re-importing.
        var arm = s.State.Bodies.Single(b => b.SourceName == "Arm");
        Assert.True(arm.PoseSource != null && arm.PosePart >= 0, "arm is re-posable");
        Assert.Equal("Bend", arm.PoseSource!.Animations.Single().Name);
        Assert.Near(1, arm.PoseSource.Animations[0].Duration, 1e-6);
        var posed = arm.PoseSource.Pose(0, 1)[arm.PosePart]!;
        Assert.True(posed.Positions.Any(p => p.ApproxEquals(new Vec3d(10, -50, 10), 1e-4)), "pose at t = 1");
        var half = arm.PoseSource.Pose(0, 0.5)[arm.PosePart]!;
        double c = 10 * Math.Cos(Math.PI / 4);
        Assert.True(half.Positions.Any(p => p.ApproxEquals(new Vec3d(10 + c, -50, c), 1e-4)), "pose at t = 0.5");
        // The quad does not move: the animator hands back the same mesh between poses.
        var q0 = arm.PoseSource.Pose(0, 0.2)[quad.PosePart]; var q1 = arm.PoseSource.Pose(0, 0.7)[quad.PosePart];
        Assert.True(ReferenceEquals(q0, q1), "static parts are reused");
    }

    [Test]
    public static void SectionAnalysisCutsRendersOnBothKernels()
    {
        Kernels.ForEach((s, name) =>
        {
            Kernels.Ok(s.Call("feature.box", new Dictionary<string, object?> { ["length"] = "40 mm", ["width"] = "30 mm", ["height"] = "10 mm" }), s);
            Kernels.Ok(s.Call("feature.cylinder", new Dictionary<string, object?> { ["diameter"] = "10 mm", ["height"] = "30 mm", ["operation"] = "Cut" }), s);
            Kernels.Ok(s.Call("inspect.section", new Dictionary<string, object?> { ["plane"] = "YZ" }), s);
            var sec = s.Doc.Section;
            Assert.True(sec.Enabled && sec.Plane == "YZ", "section on");
            Assert.Near(0, sec.Offset, 1e-6, "default cut through the middle");
            var cam = TarazedCad.Core.RenderBridge.RenderService.FrameAll(s, new Vec3d(-1, 1.2, -0.8), 0.6, 1.5);
            var scene = TarazedCad.Core.RenderBridge.RenderService.BuildScene(s, cam);
            var plane = sec.CutPlane;
            Assert.True(scene.Instances.SelectMany(i => i.Mesh.Positions.Select(p => i.Transform.TransformPoint(p))).All(p => plane.SignedDistance(p) <= 1e-6), $"{name}: nothing on the removed side");
            var cap = scene.Instances.Single(i => i.Name.EndsWith("(cut)"));
            double area = 0;
            for (int t = 0; t < cap.Mesh.TriangleCount; t++) { var (a, b, c) = cap.Mesh.Triangle(t); area += Vec3d.Cross(b - a, c - a).Length / 2; }
            // The YZ cut through the middle crosses the hole: 30 × 10 minus the hole's 10 × 10 strip.
            Assert.RelNear(30 * 10 - 10 * 10, area, name == "mesh" ? 2e-2 : 2e-3, $"{name}: cap area");
            // Saved with the design.
            Kernels.Ok(s.Call("inspect.section", new Dictionary<string, object?> { ["offset"] = "-5 mm", ["flip"] = true }), s);
            var file = Path.Combine(Path.GetTempPath(), $"section-{name}-{Guid.NewGuid():N}.apx");
            try
            {
                s.Save(file);
                using var s2 = new CadSession(s.Kernel);
                s2.Open(file);
                var r = s2.Doc.Section;
                Assert.True(r.Enabled && r.Plane == "YZ" && r.Flip && Math.Abs(r.Offset + 5) < 1e-9 && r.Caps, "section round trip");
            }
            finally { File.Delete(file); }
            Kernels.Ok(s.Call("inspect.section", new Dictionary<string, object?> { ["enabled"] = false }), s);
            Assert.True(!s.Doc.Section.Enabled && !TarazedCad.Core.RenderBridge.RenderService.BuildScene(s, cam).Instances.Any(i => i.Name.EndsWith("(cut)")), "off again");
        });
    }

    [Test]
    public static void AutosaveWritesClearsAndRecovers()
    {
        var dir = Path.Combine(Path.GetTempPath(), "tarazedcad-autosave-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var s = new CadSession(KernelFactory.CreateMeshKernel());
            var auto = new Autosave(s, dir, TimeSpan.FromMinutes(2));
            var t0 = new DateTime(2026, 11, 1, 12, 0, 0, DateTimeKind.Utc);
            Assert.True(!auto.Tick(t0), "nothing to save in a clean design");
            Kernels.Ok(s.Call("feature.box", new Dictionary<string, object?> { ["length"] = "40 mm", ["width"] = "30 mm", ["height"] = "10 mm" }), s);
            Assert.True(auto.Tick(t0) && File.Exists(auto.ArchivePath), "first change autosaves");
            Kernels.Ok(s.Call("feature.cylinder", new Dictionary<string, object?> { ["diameter"] = "10 mm", ["height"] = "30 mm", ["operation"] = "Cut" }), s);
            Assert.True(!auto.Tick(t0.AddMinutes(1)), "waits for the interval");
            Assert.True(auto.Tick(t0.AddMinutes(2.5)), "then saves again");
            Assert.True(!auto.Tick(t0.AddMinutes(9)), "no new changes, no new autosave");
            Assert.Equal(0, Autosave.FindOrphans(dir).Count); // this process is alive

            // Pretend the process died: the same files under a process id that is not running.
            var orphanApx = Path.Combine(dir, "autosave-999999.apx");
            File.Copy(auto.ArchivePath, orphanApx);
            var json = File.ReadAllText(auto.InfoPath).Replace($"\"ProcessId\":{Environment.ProcessId}", "\"ProcessId\":999999");
            File.WriteAllText(Path.ChangeExtension(orphanApx, ".json"), json);
            var orphans = Autosave.FindOrphans(dir);
            Assert.Equal(1, orphans.Count);
            using var s2 = new CadSession(KernelFactory.CreateMeshKernel());
            Autosave.Recover(s2, orphans[0]);
            Assert.True(s2.IsDirty && s2.FilePath == null, "recovered as an unsaved, untitled design");
            Assert.RelNear(40 * 30 * 10 - Math.PI * 25 * 10, Kernels.Volume(s2), 3e-3);
            Assert.True(!File.Exists(orphanApx), "recovered autosave removed");

            // Saving the design removes its autosave.
            var file = Path.Combine(dir, "saved.apx");
            s.Save(file);
            auto.Tick(t0.AddMinutes(10));
            Assert.True(!File.Exists(auto.ArchivePath) && !File.Exists(auto.InfoPath), "autosave cleared after save");
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    [Test]
    public static void OpenSampleBuildsTheShippedScripts()
    {
        if (SampleLibrary.Directory == null) return; // running outside the repository / package
        Assert.True(SampleLibrary.Names().Contains("fillets.apxs") && SampleLibrary.Names().Contains("board_case.apxs"), "samples listed");
        foreach (var n in SampleLibrary.Names())
        {
            var label = SampleLibrary.Label(n);
            Assert.True(label.Length is > 3 and <= 56 && !label.Contains('('), $"menu label of {n}: '{label}'");
            Assert.True(SampleLibrary.Description(n)?.StartsWith(label.TrimEnd('…')) == true, $"tooltip of {n}");
        }
        using var s = new CadSession(KernelFactory.CreateMeshKernel());
        var cwd = Environment.CurrentDirectory;
        Kernels.Ok(s.Call("wm.open_sample", new Dictionary<string, object?> { ["name"] = "fillets" }), s);
        Assert.Equal("fillets", s.Doc.Name);
        Assert.True(s.State.Bodies.Count > 0 && s.Doc.Features.All(f => f.Health != FeatureHealth.Error), "sample built");
        Assert.Equal(cwd, Environment.CurrentDirectory);
        Assert.Equal(OpStatus.Cancelled, s.Call("wm.open_sample", new Dictionary<string, object?> { ["name"] = "no_such_sample" }));
    }

    private sealed class AnsweringHost(bool answer) : IUiHost
    {
        public int Asked;
        public void Report(ReportLevel level, string message) { }
        public void ShowFeatureDialog(FeatureEditSession session) { }
        public void EnterSketch(string sketchFeatureId) { }
        public void ExitSketch() { }
        public string? PickFile(string title, bool save, IReadOnlyList<(string Label, string Pattern)> filters, string? defaultName = null) => null;
        public void Redraw() { }
        public bool Confirm(string title, string message, string acceptLabel = "OK") { Asked++; return answer; }
    }

    [Test]
    public static void NewOpenAndSampleAskBeforeDiscardingUnsavedChanges()
    {
        using var s = new CadSession(KernelFactory.CreateMeshKernel());
        var no = new AnsweringHost(false);
        s.Ui = no;
        Kernels.Ok(s.Call("feature.box", new Dictionary<string, object?> { ["length"] = "10 mm", ["width"] = "10 mm", ["height"] = "10 mm" }), s);
        Assert.True(s.IsDirty);
        Assert.Equal(OpStatus.Cancelled, s.Call("wm.new"));
        var path = Path.Combine(Path.GetTempPath(), $"tarazed-guard-{Guid.NewGuid():N}.apx");
        try
        {
            using (var other = new CadSession(KernelFactory.CreateMeshKernel())) { Kernels.Ok(other.Call("wm.save", new Dictionary<string, object?> { ["file_path"] = path }), other); }
            Assert.Equal(OpStatus.Cancelled, s.Call("wm.open", new Dictionary<string, object?> { ["file_path"] = path }));
            if (SampleLibrary.Directory != null) Assert.Equal(OpStatus.Cancelled, s.Call("wm.open_sample", new Dictionary<string, object?> { ["name"] = "fillets" }));
            Assert.Equal(1, s.Doc.Features.Count, "the design is kept");
            Assert.True(no.Asked >= 2, "asked each time");
            s.Ui = new AnsweringHost(true);
            Kernels.Ok(s.Call("wm.open", new Dictionary<string, object?> { ["file_path"] = path }), s);
            Assert.Equal(0, s.Doc.Features.Count);
            // A saved design is replaced without asking.
            var never = new AnsweringHost(false);
            s.Ui = never;
            Kernels.Ok(s.Call("wm.new"), s);
            Assert.Equal(0, never.Asked);
        }
        finally { File.Delete(path); s.Ui = null; }
    }

    [Test]
    public static void RenderStylesMapToRenderSettings()
    {
        var r = new RenderSetup();
        Assert.Equal(RenderQuality.Medium, r.Quality);
        r.Quality = RenderQuality.Final; Assert.Equal(2048, r.Samples);
        r.Samples = 300; Assert.Equal(RenderQuality.Custom, r.Quality);
        r.Quality = RenderQuality.Custom; Assert.Equal(300, r.Samples, "Custom keeps the sample count");

        r.Samples = 128; r.Exposure = 2.5; r.ToneMapping = TarazedCad.Imaging.ToneMapping.AgX;
        var real = TarazedCad.Core.RenderBridge.RenderService.Settings(r);
        Assert.Equal(TarazedCad.Rendering.RenderStyle.Realistic, real.Style);
        Assert.Equal(128, real.SamplesPerPixel); Assert.Near(2.5, real.Exposure, 1e-6); Assert.Equal(TarazedCad.Imaging.ToneMapping.AgX, real.ToneMapping);

        r.Style = TarazedCad.Rendering.RenderStyle.Cartoon; r.Cartoon.LineWidth = 4; r.Cartoon.ShadeBands = 4; r.CreaseAngle = Math.PI / 4;
        var toon = TarazedCad.Core.RenderBridge.RenderService.Settings(r);
        Assert.Equal(17, toon.SamplesPerPixel, "≈1.5·√128 anti-aliasing samples");
        Assert.Near(1, toon.Exposure, 1e-6); Assert.Equal(TarazedCad.Imaging.ToneMapping.None, toon.ToneMapping);
        Assert.False(toon.Denoise);
        Assert.Near(4, toon.StyleOptions.LineWidth, 1e-6); Assert.Equal(4, toon.StyleOptions.ShadeBands); Assert.Near(45, toon.StyleOptions.CreaseAngle, 1e-4);

        // Each style keeps its own colours; the script op switches style, quality and the current style's line width.
        using var s = new CadSession(KernelFactory.CreateMeshKernel());
        Kernels.Ok(s.Call("render.setup", new Dictionary<string, object?> { ["style"] = "blueprint", ["quality"] = "draft", ["line_width"] = 3.0 }), s);
        Assert.Equal(TarazedCad.Rendering.RenderStyle.Blueprint, s.Doc.Render.Style);
        Assert.Equal(32, s.Doc.Render.Samples);
        Assert.Near(3, s.Doc.Render.Blueprint.LineWidth, 1e-9);
        Assert.Near(2.5, s.Doc.Render.Cartoon.LineWidth, 1e-9, "other styles untouched");
        Assert.Equal(TarazedCad.Imaging.ColorRgba.FromHex("#1C4C8C"), s.Doc.Render.StyleOptions().Background!.Value);
        Assert.Equal(OpStatus.Cancelled, s.Call("render.setup", new Dictionary<string, object?> { ["style"] = "realistic", ["line_width"] = 2.0 }));
        // Round trip through the document JSON.
        var json = System.Text.Json.JsonSerializer.Serialize(s.Doc.Render);
        var back = System.Text.Json.JsonSerializer.Deserialize<RenderSetup>(json)!;
        Assert.Equal(TarazedCad.Rendering.RenderStyle.Realistic, back.Style);
        Assert.Near(3, back.Blueprint.LineWidth, 1e-9);
    }

    [Test]
    public static void RenderLightAnglesAreSetResetAndMapped()
    {
        var r = new RenderSetup { Style = TarazedCad.Rendering.RenderStyle.Cartoon };
        var (a, h) = r.EffectiveLight()!.Value;
        Assert.Near(-45, a * 180 / Math.PI, 1e-9, "illustrated default: front-left");
        Assert.Near(45, h * 180 / Math.PI, 1e-9, "illustrated default: 45° up");
        r.LightAngle = Math.PI / 2; r.LightHeight = Math.PI / 6;
        var o = r.StyleOptions();
        Assert.Near(90, o.LightAzimuth, 1e-4); Assert.Near(30, o.LightElevation, 1e-4);
        Assert.True(o.LightFollowsCamera);
        Assert.Near(0.42, o.ShadowBrightness, 1e-6);

        // Realistic: the effective light is the studio's key soft box, until it is aimed.
        r.Style = TarazedCad.Rendering.RenderStyle.Realistic; r.LightAngle = null; r.LightHeight = null;
        var studio = r.EffectiveLight()!.Value;
        Assert.True(studio.Angle < 0 && studio.Height > 0, $"studio key from the front-left, above: {studio}");

        using var s = new CadSession(KernelFactory.CreateMeshKernel());
        Kernels.Ok(s.Call("render.setup", new Dictionary<string, object?> { ["light_angle"] = 3 * Math.PI, ["light_height"] = 2.0 }), s);
        Assert.Near(Math.PI, Math.Abs(s.Doc.Render.LightAngle!.Value), 1e-9, "angle wrapped to ±180°");
        Assert.Near(89 * Math.PI / 180, s.Doc.Render.LightHeight!.Value, 1e-9, "height clamped below straight up");
        var aimed = s.Doc.Render.EffectiveLight()!.Value;
        Assert.Near(Math.PI, Math.Abs(aimed.Angle), 1e-6); Assert.Near(89 * Math.PI / 180, aimed.Height, 1e-6);
        Assert.True(s.UndoStep());
        Assert.Null(s.Doc.Render.LightAngle);
        Assert.True(s.RedoStep());
        Kernels.Ok(s.Call("render.setup", new Dictionary<string, object?> { ["reset_light"] = true }), s);
        Assert.Null(s.Doc.Render.LightAngle); Assert.Null(s.Doc.Render.LightHeight);

        var json = System.Text.Json.JsonSerializer.Serialize(new RenderSetup { LightAngle = 0.5, LightHeight = 0.25 });
        var back = System.Text.Json.JsonSerializer.Deserialize<RenderSetup>(json)!;
        Assert.Near(0.5, back.LightAngle!.Value, 1e-12); Assert.Near(0.25, back.LightHeight!.Value, 1e-12);
    }

    [Test]
    public static void RenderDeviceIsSetMappedAndSaved()
    {
        var r = new RenderSetup();
        Assert.Equal(TarazedCad.Rendering.RenderDevice.Auto, r.Device);
        Assert.Equal(TarazedCad.Rendering.RenderDevice.Auto, TarazedCad.Core.RenderBridge.RenderService.Settings(r).Device);
        using var s = new CadSession(KernelFactory.CreateMeshKernel());
        Kernels.Ok(s.Call("render.setup", new Dictionary<string, object?> { ["device"] = "gpu" }), s);
        Assert.Equal(TarazedCad.Rendering.RenderDevice.Gpu, s.Doc.Render.Device);
        Assert.Equal(TarazedCad.Rendering.RenderDevice.Gpu, TarazedCad.Core.RenderBridge.RenderService.Settings(s.Doc.Render).Device);
        Kernels.Ok(s.Call("render.setup", new Dictionary<string, object?> { ["device"] = "CPU" }), s);
        Assert.Equal(TarazedCad.Rendering.RenderDevice.Cpu, s.Doc.Render.Device);
        Assert.True(s.UndoStep());
        Assert.Equal(TarazedCad.Rendering.RenderDevice.Gpu, s.Doc.Render.Device);
        // Saved by name in the document JSON; files from before the option open as Auto.
        var json = System.Text.Json.JsonSerializer.Serialize(s.Doc.Render, TarazedCad.Core.Serialization.Json.Options);
        Assert.True(json.Contains("\"Device\": \"Gpu\""), json);
        Assert.Equal(TarazedCad.Rendering.RenderDevice.Gpu, System.Text.Json.JsonSerializer.Deserialize<RenderSetup>(json, TarazedCad.Core.Serialization.Json.Options)!.Device);
        var old = System.Text.Json.JsonSerializer.Deserialize<RenderSetup>("{\"Samples\": 64}", TarazedCad.Core.Serialization.Json.Options)!;
        Assert.Equal(TarazedCad.Rendering.RenderDevice.Auto, old.Device);
        // The dropdown reads Auto / CPU / GPU ([Display] names); other enums keep their split-word labels.
        var device = RnaStruct.For(typeof(RenderSetup)).Find("Device")!;
        Assert.Equal("Auto|CPU|GPU", string.Join("|", device.EnumLabels));
        Assert.Equal("Auto|Cpu|Gpu", string.Join("|", device.EnumNames));
        Assert.True(RnaProperty.EnumLabelsOf(typeof(PropSubtype)).Contains("Topo Selection"));
    }

    [Test]
    public static void RenderBenchmarkReportsBothDevicesInTheConsole()
    {
        using var s = new CadSession(KernelFactory.CreateMeshKernel());
        Kernels.Ok(s.Call("feature.box", new Dictionary<string, object?> { ["length"] = "40 mm", ["width"] = "30 mm", ["height"] = "20 mm" }), s);
        var console = new ConsoleInterpreter(s);
        Assert.Equal("{'FINISHED'}", console.Execute("ops.render.setup(width=64, height=40)"));
        string? status = null;
        s.Reported += (_, m) => status = m;
        var output = console.Execute("ops.render.benchmark(samples=1)");
        Console.WriteLine("    " + output.Replace("\n", "\n    "));
        var lines = output.Split('\n');
        Assert.Equal("{'FINISHED'}", lines[0]);
        Assert.True(lines[1].StartsWith("Info: Render benchmark: 64×40, 1 spp per device", StringComparison.Ordinal), output);
        Assert.True(lines[2].Trim().StartsWith("CPU: ", StringComparison.Ordinal) && lines[2].Contains("Mrays/s"), output);
        Assert.True(lines[3].Trim().StartsWith("GPU", StringComparison.Ordinal), output);
        // A 64×40 render at 128 spp is small: Auto keeps it on the CPU (or says why there is no GPU).
        Assert.True(lines[4].Trim() is "Auto → CPU (small render)" || lines[4].Trim().StartsWith("CPU (", StringComparison.Ordinal), output);
        Assert.True(status != null && status.StartsWith("Benchmark 64×40, 1 spp: CPU ", StringComparison.Ordinal) && status.EndsWith(lines[4].Trim(), StringComparison.Ordinal), status);
    }

    [Test]
    public static void ConstructionVisibilityHidesAllOrNamedAndUndoes()
    {
        using var s = new CadSession(KernelFactory.CreateMeshKernel());
        Kernels.Ok(s.Call("feature.construction_plane", new Dictionary<string, object?> { ["mode"] = "Offset", ["reference"] = "XY", ["distance"] = "5 mm", ["name"] = "Top" }), s);
        Kernels.Ok(s.Call("feature.construction_plane", new Dictionary<string, object?> { ["mode"] = "Offset", ["reference"] = "XZ", ["distance"] = "2 mm", ["name"] = "Side" }), s);
        string top = s.Doc.Features[0].Id, side = s.Doc.Features[1].Id;
        Kernels.Ok(s.Call("view.construction", new Dictionary<string, object?> { ["visible"] = false }), s);
        Assert.True(s.Doc.HiddenItems.Contains(top) && s.Doc.HiddenItems.Contains(side), "all hidden");
        Assert.True(s.Doc.HiddenItems.Contains("origin"), "origin stays hidden");
        Kernels.Ok(s.Call("view.construction", new Dictionary<string, object?> { ["items"] = new List<string> { "side" }, ["visible"] = true }), s);
        Assert.True(s.Doc.HiddenItems.Contains(top) && !s.Doc.HiddenItems.Contains(side), "named one shown");
        Assert.Equal(OpStatus.Cancelled, s.Call("view.construction", new Dictionary<string, object?> { ["items"] = new List<string> { "Nope" } }));
        Kernels.Ok(s.Call("ed.undo"), s);
        Assert.True(s.Doc.HiddenItems.Contains(side), "undo hides it again");
    }

    [Test]
    public static void SetPoseStoresAnimationPoseAndUndoes()
    {
        using var s = ImportFeatures();
        Vec3d Tip() => s.State.Bodies.Single(b => b.SourceName == "Arm").Mesh(s.Kernel, s.Evaluator.Tessellation)
            .Positions.MaxBy(p => p.Z + p.X)!;
        var rest = Tip();
        Kernels.Ok(s.Call("insert.set_pose", new Dictionary<string, object?> { ["animation"] = "Bend", ["time"] = 1.0 }), s);
        var f = s.Doc.Features.OfType<ImportFeature>().Single();
        Assert.Equal("Bend", f.Animation);
        Assert.Near(1, f.AnimationTime, 1e-12);
        Assert.True(s.State.Bodies.Single(b => b.SourceName == "Arm").Mesh(s.Kernel, s.Evaluator.Tessellation)
            .Positions.Any(p => p.ApproxEquals(new Vec3d(10, -50, 10), 1e-4)), "stored pose at t = 1");
        Assert.Equal(OpStatus.Cancelled, s.Call("insert.set_pose", new Dictionary<string, object?> { ["animation"] = "Nope" }));
        Kernels.Ok(s.Call("ed.undo"), s);
        Assert.Equal("", s.Doc.Features.OfType<ImportFeature>().Single().Animation);
        Assert.True(Tip().ApproxEquals(rest, 1e-9), "undo restores the rest pose");
    }
}
