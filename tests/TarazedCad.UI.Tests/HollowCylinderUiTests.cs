using TarazedCad.Core.Features;
using TarazedCad.Core.Session;
using TarazedCad.Mathematics;
using TarazedCad.Testing;
using TarazedCad.UI;
using TarazedCad.UI.Editors;
using TarazedCad.UI.Screen;
using TarazedCad.UI.Toolkit;
using TarazedCad.UI.Viewport;

/// <summary>
/// CREATE ▸ Cylinder in the window: Hollow brings Wall Thickness, Ends and the inner walls' rows; End Thickness comes
/// with a closed end; "Add inner wall" and the cross on a row add and take out walls, each previewed as a body.
/// </summary>
public static class HollowCylinderUiTests
{
    [Test]
    public static void TheWallsAreRowsThatAddAndTakeOutAndShowOnlyWhenHollow()
    {
        var painter = new AddonWorkspaceTests.NoPainter { Said = new List<string>() };
        var ui = new Ui(painter, Theme.Light);
        using var session = new CadSession(KernelFactory.CreateMeshKernel());
        var view = new View3DEditor(null, new RoutePipeDialogTests.NoGpu());
        var wb = new Workbench(session, ui, new AddonWorkspaceTests.NoPlatform(), view);
        var screen = new Rect(0, 0, 1440, 900);
        void Frame(Action? input = null)
        {
            painter.Said!.Clear();
            ui.In.BeginFrame(); ui.In.Time += 0.016;
            input?.Invoke();
            ui.BeginFrame(); wb.Frame(screen); ui.EndFrame();
        }
        void Click(Rect r)
        {
            Frame(() => { ui.In.Mouse = new Vec2f(r.X + r.W / 2, r.Y + r.H / 2); });
            Frame(() => { ui.In.Pressed[0] = true; ui.In.Down[0] = true; });
            Frame(() => { ui.In.Down[0] = false; ui.In.Released[0] = true; });
            Frame();
        }
        bool Says(string word) => painter.Said!.Contains(word);
        Frame(); Frame();

        Assert.True(wb.Call("feature.cylinder", null, invoke: true));
        Frame(); Frame();
        Assert.True(wb.Dialog.Session != null && session.ActiveEdit != null, "the dialog is open");
        var f = (CylinderFeature)wb.Dialog.Session!.Feature;
        // Solid: Hollow is offered, none of what goes with it is shown.
        Assert.True(Says("Diameter") && Says("Height") && Says("Hollow"), "the solid cylinder's rows");
        foreach (var word in new[] { "Wall Thickness", "Ends", "End Thickness", "Add inner wall", "Inner walls: none" })
            Assert.True(!Says(word), $"solid: no \"{word}\"");
        Assert.Equal(0, WallRows.Drawn.Count, "no wall rows on a solid cylinder");
        float solid = wb.Dialog.Rect.H;

        // Hollow: the wall, the ends and the (empty) list of inner walls; a tube has no End Thickness.
        f.Hollow = true; f.Diameter = "60 mm";
        wb.Dialog.Session.Preview();
        Frame(); Frame();
        foreach (var word in new[] { "Wall Thickness", "Ends", "Open Both", "Inner walls: none", "Add inner wall" })
            Assert.True(Says(word), $"hollow: the dialog says \"{word}\": {string.Join(" | ", painter.Said!.Where(t => t.Length < 40))}");
        Assert.True(!Says("End Thickness"), "a tube has no closed end");
        Assert.True(wb.Dialog.Rect.H > solid + 60, "the dialog grew by the new rows");
        Assert.Equal(1, session.State.Bodies.Count, "the preview is the tube");

        // A closed end brings End Thickness, reading as the wall does, and the note says so.
        f.Ends = CylinderEnds.ClosedBottom;
        wb.Dialog.Session.Preview();
        Frame(); Frame();
        Assert.True(Says("End Thickness") && Says("Closed Bottom"), "a cup has an End Thickness");
        Assert.True((wb.Dialog.Session.Message ?? f.DialogNote ?? "").Contains("End Thickness is the same as Wall Thickness (2 mm)"), f.DialogNote ?? "");

        // Add inner wall: a row with a gap and a thickness (the outer wall's to begin with), and a second body.
        Click(WallRows.Drawn["add"]);
        Assert.Equal("2 2", f.InnerWalls);
        Frame();
        Assert.True(WallRows.Drawn.ContainsKey("gap0") && WallRows.Drawn.ContainsKey("thickness0") && WallRows.Drawn.ContainsKey("del0"), "the wall has a row");
        Assert.True(Says("Inner walls (mm): gap outside, thickness"), "the rows have a heading");
        Assert.Equal(FeatureHealth.Ok, wb.Dialog.Session.Health, wb.Dialog.Session.Message ?? "");
        Assert.Equal(2, session.State.Bodies.Count, "the inner wall is previewed as a body of its own");
        Assert.True(f.DialogNote!.Contains("1 inner wall: every wall is a body of its own"), f.DialogNote);
        float one = wb.Dialog.Rect.H;

        // A second wall is like the one before it; the dialog grows by its row.
        Click(WallRows.Drawn["add"]);
        Assert.Equal("2 2; 2 2", f.InnerWalls);
        Frame();
        Assert.Equal(3, session.State.Bodies.Count, "three walls, three bodies");
        Assert.True(wb.Dialog.Rect.H > one + 10, "a row more");

        // Walls that do not fit are said in the dialog with the most that fits, and the dialog stays open.
        f.InnerWalls = "2 2; 2 30";
        wb.Dialog.Session.Preview();
        Frame(); Frame();
        Assert.Equal(FeatureHealth.Error, wb.Dialog.Session.Health);
        Assert.True((wb.Dialog.Session.Message ?? "").Contains("Gap 2 and Thickness 2 leave no room"), $"said: {wb.Dialog.Session.Message}");
        f.InnerWalls = "2 2; 3 1";
        wb.Dialog.Session.Preview();
        Frame(); Frame();
        Assert.Equal(FeatureHealth.Ok, wb.Dialog.Session.Health, wb.Dialog.Session.Message ?? "");

        // The cross on the first row takes that wall out; the other stays.
        Click(WallRows.Drawn["del0"]);
        Assert.Equal("3 1", f.InnerWalls);
        Frame();
        Assert.Equal(2, session.State.Bodies.Count, "two bodies again");
        Assert.True(!WallRows.Drawn.ContainsKey("gap1"), "one row left");

        // Hollow off: the rows go, and the cylinder is solid again (what was typed is kept for when it is hollow again).
        f.Hollow = false;
        wb.Dialog.Session.Preview();
        Frame(); Frame();
        Assert.True(!Says("Add inner wall") && !Says("Wall Thickness") && WallRows.Drawn.Count == 0, "solid: the rows are gone");
        Assert.Equal(1, session.State.Bodies.Count, "one solid body");
        f.Hollow = true;
        wb.Dialog.Session.Preview();
        Frame(); Frame();

        // OK keeps the feature and its two bodies, the inner one named after the outer.
        wb.Dialog.Commit();
        Frame();
        Assert.True(wb.Dialog.Session == null && session.ActiveEdit == null, "the dialog closed");
        var made = session.State.Bodies.Where(b => b.CreatedBy == f.Id).ToList();
        Assert.Equal(2, made.Count);
        Assert.Equal($"{made[0].DefaultName} inner 1", made[1].DefaultName);

        // The Dome's dialog has the same rows when hollow.
        Assert.True(wb.Call("feature.dome", null, invoke: true));
        Frame(); Frame();
        var dome = (DomeFeature)wb.Dialog.Session!.Feature;
        Assert.True(!Says("Add inner wall"), "a solid dome: no rows");
        dome.Hollow = true;
        wb.Dialog.Session.Preview();
        Frame(); Frame();
        Assert.True(Says("Add inner wall") && Says("Inner walls: none"), "a hollow dome has the rows");
        Click(WallRows.Drawn["add"]);
        Assert.Equal("2 2", dome.InnerWalls);
        Frame();
        Assert.Equal(2, session.State.Bodies.Count(b => b.CreatedBy == dome.Id), "a dome inside the dome");
        wb.Dialog.Cancel();
        Frame();
    }
}
