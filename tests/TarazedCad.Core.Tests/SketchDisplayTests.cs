using TarazedCad.Core.Data;
using TarazedCad.Core.Features;
using TarazedCad.Core.Serialization;
using TarazedCad.Core.Session;
using TarazedCad.Kernel;
using TarazedCad.Testing;

/// <summary>Sketch palette display options are per-sketch document state (Show Constraints like Show Profile).</summary>
public static class SketchDisplayTests
{
    [Test]
    public static void ShowConstraintsDefaultsOnAndSurvivesSave()
    {
        using var s = new CadSession(KernelFactory.CreateMeshKernel());
        Kernels.Ok(s.Call("sketch.create", new { Plane = "XY" }), s);
        Kernels.Ok(s.Call("sketch.rectangle", new { X1 = 0.0, Y1 = 0.0, X2 = 40.0, Y2 = 25.0 }), s);
        Kernels.Ok(s.Call("sketch.finish"), s);
        var sk = s.Doc.Features.OfType<SketchFeature>().Single();
        Assert.True(sk.ShowConstraints, "on by default");

        Kernels.Ok(s.Call("timeline.set_property", new { Feature = sk.Name, Property = "show_constraints", Value = "false" }), s);
        Assert.False(s.Doc.Features.OfType<SketchFeature>().Single().ShowConstraints);
        var back = Json.Deserialize<Document>(Json.Serialize(s.Doc));
        Assert.False(back.Features.OfType<SketchFeature>().Single().ShowConstraints, "saved with the sketch");

        // Files written before the option existed open with the symbols shown.
        var old = Json.Serialize(s.Doc).Replace("\"ShowConstraints\": false,", "").Replace("\"ShowConstraints\":false,", "");
        Assert.False(old.Contains("ShowConstraints"), "test removed the field");
        Assert.True(Json.Deserialize<Document>(old).Features.OfType<SketchFeature>().Single().ShowConstraints);
    }
}
