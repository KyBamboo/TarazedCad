using TarazedCad.Core.Data;
using TarazedCad.Core.Features;
using TarazedCad.Core.Inspect;
using TarazedCad.Core.Session;
using TarazedCad.Testing;

/// <summary>
/// Shells one inside the other (Shell with Shells above 1 and a Gap): each a body of its own, with the same wall,
/// the gap apart all the way round, every one open where the first is. A block 60 by 40 by 30 standing on z = 0,
/// opened underneath: shell number k (from 0) lies between the depths k (wall + gap) and that plus a wall, so it
/// is a box that much smaller all round and lower by that depth, less the box one wall smaller again.
/// </summary>
public static class NestedShellTests
{
    private static void BlockOpenedUnderneath(CadSession s, string length, string width, string height)
    {
        Kernels.Ok(s.Call("feature.box", new Dictionary<string, object?> { ["length"] = length, ["width"] = width, ["height"] = height }), s);
        Kernels.Ok(s.Call("select.faces", new { Body = s.State.Bodies.Single().Key, Normal = "-Z" }), s);
    }

    /// <summary>The open-bottomed box that is the skin of a block l by w by h between two depths.</summary>
    private static double Between(double l, double w, double h, double from, double to) =>
        (l - 2 * from) * (w - 2 * from) * (h - from) - (l - 2 * to) * (w - 2 * to) * (h - to);

    [Test]
    public static void ThreeShellsOfABlockOneInsideTheOther() => Kernels.ForEach((s, name) =>
    {
        BlockOpenedUnderneath(s, "60 mm", "40 mm", "30 mm");
        s.Call("feature.shell", new Dictionary<string, object?> { ["thickness"] = "2 mm", ["shells"] = 3, ["gap"] = "1.5 mm" });
        var shell = s.Doc.Features.OfType<ShellFeature>().Single();
        // (The mesh kernel has no shell of its own to nest; whatever it says, it must not have made a mess.)
        if (name == "mesh" && shell.Health != FeatureHealth.Ok) { Assert.Equal(1, s.State.Bodies.Count(b => b.Shape != null)); return; }
        Assert.Equal(FeatureHealth.Ok, shell.Health, shell.HealthMessage);
        var bodies = s.State.Bodies.Where(b => b.Shape != null).ToList();
        Assert.Equal(3, bodies.Count, "three shells, three bodies");
        double tol = name == "mesh" ? 2 : 1e-6;
        for (int k = 0; k < 3; k++)
        {
            double from = k * 3.5;
            Assert.Near(Between(60, 40, 30, from, from + 2), s.Kernel.MassProperties(bodies[k].Shape!).Volume, tol, $"shell {k + 1}");
            Assert.Equal(1, s.Kernel.Solids(bodies[k].Shape!).Count, $"shell {k + 1} is one piece");
            // The gap, measured as Inspect > Measure does between two bodies.
            if (k > 0 && name != "mesh")
                Assert.Near(1.5, Measuring.Between(s, new SelItem(SelKind.Body, bodies[k - 1].Key), new SelItem(SelKind.Body, bodies[k].Key))!.Distance, 1e-9, $"from shell {k} to shell {k + 1}");
        }
        // One shell is the shell it always was, and the gap is not asked about.
        Kernels.Ok(s.Call("timeline.set_property", new { Feature = shell.Name, Property = "Shells", Value = "1" }), s);
        Assert.Equal(1, s.State.Bodies.Count(b => b.Shape != null));
        Assert.Near(Between(60, 40, 30, 0, 2), Kernels.Volume(s), tol, "one shell");
    });

    /// <summary>
    /// More shells than there is room for is an error that says how many fit, and the body is left as it was: a
    /// cube of 20 has room for three shells 2 thick 1 apart (the fourth would lie 9 to 11 in, past its middle).
    /// </summary>
    [Test]
    public static void ShellsThatDoNotFitSayHowManyDo() => Kernels.ForEach((s, name) =>
    {
        if (name == "mesh") return;
        BlockOpenedUnderneath(s, "20 mm", "20 mm", "20 mm");
        s.Call("feature.shell", new Dictionary<string, object?> { ["thickness"] = "2 mm", ["shells"] = 6, ["gap"] = "1 mm" });
        var shell = s.Doc.Features.OfType<ShellFeature>().Single();
        Assert.Equal(FeatureHealth.Error, shell.Health);
        Assert.True(shell.HealthMessage!.Contains("room for 3 shells"), shell.HealthMessage);
        Assert.Equal(1, s.State.Bodies.Count(b => b.Shape != null), "the body is as it was");
        Assert.Near(8000, Kernels.Volume(s), 1e-6);
        Kernels.Ok(s.Call("timeline.set_property", new { Feature = shell.Name, Property = "Shells", Value = "3" }), s);
        Assert.Equal(FeatureHealth.Ok, shell.Health, shell.HealthMessage);
        Assert.Equal(3, s.State.Bodies.Count(b => b.Shape != null));
        Assert.Near(Between(20, 20, 20, 0, 2) + Between(20, 20, 20, 3, 5) + Between(20, 20, 20, 6, 8), Kernels.Volume(s), 1e-6, "three shells");
    });
}
