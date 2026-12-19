using TarazedCad.Core.Data;
using TarazedCad.Core.Eval;
using TarazedCad.Core.Features;
using TarazedCad.Core.Ops;
using TarazedCad.Core.Session;
using TarazedCad.Kernel;
using TarazedCad.Testing;

/// <summary>
/// A Combine whose tools are every copy of a pattern or mirror follows that pattern: when the pattern's count changes
/// afterwards (a parameter edit, a configuration), the copies the pattern makes NOW are the tools. Before v165 the
/// combine kept the keys of the copies there were when it was made: raising a count from 4 to 8 cut four holes and
/// left four drills lying in the design as bodies, with no word about it.
/// </summary>
public static class PatternCombineTests
{
    private static Dictionary<string, object?> A(params (string Key, object? Value)[] kv) => kv.ToDictionary(x => x.Key, x => x.Value);
    private static void Ok(OpStatus st, CadSession s) => Kernels.Ok(st, s);
    private static double Tol(string kernel) => kernel == "mesh" ? 2e-2 : 1e-6;

    // A round plate, 100 across and 10 thick; a drill of 6 at radius 30, right through; the drill copied round the
    // axis "n" times as bodies of their own; all of them cut out of the plate.
    private const double PlateVolume = Math.PI * 50 * 50 * 10, HoleVolume = Math.PI * 3 * 3 * 10;

    /// <summary>How many holes the plate has, from its volume.</summary>
    private static double Holes(CadSession s) => (PlateVolume - s.Kernel.MassProperties(s.State.Bodies.First().Shape!).Volume) / HoleVolume;
    private static void Expect(CadSession s, string kernel, int holes, int bodies, string when)
    {
        var bad = s.Doc.Features.Where(f => f.Health == FeatureHealth.Error).Select(f => f.Name + ": " + f.HealthMessage).ToList();
        Assert.True(bad.Count == 0, $"{when}: {string.Join(" | ", bad)}");
        Assert.True(Math.Abs(Holes(s) - holes) < (kernel == "mesh" ? 0.2 : 1e-4) && s.State.Bodies.Count == bodies,
            $"{when}: {Holes(s):0.###} holes and {s.State.Bodies.Count} bodies, expected {holes} and {bodies}");
    }
    private static CombineFeature Combine(CadSession s) => s.Doc.Features.OfType<CombineFeature>().Single();

    private static void PlateAndDrill(CadSession s, string n = "4")
    {
        Ok(s.Call("param.add", A(("name", "n"), ("expression", n), ("unit", "None"))), s);
        Ok(s.Call("feature.cylinder", A(("diameter", "100 mm"), ("height", "10 mm"), ("name", "Plate"))), s);
        Ok(s.Call("feature.cylinder", A(("x", "30 mm"), ("z", "-5 mm"), ("diameter", "6 mm"), ("height", "20 mm"), ("operation", "NewBody"), ("name", "Drill"))), s);
    }

    /// <summary>Selects the plate first (the target), then the drill and every copy the pattern made.</summary>
    private static void SelectPlateAndDrills(CadSession s, string pattern = "Drills")
    {
        Ok(s.Call("select.item", new { Kind = "Body", Key = s.State.Bodies.First().Key }), s);
        Ok(s.Call("select.bodies", A(("feature", "Drill"), ("extend", true))), s);
        Ok(s.Call("select.bodies", A(("feature", pattern), ("extend", true))), s);
    }

    private static void Drilled(CadSession s, string n = "4")
    {
        PlateAndDrill(s, n);
        Ok(s.Call("select.bodies", A(("feature", "Drill"))), s);
        Ok(s.Call("feature.circular_pattern", A(("axis", "Z"), ("count", "n"), ("operation", "NewBody"), ("name", "Drills"))), s);
        SelectPlateAndDrills(s);
        Ok(s.Call("feature.combine", A(("operation", "Subtract"), ("name", "Holes"))), s);
    }

