using TarazedCad.Core.Features;
using TarazedCad.Core.Ops;
using TarazedCad.Testing;
using TarazedCad.UI.Editors;
using TarazedCad.UI.Toolkit;

/// <summary>
/// The author's list of 22 Dec, items 5, 6 and 7 in the window: the Box's and the Cone's dialogs have the hollow
/// Cylinder's rows (Hollow, Wall Thickness, Ends, End Thickness, the inner walls), and while a hollow is being made the
/// dialog has a See through check box that draws every body see-through, so every wall inside shows: the view only,
/// not in the design, not undoable, off again when the dialog closes.
/// </summary>
public static class HollowBoxConeUiTests
{
    private static void Click(DialogDriver d, Rect r) => d.ClickAt(r.X + 10, r.Y + r.H / 2);

    [Test]
    public static void TheBoxAndTheConeHaveTheWallRowsWhenHollow()
    {
        using var d = new DialogDriver();
        foreach (var op in new[] { "feature.box", "feature.cone" })
        {
            Assert.True(d.Wb.Call(op, null, invoke: true));
            d.Frame(); d.Frame();
            var f = (HollowPrimitiveFeature)d.Wb.Dialog.Session!.Feature;
            Assert.True(d.Says("Hollow"), $"{op}: Hollow is offered: {d.AllSaid}");
            foreach (var word in new[] { "Wall Thickness", "Ends", "Add inner wall", "See through" })
                Assert.True(!d.Says(word), $"{op}, solid: no \"{word}\"");
            f.Hollow = true;
            d.Wb.Dialog.Session.Preview();
            d.Frame(); d.Frame();
            foreach (var word in new[] { "Wall Thickness", "Ends", "Open Both", "Inner walls: none", "Add inner wall", "See through" })
                Assert.True(d.Says(word), $"{op}, hollow: the dialog says \"{word}\": {d.AllSaid}");
            Assert.Equal(FeatureHealth.Ok, d.Wb.Dialog.Session.Health, d.Wb.Dialog.Session.Message ?? "");
            Click(d, WallRows.Drawn["add"]);
            Assert.Equal("2 2", f.InnerWalls, $"{op}: a wall inside");
            d.Frame();
            Assert.Equal(FeatureHealth.Ok, d.Wb.Dialog.Session.Health, d.Wb.Dialog.Session.Message ?? "");
            Assert.Equal(2, d.Session.State.Bodies.Count(b => b.CreatedBy == f.Id), $"{op}: the inner wall is previewed as a body of its own");
            Assert.True(!d.Wb.Dialog.Rect.Overlaps(d.View.CubeCorner), $"{op}: the dialog is clear of the view cube");
            d.Wb.Dialog.Cancel();
            d.Frame();
        }
    }

