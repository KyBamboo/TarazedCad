using TarazedCad.Core.Ops;
using TarazedCad.Geometry;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>
/// The author's list of 22 Dec, items 3 and 4. The view's bottom right corner showed a distance only while exactly two
/// things were selected, so it seemed to come and go: now one edge (or sketch curve) selected shows its length there,
/// and a round one its diameter too. The right panel gave a circle's radius: now its diameter (and a cylinder's or a
/// ball's face's), and a round edge's length is its true length, not its drawn line's.
/// </summary>
public static class SelectionReadoutTests
{
    private static void Select(DialogDriver d, string kind, string key, int index)
    {
        d.Wb.Prefs.RightDockOpen = true;
        Assert.True(d.Session.Call("select.item", new { Kind = kind, Key = key, Index = index }) == OpStatus.Finished, $"select {kind} {index}");
        d.Frame(); d.Frame();
    }

    [Test]
    public static void OneStraightEdgeSelectedShowsItsLength()
    {
        using var d = new DialogDriver(exact: true);
        var s = d.Session;
        Assert.True(s.Call("feature.box", new Dictionary<string, object?> { ["length"] = "60 mm", ["width"] = "40 mm", ["height"] = "20 mm" }) == OpStatus.Finished);
        var body = s.State.Bodies.Single(b => b.Shape != null);
        var mesh = body.Mesh(s.Kernel, s.Evaluator.Tessellation);
        int edge = Enumerable.Range(0, mesh.Edges.Count).First(i => mesh.Edges[i].Kind == CurveKind.Line && Math.Abs(Vec3d.Distance(mesh.Edges[i].Points[0], mesh.Edges[i].Points[^1]) - 60) < 1e-9);
        Select(d, "Edge", body.Key, edge);
        Assert.True(d.Says("Length 60 mm"), $"the corner says the edge's length: {d.AllSaid}");
        Assert.True(d.AllSaid.Contains("Length: 60"), $"and the panel: {d.AllSaid}");
    }

    [Test]
    public static void ARoundEdgeShowsItsTrueLengthAndDiameterAndTheCylinderItsDiameter()
    {
        using var d = new DialogDriver(exact: true);
        var s = d.Session;
        Assert.True(s.Call("feature.cylinder", new Dictionary<string, object?> { ["diameter"] = "20 mm", ["height"] = "30 mm" }) == OpStatus.Finished);
        var body = s.State.Bodies.Single(b => b.Shape != null);
        var mesh = body.Mesh(s.Kernel, s.Evaluator.Tessellation);
        int rim = Enumerable.Range(0, mesh.Edges.Count).First(i => mesh.Edges[i].Kind == CurveKind.Circle && !mesh.Edges[i].IsSeam);
        Select(d, "Edge", body.Key, rim);
        string length = TarazedCad.Util.Units.Format(20 * Math.PI, "mm", 4);
        Assert.True(d.Says($"Length {length}  diameter 20 mm"), $"the corner: the circle's length ({length}, not its drawn line's) and diameter: {d.AllSaid}");
        Assert.True(d.AllSaid.Contains("Diameter: 20") && !d.AllSaid.Contains("Radius:"), $"the panel gives the diameter: {d.AllSaid}");
        Assert.True(d.AllSaid.Contains($"Length: {TarazedCad.Core.Expressions.UnitText.FormatLength(20 * Math.PI, "mm")}"), $"and the true length: {d.AllSaid}");

        int side = Enumerable.Range(0, mesh.Faces.Count).First(i => mesh.Faces[i].Kind == SurfaceKind.Cylinder);
        Select(d, "Face", body.Key, side);
        Assert.True(d.AllSaid.Contains("Diameter: 20") && !d.AllSaid.Contains("Radius:"), $"a cylinder's face: its diameter: {d.AllSaid}");
    }

    [Test]
    public static void ASketchCircleSelectedShowsItsLengthAndDiameter()
    {
        using var d = new DialogDriver();
        var s = d.Session;
        Assert.True(d.Wb.Call("sketch.create", new() { ["plane"] = "XY" }));
        Assert.True(s.Call("sketch.circle", new { X = 0.0, Y = 0.0, Radius = 12.5 }) == OpStatus.Finished);
        var sketch = s.ActiveSketchId!;
        int curve = s.ActiveSketch!.Model.Curves.Last().Id;
        Select(d, "SketchCurve", sketch, curve);
        string length = TarazedCad.Util.Units.Format(25 * Math.PI, "mm", 4);
        Assert.True(d.Says($"Length {length}  diameter 25 mm"), $"the corner: {d.AllSaid}");
    }
}
