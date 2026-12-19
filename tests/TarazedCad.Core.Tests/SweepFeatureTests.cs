using TarazedCad.Core.Eval;
using TarazedCad.Core.Features;
using TarazedCad.Core.Session;
using TarazedCad.Kernel;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>Sweep with twist and end scale through the feature: exact on OpenCascade, a warning when a loft is used.</summary>
public static class SweepFeatureTests
{
    /// <summary>A 4 x 2 rectangle on YZ swept along an XY polyline (corners where the points turn).</summary>
    private static SweepFeature Sweep(CadSession s, string twist, string scale, SweepOrientation orientation, params (double X, double Y)[] path)
    {
        Kernels.Ok(s.Call("sketch.create", new { Plane = "YZ" }), s);
        Kernels.Ok(s.Call("sketch.rectangle", new { X1 = -2.0, Y1 = -1.0, X2 = 2.0, Y2 = 1.0 }), s);
        var profileSketch = s.ActiveSketchId!;
        Kernels.Ok(s.Call("sketch.finish"), s);
        Kernels.Ok(s.Call("sketch.create", new { Plane = "XY" }), s);
        for (int i = 0; i + 1 < path.Length; i++)
            Kernels.Ok(s.Call("sketch.line", new { X1 = path[i].X, Y1 = path[i].Y, X2 = path[i + 1].X, Y2 = path[i + 1].Y }), s);
        var pathSketch = s.ActiveSketchId!;
        Kernels.Ok(s.Call("sketch.finish"), s);
        var sk = s.State.Sketches[profileSketch];
        var f = new SweepFeature
        {
            Profiles = new() { EvalContext.MakeProfileRef(profileSketch, sk.Regions, 0) },
            Path = new PathRef { SketchId = pathSketch, CurveIds = s.State.Sketches[pathSketch].Model.Curves.Select(c => c.Id).ToList() },
            Twist = twist, EndScale = scale, Orientation = orientation,
        };
        s.Doc.InsertFeature(f);
        s.Recompute();
        s.Commit("Sweep");
        return f;
    }

    [Test]
    public static void TwistedScaledSweepFeature()
    {
        Kernels.ForEach((s, name) =>
        {
            var f = Sweep(s, "90 deg", "0.5", SweepOrientation.Perpendicular, (0, 0), (30, 0));
            Assert.Equal(FeatureHealth.Ok, f.Health, f.HealthMessage);
            // area 8 (1 - t/2)^2 over 30 mm
            double exact = 30 * 8 * (1 - 0.5 + 0.25 / 3);
            Assert.RelNear(exact, Kernels.Volume(s), name != "mesh" ? 1e-4 : 0.02);
            // undo / redo of the twist edit
            Kernels.Ok(s.Call("timeline.set_property", new { Feature = f.Name, Property = "twist", Value = "180 deg" }), s);
            Assert.Equal(FeatureHealth.Ok, s.Doc.FindFeature(f.Id)!.Health);
            Kernels.Ok(s.Call("ed.undo"), s);
            Assert.Equal("90 deg", ((SweepFeature)s.Doc.FindFeature(f.Id)!).Twist.Text);
        });
    }

    [Test]
    public static void TwistedSweepAroundACornerIsExactOnOpenCascade()
    {
        Kernels.ForEach((s, name) =>
        {
            var f = Sweep(s, "60 deg", "1", SweepOrientation.Perpendicular, (0, 0), (20, 0), (20, 20));
            Assert.Equal(FeatureHealth.Ok, f.Health, f.HealthMessage);
            Assert.Equal(1, s.State.Bodies.Count);
            if (name != "mesh") Assert.RelNear(8 * 40, Kernels.Volume(s), 2e-3);
        });
    }

