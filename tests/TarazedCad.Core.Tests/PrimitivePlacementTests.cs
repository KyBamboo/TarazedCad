using TarazedCad.Core.Features;
using TarazedCad.Core.Session;
using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>Primitives are placed by an X/Y/Z position and an axis; older plane placements still evaluate the same.</summary>
public static class PrimitivePlacementTests
{
    private static Vec3d Centroid(CadSession s) => s.Kernel.MassProperties(s.State.Bodies.Last().Shape!).Centroid;

    [Test]
    public static void BoxSitsOnItsXyzPosition()
    {
        using var s = new CadSession(KernelFactory.CreateMeshKernel());
        Kernels.Ok(s.Call("feature.box", new Dictionary<string, object?> { ["x"] = "10 mm", ["y"] = "-5 mm", ["z"] = "7 mm", ["length"] = "40 mm", ["width"] = "30 mm", ["height"] = "20 mm" }), s);
        Assert.True(Centroid(s).ApproxEquals(new Vec3d(10, -5, 17), 1e-6), $"box centroid {Centroid(s)}");
        var box = s.Doc.Features.OfType<BoxFeature>().Single();
        Assert.Equal(PrimitiveAxis.Z, box.Axis);
    }

    [Test]
    public static void AxisSetsTheHeightDirection()
    {
        using var s = new CadSession(KernelFactory.CreateMeshKernel());
        Kernels.Ok(s.Call("feature.cylinder", new Dictionary<string, object?> { ["x"] = "5 mm", ["axis"] = "Y", ["diameter"] = "10 mm", ["height"] = "30 mm" }), s);
        Assert.True(Centroid(s).ApproxEquals(new Vec3d(5, 15, 0), 1e-3), $"cylinder along +Y: {Centroid(s)}");
        Kernels.Ok(s.Call("feature.cone", new Dictionary<string, object?> { ["z"] = "2 mm", ["axis"] = "X", ["base_diameter"] = "20 mm", ["top_diameter"] = "20 mm", ["height"] = "10 mm" }), s);
        Assert.True(Centroid(s).ApproxEquals(new Vec3d(5, 0, 2), 1e-2), $"cone along +X: {Centroid(s)}");
        Kernels.Ok(s.Call("feature.sphere", new Dictionary<string, object?> { ["x"] = "-3 mm", ["y"] = "4 mm", ["z"] = "9 mm", ["diameter"] = "10 mm" }), s);
        Assert.True(Centroid(s).ApproxEquals(new Vec3d(-3, 4, 9), 1e-2), $"sphere centre: {Centroid(s)}");
    }

    [Test]
    public static void OlderPlanePlacementsStillWork()
    {
        using var s = new CadSession(KernelFactory.CreateMeshKernel());
        // As saved before X/Y/Z: a point on the XZ plane (whose normal is −Y).
        Kernels.Ok(s.Call("feature.cylinder", new Dictionary<string, object?> { ["plane"] = "XZ", ["center_x"] = "-30 mm", ["center_y"] = "6 mm", ["diameter"] = "4 mm", ["height"] = "20 mm" }), s);
        Assert.True(Centroid(s).ApproxEquals(new Vec3d(-30, -10, 6), 1e-3), $"legacy XZ cylinder: {Centroid(s)}");
        Kernels.Ok(s.Call("feature.box", new Dictionary<string, object?> { ["center_x"] = "-6 mm", ["center_y"] = "2 mm", ["length"] = "15 mm", ["width"] = "15 mm", ["height"] = "2 mm" }), s);
        Assert.True(Centroid(s).ApproxEquals(new Vec3d(-6, 2, 1), 1e-6), $"legacy box: {Centroid(s)}");
    }
}