    [Test]
    public static void ACutWithEveryCopyFollowsThePatternsCount() => Kernels.ForEach((s, kernel) =>
    {
        Drilled(s);
        Expect(s, kernel, 4, 1, "as made, n = 4");
        var c = Combine(s);
        Assert.True(c.Follow, "the combine follows the pattern");
        Assert.Equal(s.Doc.Features.OfType<CircularPatternFeature>().Single().Id, c.Followed);
        // More copies: all of them cut, none left lying about. (Before v165: four holes and four loose drills.)
        Ok(s.Call("param.set", A(("name", "n"), ("expression", "8"))), s);
        Expect(s, kernel, 8, 1, "n = 8");
        // Fewer: the copies that are no longer made are not missed. (Before v165: "Body ... does not exist".)
        Ok(s.Call("param.set", A(("name", "n"), ("expression", "3"))), s);
        Expect(s, kernel, 3, 1, "n = 3");
        // One: the pattern makes no copy at all; the drill itself is still a tool.
        Ok(s.Call("param.set", A(("name", "n"), ("expression", "1"))), s);
        Expect(s, kernel, 1, 1, "n = 1");
        Ok(s.Call("param.set", A(("name", "n"), ("expression", "6"))), s);
        Expect(s, kernel, 6, 1, "n = 6");
        // Undo and redo walk the same states.
        Assert.True(s.UndoStep()); Expect(s, kernel, 1, 1, "undo to n = 1");
        Assert.True(s.UndoStep()); Expect(s, kernel, 3, 1, "undo to n = 3");
        Assert.True(s.RedoStep()); Assert.True(s.RedoStep()); Expect(s, kernel, 6, 1, "redo to n = 6");
        // Rolled back before the combine and forward again.
        s.Doc.Marker = s.Doc.IndexOf(c.Id); s.Recompute();
        Assert.Equal(7, s.State.Bodies.Count, "before the combine: the plate, the drill and five copies");
        s.Doc.Marker = -1; s.Recompute();
        Expect(s, kernel, 6, 1, "rolled forward");
    });

    [Test]
    public static void FollowingIsSavedAndSwitchedOffByTheUser() => Kernels.ForEach((s, kernel) =>
    {
        Drilled(s);
        var path = Path.Combine(Path.GetTempPath(), $"tarazedcad_follow_{kernel}_{Environment.ProcessId}.apx");
        try
        {
            s.Save(path);
            using var t = new CadSession(s.Kernel);
            t.Open(path);
            Assert.True(Combine(t).Follow, "saved and read");
            Assert.Equal(Combine(s).Followed, Combine(t).Followed);
            Ok(t.Call("param.set", A(("name", "n"), ("expression", "8"))), t);
            Expect(t, kernel, 8, 1, "reopened, n = 8");
        }
        finally { File.Delete(path); }
        // Switched off, the combine is the one of before v165: the copies it was made with and no others.
        Combine(s).Follow = false;
        Ok(s.Call("param.set", A(("name", "n"), ("expression", "8"))), s);
        Expect(s, kernel, 4, 5, "not following, n = 8: four holes, four loose drills");
    });

    [Test]
    public static void ADesignFromBeforeV165IsReadAsItWas()
    {
        using var s = new CadSession(KernelFactory.CreateMeshKernel());
        Drilled(s);
        // What v164 wrote: no word about following.
        var c = Combine(s);
        c.Follow = false; c.Followed = "";

        Assert.True(!new CombineFeature().Follow && new CombineFeature().Followed == "", "what a file without the two properties gives");
        var path = Path.Combine(Path.GetTempPath(), $"tarazedcad_v164_{Environment.ProcessId}.apx");
        try
        {
            s.Save(path);
            using var t = new CadSession(KernelFactory.CreateMeshKernel());
            t.Open(path);
            Assert.False(Combine(t).Follow, "an old design follows nothing");
            Ok(t.Call("param.set", A(("name", "n"), ("expression", "8"))), t);
            Expect(t, "mesh", 4, 5, "old design, n = 8: as it always was");
        }
        finally { File.Delete(path); }
    }

    [Test]
    public static void SomeCopiesOnlyIsNotFollowing() => Kernels.ForEach((s, kernel) =>
    {
        PlateAndDrill(s);
        Ok(s.Call("select.bodies", A(("feature", "Drill"))), s);
        Ok(s.Call("feature.circular_pattern", A(("axis", "Z"), ("count", "n"), ("operation", "NewBody"), ("name", "Drills"))), s);
        // The plate, the drill and two of the three copies.
        var copies = s.State.Bodies.Where(b => b.CreatedBy == s.Doc.Features.Last().Id).Select(b => b.Key).ToList();
        Ok(s.Call("select.item", new { Kind = "Body", Key = s.State.Bodies.First().Key }), s);
        Ok(s.Call("select.bodies", A(("feature", "Drill"), ("extend", true))), s);
        foreach (var k in copies.Take(2)) Ok(s.Call("select.item", new { Kind = "Body", Key = k, Extend = true }), s);
        Ok(s.Call("feature.combine", A(("operation", "Subtract"), ("name", "Holes"))), s);
        Assert.False(Combine(s).Follow, "two of three copies: nothing is followed");
        Assert.Equal("", Combine(s).Followed);
        Expect(s, kernel, 3, 2, "three holes, one drill left");
        Ok(s.Call("param.set", A(("name", "n"), ("expression", "8"))), s);
        Expect(s, kernel, 3, 6, "n = 8: the same three holes, five drills left");
    });