    [Test]
    public static void ParallelTwistWarnsThatItIsALoft()
    {
        Kernels.ForEach((s, name) =>
        {
            var f = Sweep(s, "45 deg", "1", SweepOrientation.Parallel, (0, 0), (30, 0));
            Assert.NotEqual(FeatureHealth.Error, f.Health);
            // (The Tarazed kernel twists a profile that keeps its direction exactly, about the direction the path sets
            // out in, so it has nothing to warn of; OpenCascade's sweep cannot, and says it made a loft instead.)
            if (name is "tarazed" or "tarazed-only") Assert.Equal(FeatureHealth.Ok, f.Health);
            else if (name != "mesh")
            {
                Assert.Equal(FeatureHealth.Warning, f.Health);
                Assert.True(f.HealthMessage!.Contains("loft through stations"), f.HealthMessage);
            }
            Assert.Equal(1, s.State.Bodies.Count);
        });
    }
    /// <summary>
    /// A sweep from a script: the profile selected, then the path's sketch as a whole (a script knows a sketch by
    /// its name, not its curves by their numbers). A 6 x 4 bar along three lines with two square corners: its
    /// area times the length of the path through its middle, which a mitre leaves as it is.
    /// </summary>
    [Test]
    public static void SweepFromAScript()
    {
        Kernels.ForEach((s, name) =>
        {
            var output = new TarazedCad.Core.Scripting.ConsoleInterpreter(s).ExecuteScript(
                "ops.sketch.create(plane=\"XZ\")\n" +
                "ops.sketch.rectangle(x1=-3, y1=-2, x2=3, y2=2)\n" +
                "ops.sketch.finish()\n" +
                "ops.sketch.create(plane=\"XY\")\n" +
                "ops.sketch.line(x1=0, y1=0, x2=0, y2=40)\n" +
                "ops.sketch.line(x1=0, y1=40, x2=40, y2=40)\n" +
                "ops.sketch.line(x1=40, y1=40, x2=40, y2=10)\n" +
                "ops.sketch.finish()\n" +
                "ops.select.item(kind=\"Profile\", key=\"Sketch1\", index=0)\n" +
                "ops.select.item(kind=\"Sketch\", key=\"Sketch2\", extend=True)\n" +
                "ops.feature.sweep(name=\"Frame\")\n");
            Assert.False(output.Contains("Error"), output);
            var f = s.Doc.Features.OfType<SweepFeature>().Single();
            Assert.Equal(FeatureHealth.Ok, f.Health, f.HealthMessage ?? "");
            Assert.Equal(3, f.Path.CurveIds.Count);
            Assert.Equal(1, s.State.Bodies.Count);
            Assert.RelNear(24.0 * 110, Kernels.Volume(s), name == "mesh" ? 1e-2 : 1e-7, "scripted sweep round two corners");
        });
    }
    /// <summary>
    /// A sweep begins its path where its profile is. Which end of a path is its first, and where round a closed
    /// path it begins, is how the path was drawn (a circle begins at three o'clock): a profile drawn at the far
    /// end, or across the circle from there, used to be swung along at arm's length from the path's own start.
    /// A 4 x 4 bar drawn at the last point of three lines; a 2 x 2 bar on a circle of radius 10, drawn where the
    /// circle crosses its plane the second time, plain and twisted an eighth of a turn (then the seam is at the
    /// profile); and the same bar drawn at the middle of one side of a rectangle 30 by 20. Each holds the
    /// profile's area times the length of the path.
    /// </summary>
    [Test]
    public static void ASweepBeginsItsPathWhereTheProfileIs()
    {
        Kernels.ForEach((s, name) =>
        {
            void Run(string what, string script, double volume, double within)
            {
                s.New();
                var output = new TarazedCad.Core.Scripting.ConsoleInterpreter(s).ExecuteScript(script);
                Assert.False(output.Contains("Error") || output.Contains("Warning"), what + ": " + output);
                var f = s.Doc.Features.OfType<SweepFeature>().Single();
                Assert.Equal(FeatureHealth.Ok, f.Health, what + ": " + (f.HealthMessage ?? ""));
                Assert.Equal(1, s.State.Bodies.Count, what + ": bodies");
                Assert.RelNear(volume, Kernels.Volume(s), within, what);
            }
            double loose = name == "mesh" ? 2e-2 : 1e-7;
            Run("a bar drawn at the far end of three lines",
                "ops.sketch.create(plane=\"XY\")\n" +
                "ops.sketch.line(x1=0, y1=0, x2=0, y2=40)\n" +
                "ops.sketch.line(x1=0, y1=40, x2=40, y2=40)\n" +
                "ops.sketch.line(x1=40, y1=40, x2=40, y2=0)\n" +
                "ops.sketch.finish()\n" +
                "ops.sketch.create(plane=\"XZ\")\n" +
                "ops.sketch.rectangle(x1=38, y1=-2, x2=42, y2=2)\n" +
                "ops.sketch.finish()\n" +
                "ops.select.item(kind=\"Profile\", key=\"Sketch2\", index=0)\n" +
                "ops.select.item(kind=\"Sketch\", key=\"Sketch1\", extend=True)\n" +
                "ops.feature.sweep(name=\"Frame\")\n", 16.0 * 120, loose);
            string ring =
                "ops.sketch.create(plane=\"XY\")\n" +
                "ops.sketch.rectangle(x1=-1, y1=-1, x2=1, y2=1)\n" +
                "ops.sketch.finish()\n" +
                "ops.sketch.create(plane=\"XZ\")\n" +
                "ops.sketch.circle(x=10, y=0, radius=10)\n" +
                "ops.sketch.finish()\n" +
                "ops.select.item(kind=\"Profile\", key=\"Sketch1\", index=0)\n" +
                "ops.select.item(kind=\"Sketch\", key=\"Sketch2\", extend=True)\n";
            Run("a bar drawn across a circle from where the circle begins", ring + "ops.feature.sweep(name=\"Ring\")\n", 4 * 2 * Math.PI * 10, loose);
            // (The twisted ring's sides are fitted surfaces on the Tarazed kernel, good to a few parts in a thousand million.
            // On the others it is only asked to be made: what they make of a twist round a closed path is their own.)
            if (name.StartsWith("tarazed"))
                Run("the same, twisted an eighth of a turn", ring + "ops.feature.sweep(name=\"Ring\", twist=\"45 deg\")\n", 4 * 2 * Math.PI * 10, 1e-7);
            Run("a bar drawn at the middle of a side of a rectangle",
                "ops.sketch.create(plane=\"XY\")\n" +
                "ops.sketch.rectangle(x1=-15, y1=0, x2=15, y2=20)\n" +
                "ops.sketch.finish()\n" +
                "ops.sketch.create(plane=\"YZ\")\n" +
                "ops.sketch.rectangle(x1=-1, y1=-1, x2=1, y2=1)\n" +
                "ops.sketch.finish()\n" +
                "ops.select.item(kind=\"Profile\", key=\"Sketch2\", index=0)\n" +
                "ops.select.item(kind=\"Sketch\", key=\"Sketch1\", extend=True)\n" +
                "ops.feature.sweep(name=\"Rim\")\n", 4.0 * 100, loose);
        });
    }
    /// <summary>
    /// A coil is a round wire: its section stands square to the first chord of its helix (48 chords a turn), so
    /// each length of it is a cylinder of the wire's own diameter, and the whole has the wire's area times the
    /// length of the chords, which the mitres between them leave as it is. (The section used to lean 3.75 degrees
    /// against the first chord: 0.2 % less, and every length an oval tube.)
    /// </summary>
    [Test]
    public static void ACoilIsARoundWire()
    {
        Kernels.ForEach((s, name) =>
        {
            var output = new TarazedCad.Core.Scripting.ConsoleInterpreter(s).ExecuteScript(
                "ops.feature.coil(diameter=\"30 mm\", revolutions=\"2\", pitch=\"8 mm\", section_size=\"3 mm\")\n");
            Assert.False(output.Contains("Error"), output);
            var f = s.Doc.Features.OfType<CoilFeature>().Single();
            Assert.Equal(FeatureHealth.Ok, f.Health, f.HealthMessage ?? "");
            Assert.Equal(1, s.State.Bodies.Count);
            double across = 2 * 15 * Math.Sin(Math.PI / 48), up = 8.0 / 48, length = 96 * Math.Sqrt(across * across + up * up);
            // (Exactly so on the Tarazed kernel, whose corners are mitres; OpenCascade's sweep along chords comes out 0.15 % under.)
            Assert.RelNear(Math.PI * 1.5 * 1.5 * length, Kernels.Volume(s), name == "mesh" ? 2e-2 : name == "occt" ? 3e-3 : 1e-6, name + ": a coil of two turns");
            if (name == "tarazed") Assert.Equal(98, s.Kernel.FaceCount(s.State.Bodies[0].Shape!), "a cylinder to each chord and the two ends");
        });
    }
}
