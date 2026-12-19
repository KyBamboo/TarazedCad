using TarazedCad.Core.Features;
using TarazedCad.Core.Serialization;
using TarazedCad.Core.Session;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>
/// Split Body with a sketch line (Fusion): a straight line splits along the plane through it square to the sketch; a
/// polyline or arc is extended through the body; a closed chain cuts out what is inside it. Designs from before the
/// sketch-line tool keep splitting with their plane.
/// </summary>
public static class SplitBodyTests
{
    /// <summary>A 40 × 30 × 20 box on XY (centred on the origin) and an XY sketch whose curves come from <paramref name="draw"/>.</summary>
    private static (string Body, string Sketch, List<int> Curves) Setup(CadSession s, Func<TarazedCad.Sketching.SketchModel, List<int>> draw)
    {
        Kernels.Ok(s.Call("feature.box", new Dictionary<string, object?> { ["length"] = "40 mm", ["width"] = "30 mm", ["height"] = "20 mm" }), s);
        var body = s.State.Bodies.Single().Key;
        Kernels.Ok(s.Call("sketch.create", new Dictionary<string, object?> { ["plane"] = "XY" }), s);
        var sk = s.ActiveSketch!;
        var curves = draw(sk.Model);
        Kernels.Ok(s.Call("sketch.finish"), s);
        return (body, sk.Id, curves);
    }

    private static List<double> SplitVolumes(CadSession s, string body, string sketch, List<int> curves)
    {
        var f = new SplitBodyFeature { Bodies = { body }, Line = new PathRef { SketchId = sketch, CurveIds = curves } };
        s.Doc.InsertFeature(f);
        s.Recompute();
        Assert.Equal(FeatureHealth.Ok, f.Health, f.HealthMessage);
        return s.State.Bodies.Select(b => s.Kernel.MassProperties(b.Shape!).Volume).OrderBy(v => v).ToList();
    }

    [Test]
    public static void AStraightLineSplitsThroughTheBody()
    {
        Kernels.ForEach((s, name) =>
        {
            var (body, sketch, curves) = Setup(s, m => new() { m.AddLine(new Vec2d(-30, -30), new Vec2d(30, 30)) });
            var v = SplitVolumes(s, body, sketch, curves);
            Assert.Equal(2, v.Count, $"[{name}] two pieces");
            Assert.RelNear(12000, v[0], 1e-6, $"[{name}] a line through the centre halves it");
            Assert.RelNear(12000, v[1], 1e-6);
            Assert.True(s.State.HasBody(body), $"[{name}] the original body keeps one piece");
        });
    }

    [Test]
    public static void ABentLineSplitsOffACorner()
    {
        Kernels.ForEach((s, name) =>
        {
            var (body, sketch, curves) = Setup(s, m =>
            {
                var a = m.AddPoint(new Vec2d(0, -40)); var corner = m.AddPoint(new Vec2d(0, 0)); var b = m.AddPoint(new Vec2d(40, 0));
                return new() { m.AddLine(a, corner), m.AddLine(corner, b) };
            });
            var v = SplitVolumes(s, body, sketch, curves);
            Assert.Equal(2, v.Count, $"[{name}] two pieces");
            Assert.RelNear(20 * 15 * 20, v[0], 1e-4, $"[{name}] the corner piece");
            Assert.RelNear(24000 - 6000, v[1], 1e-4, $"[{name}] the rest");
        });
    }

    [Test]
    public static void AnArcIsExtendedThroughTheBody()
    {
        Kernels.ForEach((s, name) =>
        {
            var (body, sketch, curves) = Setup(s, m => new() { m.AddArcThreePoint(new Vec2d(-10, -5), new Vec2d(0, 0), new Vec2d(10, -5)) });
            var v = SplitVolumes(s, body, sketch, curves);
            Assert.Equal(2, v.Count, $"[{name}] two pieces");
            Assert.RelNear(24000, v.Sum(), 2e-3, $"[{name}] nothing lost");
            Assert.True(v[0] > 1000, $"[{name}] both pieces are real: {string.Join(", ", v)}");
        });
    }

    [Test]
    public static void AClosedChainCutsOutWhatIsInside()
    {
        Kernels.ForEach((s, name) =>
        {
            var (body, sketch, curves) = Setup(s, m => new() { m.AddCircle(new Vec2d(5, 0), 5) });
            var v = SplitVolumes(s, body, sketch, curves);
            Assert.Equal(2, v.Count, $"[{name}] plug and the rest");
            var plug = Math.PI * 25 * 20;
            Assert.RelNear(plug, v[0], 2e-2, $"[{name}] the plug");
            Assert.RelNear(24000 - plug, v[1], 2e-3, $"[{name}] the rest");
        });
    }

    [Test]
    public static void ALineThatMissesLeavesTheBodyWhole()
    {
        using var s = new CadSession(KernelFactory.CreateMeshKernel());
        var (body, sketch, curves) = Setup(s, m => new() { m.AddLine(new Vec2d(-30, 40), new Vec2d(30, 40)) });
        var f = new SplitBodyFeature { Bodies = { body }, Line = new PathRef { SketchId = sketch, CurveIds = curves } };
        s.Doc.InsertFeature(f);
        s.Recompute();
        Assert.Equal(1, s.State.Bodies.Count);
        Assert.True(f.HealthMessage?.Contains("does not cut") == true, f.HealthMessage ?? "(no message)");
    }

    [Test]
    public static void SplitsSavedWithAPlaneStillUseIt()
    {
        var old = (SplitBodyFeature)Json.Deserialize<TarazedCad.Core.Features.Feature>("{\"$type\":\"split_body\",\"id\":\"f1\",\"bodies\":[\"b\"],\"plane\":{\"kind\":\"OriginXZ\"}}");
        Assert.Equal(SplitToolKind.Plane, old.Tool);
        Assert.Equal(new SplitBodyFeature().Tool, SplitToolKind.SketchLine);
        var round = (SplitBodyFeature)Json.Deserialize<TarazedCad.Core.Features.Feature>(Json.Serialize<TarazedCad.Core.Features.Feature>(
            new SplitBodyFeature { Bodies = { "b" }, Line = new PathRef { SketchId = "s", CurveIds = { 3 } } }));
        Assert.Equal(SplitToolKind.SketchLine, round.Tool);
        Assert.Equal(3, round.Line.CurveIds.Single());
        // The plane still splits.
        using var s = new CadSession(KernelFactory.CreateMeshKernel());
        Kernels.Ok(s.Call("feature.box", new Dictionary<string, object?> { ["length"] = "40 mm", ["width"] = "30 mm", ["height"] = "20 mm" }), s);
        Kernels.Ok(s.Call("feature.split_body", new Dictionary<string, object?> { ["bodies"] = new List<string> { s.State.Bodies.Single().Key }, ["plane"] = "YZ" }), s);
        Assert.Equal(2, s.State.Bodies.Count);
    }
}
