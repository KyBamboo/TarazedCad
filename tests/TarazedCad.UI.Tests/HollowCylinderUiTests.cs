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

    /// <summary>
    /// Shell's inner walls (v193) are the same rows: offered while Shells is 1, and Shells and Gap offered while there
    /// are none, so the shells inside are said one way at a time (all alike, or each its own gap and thickness).
    /// </summary>
    [Test]
    public static void TheShellHasTheSameRowsWhileShellsIsOne()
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
        Assert.True(session.Call("feature.box", new Dictionary<string, object?> { ["length"] = "60 mm", ["width"] = "40 mm", ["height"] = "30 mm" }) == TarazedCad.Core.Ops.OpStatus.Finished);
        Assert.True(session.Call("select.faces", new { Body = session.State.Bodies.Single().Key, Normal = "-Z" }) == TarazedCad.Core.Ops.OpStatus.Finished);
        Assert.True(wb.Call("feature.shell", null, invoke: true));
        Frame(); Frame();
        var f = (ShellFeature)wb.Dialog.Session!.Feature;
        Assert.True(Says("Shells") && Says("Inner walls: none") && Says("Add inner wall"), $"Shells and the rows: {string.Join(" | ", painter.Said!.Where(t => t.Length < 40))}");
        Assert.True(!Says("Gap"), "one shell: no Gap");

        // A row: the inner wall as thick as the shell, as far in; Shells goes while there is one.
        Click(WallRows.Drawn["add"]);
        Assert.Equal("2 2", f.InnerWalls);
        Frame();
        Assert.True(WallRows.Drawn.ContainsKey("gap0") && WallRows.Drawn.ContainsKey("thickness0"), "the wall has a row");
        Assert.True(!Says("Shells"), "Shells is not offered beside the rows");

        // Taken out: Shells is back. Shells above 1: Gap, and no rows.
        Click(WallRows.Drawn["del0"]);
        Assert.Equal("", f.InnerWalls);
        Frame();
        Assert.True(Says("Shells"), "Shells is back");
        f.Shells = 3;
        wb.Dialog.Session.Preview();
        Frame(); Frame();
        Assert.True(Says("Gap") && !Says("Add inner wall") && WallRows.Drawn.Count == 0, "Shells 3: Gap, no rows");
        wb.Dialog.Cancel();
        Frame();
    }

    /// <summary>
    /// End Thickness as it is used at the dialog (v185 had the inner caps jump when Wall Thickness passed a typed End
    /// Thickness): empty it follows the wall and shows what it comes to; typed it stays typed, also when equal, and
    /// sweeping the wall past it moves nothing but the walls; emptied it follows again.
    /// </summary>
    [Test]
    public static void EndThicknessIsEmptyWhileItFollowsAndStaysTypedWhenEqual()
    {
        AddonWorkspaceTests.NoPainter painter = new() { Said = new List<string>(), Placed = new List<(string, float, float)>() };
        Ui ui = new(painter, Theme.Light);
        using var session = new CadSession(KernelFactory.CreateMeshKernel());
        var view = new View3DEditor(null, new RoutePipeDialogTests.NoGpu());
        Workbench wb = new(session, ui, new AddonWorkspaceTests.NoPlatform(), view);
        var screen = new Rect(0, 0, 1440, 900);
        void Frame(Action? input = null)
        {
            painter.Said!.Clear(); painter.Placed!.Clear();
            ui.In.BeginFrame(); ui.In.Time += 0.016;
            input?.Invoke();
            ui.BeginFrame(); wb.Frame(screen); ui.EndFrame();
        }
        void ClickAt(float x, float y)
        {
            Frame(() => { ui.In.Mouse = new Vec2f(x, y); });
            Frame(() => { ui.In.Pressed[0] = true; ui.In.Down[0] = true; });
            Frame(() => { ui.In.Down[0] = false; ui.In.Released[0] = true; });
            Frame();
        }
        // A row of the dialog by its label: where its field is, and what is written in the field.
        (float X, float Y) Field(string label)
        {
            var at = painter.Placed!.Last(t => t.Text == label);
            return (wb.Dialog.Rect.X + 12 + 306 * 0.42f + 30, at.Y + 4);
        }
        string Shown(string label)
        {
            var at = painter.Placed!.Last(t => t.Text == label);
            float x0 = wb.Dialog.Rect.X + 12 + 306 * 0.42f;
            return string.Join("", painter.Placed!.Where(t => Math.Abs(t.Y - at.Y) < 6 && t.X >= x0 && t.Text != label).Select(t => t.Text));
        }
        // Typing as at the keyboard: click the field (its text is selected), type, and click another field to leave it.
        void Type(string label, string text, string leaveBy)
        {
            var (x, y) = Field(label);
            ClickAt(x, y);
            Assert.True(ui.IsEditingText, $"{label} has the keyboard");
            // (A click puts the caret where it lands; Ctrl+A takes the whole text, and what is typed replaces it.)
            Frame(() => { ui.In.Mods = Mods.Ctrl; ui.In.Keys.Add(new KeyPress("A", Mods.Ctrl, false)); });
            ui.In.Mods = Mods.None;
            if (text.Length == 0) Frame(() => ui.In.Keys.Add(new KeyPress("Backspace", Mods.None, false)));
            else Frame(() => ui.In.Text.Append(text));
            var (lx, ly) = Field(leaveBy);
            ClickAt(lx, ly);
            Frame(); Frame();
        }
        // (A bare number typed in a millimetre design is kept as typed: "6" and "6 mm" are the same length.)
        static string Mm(string text) => text.Replace(" mm", "");
        Frame(); Frame();

        Assert.True(wb.Call("feature.cylinder", null, invoke: true));
        Frame(); Frame();
        var dialog = wb.Dialog.Session!;
        var f = (CylinderFeature)dialog.Feature;
        // The cover from the report: Ø100 × 50, closed at the top, two walls inside it.
        f.Diameter = "100 mm"; f.Height = "50 mm"; f.Hollow = true; f.Ends = CylinderEnds.ClosedTop; f.InnerWalls = "0.25 20; 2 2";
        dialog.Preview();
        Frame(); Frame();
        double Vol(int i) => session.Kernel.MassProperties(session.State.Bodies.Where(b => b.CreatedBy == f.Id).ElementAt(i).Shape!).Volume;
        double Wall(double R, double r, double h, double ends) => Math.PI * (R * R * h - r * r * (h - ends));

        // Nothing typed: the field is empty and shows, greyed, the wall's 2 mm; every cap is 2 thick.
        Assert.True(f.EndFollows, "it follows to begin with");
        Assert.Equal("2", Mm(Shown("End Thickness")), "the empty field shows what it comes to");
        Assert.RelNear(Wall(47.75, 27.75, 47.75, 2), Vol(1), 1e-2, "inner wall 1's cap follows the outer wall: 2 thick");

        // The wall typed to 6: End Thickness still follows, and shows 6 mm.
        Type("Wall Thickness", "6", leaveBy: "Diameter");
        Assert.Equal("6", Mm(f.WallThickness.Text));
        Assert.True(f.EndFollows, "typing the wall leaves End Thickness following");
        Assert.Equal("6", Mm(Shown("End Thickness")));
        Assert.True((f.DialogNote ?? "").Contains("End Thickness is the same as Wall Thickness (6"), f.DialogNote ?? "");
        double caps6 = Vol(1);
        Assert.RelNear(Wall(43.75, 23.75, 43.75, 6), caps6, 1e-2, "inner wall 1 under a 6 mm top, its own top 6 thick");

        // 6 typed into End Thickness, the same as the wall: it is typed now, and stays so.
        Type("End Thickness", "6", leaveBy: "Diameter");
        Assert.True(!f.EndFollows && Mm(f.EndThickness.Text) == "6", "typed, though equal to the wall");
        Assert.True(!(f.DialogNote ?? "").Contains("End Thickness is the same"), "the note no longer says it follows");
        Assert.RelNear(caps6, Vol(1), 1e-9, "the same caps as when it followed a 6 mm wall");

        // The wall swept past it: 5.92, 6, 6.07. The caps stay 6 thick; only the walls' radii move.
        foreach (var (typed, wall) in new[] { ("5.92", 5.92), ("6", 6.0), ("6.07", 6.07) })
        {
            Type("Wall Thickness", typed, leaveBy: "Diameter");
            Assert.Equal(typed, Mm(f.WallThickness.Text));
            Assert.True(!f.EndFollows && Mm(f.EndThickness.Text) == "6", $"wall {typed}: End Thickness is still the typed 6");
            Assert.Equal(FeatureHealth.Ok, dialog.Health, dialog.Message ?? "");
            double r1 = 50 - wall - 0.25, r2 = r1 - 22;
            Assert.RelNear(Wall(r1, r1 - 20, 43.75, 6), Vol(1), 1e-2, $"wall {typed}: inner wall 1's top is 6 thick");
            Assert.RelNear(Wall(r2, r2 - 2, 35.75, 6), Vol(2), 1e-2, $"wall {typed}: inner wall 2's top is 6 thick");
            var box = session.Kernel.Bounds(session.State.Bodies.Where(b => b.CreatedBy == f.Id).ElementAt(1).Shape!);
            Assert.Near(43.75, box.Max.Z, 1e-6, $"wall {typed}: inner wall 1 ends the gap under the 6 mm top");
        }

        // Emptied: it follows again, and shows the wall's 6.07 mm.
        Type("End Thickness", "", leaveBy: "Diameter");
        Assert.True(f.EndFollows, "an emptied field follows again");
        Assert.Equal("6.07", Mm(Shown("End Thickness")));
        Assert.RelNear(Wall(43.68, 23.68, 43.68, 6.07), Vol(1), 1e-2, "the caps as thick as the wall once more");
        wb.Dialog.Cancel();
        Frame();
    }
}
