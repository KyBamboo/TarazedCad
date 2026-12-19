using TarazedCad.Core.Features;
using TarazedCad.Core.Session;
using TarazedCad.Kernel;
using TarazedCad.Mathematics;
using TarazedCad.Sketching;
using TarazedCad.Testing;

/// <summary>
/// Dimension value labels are document state: the placing click goes in with the dimension's own undo step
/// (sketch.dimension Label), a drag is one undo step (sketch.move_dimension_label) and the placement survives undo,
/// redo, save and open — without ever changing the dimension's value or the geometry.
/// </summary>
public static class SketchDimensionLabelTests
{
    private static Vec2d LabelOf(SketchModel m, int dim) => m.DimensionLabel(m.Constraint(dim), 1);

    [Test]
    public static void DimensionLabelSurvivesUndoRedoSaveAndOpen()
    {
        using var s = new CadSession(KernelFactory.CreateMeshKernel());
        Kernels.Ok(s.Call("sketch.create", new { Plane = "XY" }), s);
        Kernels.Ok(s.Call("sketch.arc", new { X1 = 60.0, Y1 = 65.0, Xm = 15.0, Ym = 20.0, X2 = 60.0, Y2 = -25.0 }), s);
        var sk = s.ActiveSketch!;
        var arc = sk.Model.Curves.Single(c => c.Type == SkCurveType.Arc).Id;
        var placed = new Vec2d(-5, 14);
        Kernels.Ok(s.Call("sketch.dimension", new Dictionary<string, object?> { ["type"] = "Radius", ["entities"] = arc.ToString(), ["value"] = "40 mm", ["label"] = placed }), s);
        var dim = sk.Model.Constraints.Single(c => c.IsDimension).Id;
        // The label is stored relative to the arc's centre, so after the 45 → 40 mm solve it sits where it was clicked.
        Assert.True(LabelOf(s.ActiveSketch!.Model, dim).ApproxEquals(placed, 1e-9), $"placed at {LabelOf(s.ActiveSketch!.Model, dim)}");
        Assert.Near(40, s.ActiveSketch!.Model.CurveRadius(s.ActiveSketch!.Model.Curve(arc)), 1e-6);

        var steps = s.Undo.Current;
        var moved = new Vec2d(130, -40);
        Kernels.Ok(s.Call("sketch.move_dimension_label", new Dictionary<string, object?> { ["constraint"] = dim, ["label"] = moved }), s);
        Assert.Equal(steps + 1, s.Undo.Current, "one undo step");
        Assert.Equal("Move Dimension", s.Undo.UndoLabel);
        var m = s.ActiveSketch!.Model;
        Assert.True(LabelOf(m, dim).ApproxEquals(moved, 1e-9));
        Assert.Near(40, m.Constraint(dim).Value, 1e-9, "value unchanged");
        Assert.Near(40, m.CurveRadius(m.Curve(arc)), 1e-6, "geometry unchanged");

        Assert.True(s.UndoStep());
        Assert.True(LabelOf(s.ActiveSketch!.Model, dim).ApproxEquals(placed, 1e-9), "undo puts the label back");
        Assert.True(s.RedoStep());
        Assert.True(LabelOf(s.ActiveSketch!.Model, dim).ApproxEquals(moved, 1e-9), "redo moves it again");
        // Undoing the dimension itself and redoing it brings the placing click back with it.
        Assert.True(s.UndoStep()); Assert.True(s.UndoStep());
        Assert.False(s.ActiveSketch!.Model.Constraints.Any(c => c.IsDimension));
        Assert.True(s.RedoStep());
        Assert.True(LabelOf(s.ActiveSketch!.Model, dim).ApproxEquals(placed, 1e-9), "redo of the dimension keeps its placement");
        Assert.True(s.RedoStep());

        Kernels.Ok(s.Call("sketch.finish"), s);
        var file = Path.Combine(Path.GetTempPath(), $"dimlabel-{Guid.NewGuid():N}.apx");
        try
        {
            s.Save(file);
            using var s2 = new CadSession(KernelFactory.CreateMeshKernel());
            s2.Open(file);
            var m2 = s2.Doc.Features.OfType<SketchFeature>().Single().Model;
            Assert.True(LabelOf(m2, dim).ApproxEquals(moved, 1e-9), $"after open: {LabelOf(m2, dim)}");
            Assert.Near(40, m2.Constraint(dim).Value, 1e-9);
        }
        finally { File.Delete(file); }
        Assert.Equal(TarazedCad.Core.Ops.OpStatus.Cancelled, s.Call("sketch.move_dimension_label", new Dictionary<string, object?> { ["constraint"] = dim, ["label"] = moved }), "needs sketch mode");
    }
}