    [Test]
    public static void RectangularPatternAndMirrorAreFollowedToo() => Kernels.ForEach((s, kernel) =>
    {
        // A row of drills along X, count "n".
        Ok(s.Call("param.add", A(("name", "n"), ("expression", "2"), ("unit", "None"))), s);
        Ok(s.Call("feature.cylinder", A(("diameter", "100 mm"), ("height", "10 mm"), ("name", "Plate"))), s);
        Ok(s.Call("feature.cylinder", A(("x", "-30 mm"), ("z", "-5 mm"), ("diameter", "6 mm"), ("height", "20 mm"), ("operation", "NewBody"), ("name", "Drill"))), s);
        Ok(s.Call("select.bodies", A(("feature", "Drill"))), s);
        Ok(s.Call("feature.rectangular_pattern", A(("direction1", "X"), ("count1", "n"), ("spacing1", "12 mm"), ("operation", "NewBody"), ("name", "Row"))), s);
        // The row mirrored to the other side of the plate (about the XZ plane the drills stand on: moved off it first).
        SelectPlateAndDrills(s, "Row");
        Ok(s.Call("feature.combine", A(("operation", "Subtract"), ("name", "Holes"))), s);
        Assert.True(Combine(s).Follow);
        Expect(s, kernel, 2, 1, "row of 2");
        Ok(s.Call("param.set", A(("name", "n"), ("expression", "5"))), s);
        Expect(s, kernel, 5, 1, "row of 5");
    });

    [Test]
    public static void AMirrorsCopyIsFollowed() => Kernels.ForEach((s, kernel) =>
    {
        PlateAndDrill(s);
        Ok(s.Call("select.bodies", A(("feature", "Drill"))), s);
        Ok(s.Call("feature.mirror", A(("plane", "YZ"), ("operation", "NewBody"), ("name", "Other Side"))), s);
        SelectPlateAndDrills(s, "Other Side");
        Ok(s.Call("feature.combine", A(("operation", "Subtract"), ("name", "Holes"))), s);
        Assert.True(Combine(s).Follow);
        Expect(s, kernel, 2, 1, "drill and its mirror image");
        // The mirror suppressed: its copy is not made and is not missed.
        s.Doc.Features.OfType<MirrorFeature>().Single().Suppressed = true; s.Recompute();
        Expect(s, kernel, 1, 1, "mirror suppressed");
    });

    [Test]
    public static void APatternThatJoinsCopiesThatDoNotTouchIsFollowedToo() => Kernels.ForEach((s, kernel) =>
    {
        // Operation Join on copies that do not touch the drill: the "one body" comes out in lumps, each a body of its
        // own (the first keeps the drill's key, the others are keyed "<drill>/<pattern>.<i>"), so the same fault.
        PlateAndDrill(s);
        Ok(s.Call("select.bodies", A(("feature", "Drill"))), s);
        Ok(s.Call("feature.circular_pattern", A(("axis", "Z"), ("count", "n"), ("operation", "Join"), ("name", "Drills"))), s);
        Assert.Equal(5, s.State.Bodies.Count, "the plate and four drills, each a body");
        SelectPlateAndDrills(s);
        Ok(s.Call("feature.combine", A(("operation", "Subtract"), ("name", "Holes"))), s);
        Assert.True(Combine(s).Follow, "follows the joining pattern");
        Expect(s, kernel, 4, 1, "n = 4");
        Ok(s.Call("param.set", A(("name", "n"), ("expression", "8"))), s);
        Expect(s, kernel, 8, 1, "n = 8");
        Ok(s.Call("param.set", A(("name", "n"), ("expression", "2"))), s);
        Expect(s, kernel, 2, 1, "n = 2");
    });

