using TarazedCad.Core.Features;
using TarazedCad.Core.Session;
using TarazedCad.Testing;

/// <summary>A design worked out in the background before it is shown (the browser version's start): the design in front is
/// not touched, opening it after takes nothing more, and what is wrong with it is said instead of thrown.</summary>
public static class DesignCheckTests
{
    private static string File(CadSession s) { var p = Path.Combine(Path.GetTempPath(), $"tarazed_check_{Guid.NewGuid():N}.apx"); s.SaveCopy(p); return p; }
    private static void Box(CadSession s, string size) => Kernels.Ok(s.Call("feature.box", new Dictionary<string, object?> { ["length"] = size }), s);

    [Test]
    public static void AGoodDesignIsWorkedOutApartAndThenOpensAtOnce() => Kernels.ForEach((s, kernel) =>
    {
        Box(s, "70 mm"); Box(s, "80 mm");
        var file = File(s);
        double volume = Kernels.Volume(s);
        using var t = new CadSession(Kernels.All().Single(k => k.Name == kernel).Create());
        Box(t, "10 mm");
        double front = Kernels.Volume(t);
        using var check = new DesignCheck(t, file);
        int steps = 0;
        while (check.Step(0)) { steps++; Assert.Near(front, Kernels.Volume(t), 1e-9, "the design in front stays"); }
        Assert.True(steps >= 2, "a feature at a time");
        Assert.True(check.Finished && check.Trouble == null, check.Trouble ?? "finished");
        t.OpenChecked(file, "Plate", unsaved: true);
        Assert.True(t.IsDirty && t.FilePath == null, "unsaved, with no file of its own");
        Assert.Near(volume, Kernels.Volume(t), 1e-6 * volume, "the same design");
        Assert.True(t.Result!.Statuses.All(x => x.FromCache), "nothing worked out twice");
        t.OpenChecked(file, null, unsaved: false);
        Assert.False(t.IsDirty, "a saved design opens as saved");
        System.IO.File.Delete(file);
    });

    [Test]
    public static void AnErrorInItIsSaid() => Kernels.ForEach((s, kernel) =>
    {
        Box(s, "70 mm");
        ((BoxFeature)s.Doc.Features[0]).Length = "-5 mm";
        s.Doc.Features[0].Name = "Lid";
        var file = File(s);
        using var t = new CadSession(Kernels.All().Single(k => k.Name == kernel).Create());
        using var check = new DesignCheck(t, file);
        while (check.Step(0.01)) { }
        Assert.True(check.Trouble is { } why && why.Contains("One feature has an error: Lid:"), check.Trouble ?? "nothing said");
        Assert.False(check.CannotOpen, "it can still be opened");
        System.IO.File.Delete(file);
    });

    [Test]
    public static void AFileThatCannotBeReadAndOneThatTakesLong()
    {
        using var s = new CadSession(Kernels.All().First().Create());
        var bad = Path.Combine(Path.GetTempPath(), $"tarazed_check_{Guid.NewGuid():N}.apx");
        System.IO.File.WriteAllText(bad, "not a design");
        using (var check = new DesignCheck(s, bad)) Assert.True(check.CannotOpen && check.Finished && check.Trouble != null && !check.Step(1), "said, not thrown");
        Box(s, "70 mm");
        s.SaveCopy(bad);
        using (var check = new DesignCheck(s, bad) { Patience = 0 })
        {
            Assert.True(check.TakingLong, "past its patience");
            while (check.Step(0)) { }
            Assert.True(!check.TakingLong && check.Trouble == null, "and it ends well all the same");
        }
        System.IO.File.Delete(bad);
    }
}
