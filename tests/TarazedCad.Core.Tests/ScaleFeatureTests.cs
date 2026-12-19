using TarazedCad.Core.Data;
using TarazedCad.Core.Eval;
using TarazedCad.Core.Features;
using TarazedCad.Core.Session;
using TarazedCad.Kernel;
using TarazedCad.Kernel.Brep;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>The Scale feature: one factor, or a factor of its own for each axis.</summary>
public static class ScaleFeatureTests
{
    [Test]
    public static void ScaleByOneFactorOrByAFactorForEachAxis() => Kernels.ForEach((s, kernel) =>
    {
        Kernels.Ok(s.Call("feature.cylinder", new Dictionary<string, object?> { ["diameter"] = "20 mm", ["height"] = "30 mm" }), s);
        double before = Kernels.Volume(s);
        string key = s.State.Bodies.Single().Key;
        Shape Now() => s.State.Bodies.Single(b => b.Key == key).Shape!;

        // A factor for each axis: a cylinder 20 across and 30 high becomes an elliptic one 40 by 10 across and 90
        // high, three times the volume (2 × 0.5 × 3). The same body, with the same faces.
        int faces = s.Kernel.FaceCount(Now());
        Kernels.Ok(s.Call("select.item", new { Kind = "Body", Key = key }), s);
        Kernels.Ok(s.Call("feature.scale", new Dictionary<string, object?> { ["type"] = "NonUniform", ["factor_x"] = "2", ["factor_y"] = "0.5", ["factor_z"] = "3" }), s);
        Assert.Equal(FeatureHealth.Ok, s.Doc.Features.Last().Health, s.Doc.Features.Last().HealthMessage);
        var size = s.Kernel.Bounds(Now()).Size;
        Assert.True(size.ApproxEquals(new Vec3d(40, 10, 90), 1e-6), $"size {size}");
        // (OpenCascade turns every face into a weighted spline for this, and its volume integral is loose on those:
        // it gives this elliptic cylinder 28517.9 where π · 20 · 5 · 90 is 28274.3, 0.86 % too much.)
        Assert.RelNear(3 * before, Kernels.Volume(s), kernel == "occt" ? 2e-2 : 1e-9);
        if (kernel != "occt") Assert.Equal(faces, s.Kernel.FaceCount(Now()));
        // On the Tarazed kernel it is still the Tarazed kernel's own body, and exact: π · 20 · 5 · 90.
        if (kernel == "tarazed")
        {
            Assert.True(((HybridShape)Now()).IsNative, "scaled unequally by the Tarazed kernel itself");
            Assert.RelNear(Math.PI * 20 * 5 * 90, Kernels.Volume(s), 1e-12);
        }
        // The factors that are not shown are not used: back to one factor, the single one counts.
        var f = s.Doc.Features.OfType<ScaleFeature>().Single();
        f.Type = ScaleType.Uniform; f.Factor = "2";
        s.Recompute();
        Assert.RelNear(8 * before, Kernels.Volume(s), 1e-6);
        // A factor of nothing or less is refused in words.
        f.Type = ScaleType.NonUniform; f.FactorY = "0";
        s.Recompute();
        Assert.Equal(FeatureHealth.Error, f.Health);
        Assert.True(f.HealthMessage!.Contains("positive"), f.HealthMessage);
    });
}