    [Test]
    public static void ANewCombineInItsDialogFollowsAtOnce() => Kernels.ForEach((s, kernel) =>
    {
        PlateAndDrill(s);
        Ok(s.Call("select.bodies", A(("feature", "Drill"))), s);
        Ok(s.Call("feature.circular_pattern", A(("axis", "Z"), ("count", "n"), ("operation", "NewBody"), ("name", "Drills"))), s);
        SelectPlateAndDrills(s);
        // What the command does with a user in front of it: the feature from the selection, then its dialog.
        var f = new CombineFeature { Operation = BooleanOp.Subtract };
        Assert.True(f.InitFromSelection(s.Selection, s.State, s.Doc));
        var edit = s.BeginFeatureEdit(f, isNew: true);
        Assert.True(f.Follow, "decided as the dialog opens, so the switch is there to be seen");
        Assert.True(TarazedCad.Core.Rna.RnaStruct.For(typeof(CombineFeature)).Get("follow").IsVisible(f));
        edit.Commit();
        Ok(s.Call("param.set", A(("name", "n"), ("expression", "7"))), s);
        Expect(s, kernel, 7, 1, "n = 7");
        // A script's own word stands: follow=False on a combine that could follow.
        Assert.True(s.UndoStep()); Assert.True(s.UndoStep());
        Assert.Equal(5, s.State.Bodies.Count, "the combine undone");
        SelectPlateAndDrills(s);
        Ok(s.Call("feature.combine", A(("operation", "Subtract"), ("follow", false), ("name", "Holes"))), s);
        Assert.False(Combine(s).Follow, "the script said no");
        Ok(s.Call("param.set", A(("name", "n"), ("expression", "7"))), s);
        Expect(s, kernel, 4, 4, "not following: four holes, three loose drills");
        // And a script changing the tool list of an existing combine is a change by hand.
        Assert.True(s.UndoStep());
        Combine(s).Follow = true; s.Recompute();
        var tools = Combine(s).Tools.ToList();
        Ok(s.Call("timeline.set_property", A(("feature", "Holes"), ("property", "tools"), ("value", "[" + string.Join(",", tools.Take(2).Select(k => "\"" + k + "\"")) + "]"))), s);
        Assert.False(Combine(s).Follow, "two of the four: nothing followed");
        Expect(s, kernel, 2, 3, "two holes, two drills left");
    });

    [Test]
    public static void AConfigurationsCountIsFollowed() => Kernels.ForEach((s, kernel) =>
    {
        Drilled(s);
        Ok(s.Call("config.add", A(("name", "Eight"))), s);
        Ok(s.Call("config.add", A(("name", "Three"))), s);
        Ok(s.Call("config.add_column", A(("kind", "parameter"), ("target", "n"))), s);
        Ok(s.Call("config.set_cell", A(("config", "Eight"), ("column", "n"), ("value", "8"))), s);
        Ok(s.Call("config.set_cell", A(("config", "Three"), ("column", "n"), ("value", "3"))), s);
        Ok(s.Call("config.activate", A(("config", "Eight"))), s);
        Expect(s, kernel, 8, 1, "Eight");
        Ok(s.Call("config.activate", A(("config", "Three"))), s);
        Expect(s, kernel, 3, 1, "Three");
        Ok(s.Call("config.activate", A(("config", "Default"))), s);
        Expect(s, kernel, 4, 1, "Default");
    });

    [Test]
    public static void TheDialogShowsTheSwitchAndAHandPickedListStopsFollowing() => Kernels.ForEach((s, kernel) =>
    {
        Drilled(s);
        Ok(s.Call("param.set", A(("name", "n"), ("expression", "6"))), s);
        var c = Combine(s);
        var rna = TarazedCad.Core.Rna.RnaStruct.For(typeof(CombineFeature));
        Assert.True(rna.Get("follow").IsVisible(c), "the switch shows on a combine that has a pattern to follow");
        Assert.False(rna.Get("follow").IsVisible(new CombineFeature()), "and not on one that has none");
        // Opened for editing: the tool list is the pattern's copies as they are now (six drills), so what is
        // highlighted is what is cut.
        var edit = s.BeginFeatureEdit(c, isNew: false);
        Assert.Equal(6, c.Tools.Count, "the drill and five copies, as the pattern makes them now");
        Assert.True(c.Follow);
        // One copy taken out of the list by hand: not every copy any more, so nothing is followed.
        var one = c.Tools.Last();
        var fewer = c.Tools.Where(k => k != one).ToList();
        edit.Set("tools", fewer);
        Assert.False(c.Follow, "a copy deselected: the combine keeps the list as picked");
        Assert.Equal("", c.Followed);
        edit.Commit();
        Expect(s, kernel, 5, 2, "five holes, the deselected drill stays");
        // Put back: every copy again, so it follows again.
        edit = s.BeginFeatureEdit(c, isNew: false);
        edit.Set("tools", fewer.Append(one).ToList());
        Assert.True(c.Follow, "every copy picked again");
        // The user may still switch it off, and it stays off through OK.
        edit.Set("follow", false);
        edit.Commit();
        Assert.False(c.Follow, "switched off by hand");
        Expect(s, kernel, 6, 1, "six holes");
        Ok(s.Call("param.set", A(("name", "n"), ("expression", "8"))), s);
        Expect(s, kernel, 6, 3, "not following: six holes and two new drills");
    });
}
