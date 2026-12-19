using TarazedCad.Core.Data;
using TarazedCad.Core.Ops;
using TarazedCad.Core.Session;
using TarazedCad.Kernel;
using TarazedCad.Sketching;
using TarazedCad.Testing;

/// <summary>
/// Constraint commands are available only for selections they can apply to (the toolbar and menus grey the rest out),
/// by the same rules as adding the constraint.
/// </summary>
public static class ConstraintAvailabilityTests
{
    private static readonly string[] All =
        { "coincident", "horizontal", "vertical", "parallel", "perpendicular", "tangent", "equal", "concentric", "midpoint", "collinear", "symmetric", "fix" };

    private static HashSet<string> Available(CadSession s, params int[] ids)
    {
        s.Selection.Set(ids.Select(id => new SelItem(s.ActiveSketch!.Model.Points.Any(p => p.Id == id) ? SelKind.SketchPoint : SelKind.SketchCurve, s.ActiveSketchId!, id)).ToArray());
        return All.Where(c => OperatorRegistry.Create("sketch.constrain_" + c).Poll(new OpContext(s))).ToHashSet();
    }

    private static void Expect(HashSet<string> got, string because, params string[] expected) =>
        Assert.Equal(string.Join(",", expected.OrderBy(x => x)), string.Join(",", got.OrderBy(x => x)), $"{because}: got {string.Join(",", got.OrderBy(x => x))}");

    [Test]
    public static void ConstraintCommandsFollowTheSelection()
    {
        using var s = new CadSession(KernelFactory.CreateMeshKernel());
        Kernels.Ok(s.Call("sketch.create", new { Plane = "XY" }), s);
        Kernels.Ok(s.Call("sketch.line", new { X1 = 0.0, Y1 = 0.0, X2 = 10.0, Y2 = 1.0 }), s);
        Kernels.Ok(s.Call("sketch.line", new { X1 = 0.0, Y1 = 5.0, X2 = 10.0, Y2 = 8.0 }), s);
        Kernels.Ok(s.Call("sketch.circle", new { X = 30.0, Y = 0.0, Radius = 4.0 }), s);
        Kernels.Ok(s.Call("sketch.point", new { X = 5.0, Y = 20.0 }), s);
        var m = s.ActiveSketch!.Model;
        var lines = m.Curves.Where(c => c.Type == SkCurveType.Line).Select(c => c.Id).ToArray();
        var circle = m.Curves.Single(c => c.Type == SkCurveType.Circle).Id;
        var a = m.Curve(lines[0]).PointIds[1]; var b = m.Curve(lines[1]).PointIds[0];
        var free = m.Points.Single(p => p.Position.ApproxEquals(new TarazedCad.Mathematics.Vec2d(5, 20), 1e-9)).Id;

        Expect(Available(s), "nothing selected");
        Expect(Available(s, a, b), "two points", "coincident", "horizontal", "vertical", "fix");
        Expect(Available(s, lines[0]), "one line", "horizontal", "vertical", "fix");
        Expect(Available(s, lines[0], lines[1]), "two lines", "parallel", "perpendicular", "equal", "collinear", "fix");
        Expect(Available(s, free, lines[0]), "a point and a line", "coincident", "midpoint", "fix");
        Expect(Available(s, lines[0], circle), "a line and a circle", "tangent", "fix");
        Expect(Available(s, free, circle), "a point and a circle (horizontal/vertical align it with the centre)", "coincident", "concentric", "horizontal", "vertical", "fix");
        Expect(Available(s, a, b, lines[1]), "two points then a line", "symmetric", "fix");

        // The message says what to select.
        s.Selection.Set(new SelItem(SelKind.SketchPoint, s.ActiveSketchId!, a), new SelItem(SelKind.SketchPoint, s.ActiveSketchId!, b));
        var par = OperatorRegistry.Create("sketch.constrain_parallel");
        Assert.False(par.Poll(new OpContext(s)));
        Assert.True(par.PollMessage!.Contains("two lines"), par.PollMessage);

        // Scripts that name their entities are not limited by the selection.
        s.Selection.Clear();
        Kernels.Ok(s.Call("sketch.constrain", new { Type = "Parallel", Entities = $"{lines[0]},{lines[1]}" }), s);
        Assert.True(s.ActiveSketch!.Model.Constraints.Any(c => c.Type == SkConstraintType.Parallel));
    }
}