    [Test]
    public static void SeeThroughShowsEveryWallForTheTimeBeing()
    {
        using var d = new DialogDriver();
        var s = d.Session;
        Assert.True(s.Call("feature.box", new Dictionary<string, object?> { ["length"] = "120 mm", ["width"] = "80 mm", ["height"] = "5 mm", ["y"] = "-100 mm" }) == OpStatus.Finished);
        int stepsBefore = s.Undo.Steps.Count;
        IReadOnlyList<TarazedCad.UI.Viewport.BodyDraw> Shown() { d.View.BuildDrawLists(); return d.View.BodiesShown; }

        Assert.True(d.Wb.Call("feature.cylinder", null, invoke: true));
        d.Frame(); d.Frame();
        var f = (CylinderFeature)d.Wb.Dialog.Session!.Feature;
        f.Diameter = "60 mm"; f.Hollow = true; f.Ends = CylinderEnds.ClosedBottom; f.InnerWalls = "4 2; 3 1.5";
        d.Wb.Dialog.Session.Preview();
        d.Frame(); d.Frame();
        Assert.True(!d.Wb.Dialog.SeeThrough && !d.Wb.Dialog.SeeThroughBox.IsEmpty, "offered, and off to begin with");
        Assert.True(Shown().All(b => b.Opacity == 1), "every body solid as drawn");

        // On: every body see-through, the plate as well as the walls being made, so every wall inside shows.
        Click(d, d.Wb.Dialog.SeeThroughBox);
        Assert.True(d.Wb.Dialog.SeeThrough, "ticked");
        var shown = Shown();
        Assert.Equal(4, shown.Count, "the plate and the cup's three walls");
        Assert.True(shown.All(b => b.Opacity == FeatureDialog.SeeThroughOpacity), $"all see-through: {string.Join(", ", shown.Select(b => b.Opacity))}");
        // The view only: nothing in the design changed, nothing to undo, the preview the same.
        Assert.True(s.Doc.Bodies.Values.All(m => m.Opacity == 1), "no body's own opacity was touched");
        Assert.Equal(stepsBefore, s.Undo.Steps.Count, "no undo step");
        Assert.Equal(3, s.State.Bodies.Count(b => b.CreatedBy == f.Id), "the same three walls previewed");

        // Off again: solid as before.
        Click(d, d.Wb.Dialog.SeeThroughBox);
        Assert.True(!d.Wb.Dialog.SeeThrough && Shown().All(b => b.Opacity == 1), "unticked: solid again");

        // On, then Hollow switched off: the check box goes and so does the see-through.
        Click(d, d.Wb.Dialog.SeeThroughBox);
        f.Hollow = false;
        d.Wb.Dialog.Session.Preview();
        d.Frame(); d.Frame();
        Assert.True(!d.Says("See through") && d.Wb.Dialog.SeeThroughBox.IsEmpty, "not offered on a solid cylinder");
        Assert.True(Shown().All(b => b.Opacity == 1), "a solid cylinder: nothing see-through");
        f.Hollow = true;
        d.Wb.Dialog.Session.Preview();
        d.Frame(); d.Frame();
        Assert.True(Shown().All(b => b.Opacity == FeatureDialog.SeeThroughOpacity), "hollow again: see-through again, the tick kept while the dialog is open");

        // OK: the dialog closes, the tick goes with it, and nothing of it is kept in the feature.
        d.Wb.Dialog.Commit();
        d.Frame(); d.Frame();
        Assert.True(d.Wb.Dialog.Session == null && !d.Wb.Dialog.SeeThrough, "closed, and See through is off");
        Assert.True(Shown().All(b => b.Opacity == 1), "every body solid again");
        var saved = TarazedCad.Core.Serialization.Json.Serialize(s.Doc, compact: true);
        Assert.True(!saved.Contains("SeeThroughBox") && !saved.Contains("\"SeeThrough\":true"), "nothing of it in the design");

        // The next hollow starts with it off; the Shell's dialog has it too.
        Assert.True(d.Wb.Call("feature.dome", null, invoke: true));
        d.Frame(); d.Frame();
        ((DomeFeature)d.Wb.Dialog.Session!.Feature).Hollow = true;
        d.Wb.Dialog.Session.Preview();
        d.Frame(); d.Frame();
        Assert.True(d.Says("See through") && !d.Wb.Dialog.SeeThrough, "a hollow dome: offered, off");
        d.Wb.Dialog.Cancel();
        d.Frame();
        Assert.True(s.Call("select.faces", new { Body = s.State.Bodies.First(b => b.Shape != null).Key, Normal = "+Z" }) == OpStatus.Finished);
        Assert.True(d.Wb.Call("feature.shell", null, invoke: true));
        d.Frame(); d.Frame();
        Assert.True(d.Says("See through") && !d.Wb.Dialog.SeeThrough, "the Shell: offered, off");
        // (The same as a command, for scripts and the command search.)
        Assert.True(d.Wb.Call("dialog.see_through", new() { ["on"] = true }), "the command");
        Assert.True(Shown().All(b => b.Opacity == FeatureDialog.SeeThroughOpacity), "the Shell: every body see-through");
        d.Wb.Dialog.Cancel();
        d.Frame();
        Assert.True(!d.Wb.Dialog.SeeThrough && Shown().All(b => b.Opacity == 1), "cancelled: off");
    }
}
