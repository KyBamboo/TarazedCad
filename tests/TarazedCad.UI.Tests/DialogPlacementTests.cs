using TarazedCad.Core.Ops;
using TarazedCad.Testing;
using TarazedCad.UI.Toolkit;

/// <summary>
/// The author's list of 22 Dec, item 1: no dialog over the view cube. The feature dialog was docked at the top right of
/// the view, where the cube is, so it covered the cube in every window (in a narrow one, as in the author's picture, it
/// was pushed left and still covered it). Now it docks at the right under the cube (beside it only when too tall to fit
/// there whole), and dragged onto it, it is put back beside or under it.
/// </summary>
public static class DialogPlacementTests
{
    private static readonly Rect[] Windows = { new(0, 0, 1440, 900), new(0, 0, 1100, 720), new(0, 0, 900, 640), new(0, 0, 760, 600) };

    [Test]
    public static void TheFeatureDialogIsNeverOverTheViewCube()
    {
        foreach (var screen in Windows)
        {
            using var d = new DialogDriver(screen: screen);
            Assert.True(d.Session.Call("feature.box", new Dictionary<string, object?> { ["length"] = "60 mm", ["width"] = "40 mm", ["height"] = "20 mm" }) == OpStatus.Finished);
            Assert.True(d.Wb.Call("feature.cylinder", null, invoke: true));
            d.Frame(); d.Frame();
            var cube = d.View.CubeCorner;
            var dialog = d.Wb.Dialog.Rect;
            Assert.True(!cube.IsEmpty && cube.W > 60, $"{screen}: the cube's corner is known: {cube}");
            Console.WriteLine($"    window {screen.W:F0} x {screen.H:F0}: cube {cube}, dialog {dialog}");
            Assert.True(!dialog.Overlaps(cube), $"{screen}: the dialog {dialog} is clear of the cube {cube}");
            bool under = dialog.Y >= cube.Bottom && dialog.Right > cube.X, beside = dialog.Right <= cube.X && dialog.Y < cube.Bottom;
            Assert.True(under || beside, $"{screen}: docked under the cube at the right, or beside it: {dialog}, cube {cube}");
            if (screen.W >= 1440) Assert.True(under, $"{screen}: with room below, under the cube at the right, covering no more of the model than before: {dialog}");

            // Dragged by its title onto the middle of the cube, it is put back beside or under it.
            var grab = new Vec2f(dialog.X + 100, dialog.Y + 12);
            var onto = new Vec2f(cube.CenterX, cube.CenterY) + new Vec2f(100 - dialog.W / 2, 12);
            d.Frame(() => { d.Ui.In.Mouse = grab; });
            d.Frame(() => { d.Ui.In.Mouse = grab; d.Ui.In.Pressed[0] = true; d.Ui.In.Down[0] = true; });
            d.Frame(() => { d.Ui.In.Mouse = onto; d.Ui.In.Down[0] = true; });
            d.Frame(() => { d.Ui.In.Mouse = onto; d.Ui.In.Down[0] = true; });
            d.Frame(() => { d.Ui.In.Mouse = onto; d.Ui.In.Released[0] = true; });
            d.Frame();
            var dragged = d.Wb.Dialog.Rect;
            Assert.True(Math.Abs(dragged.X - dialog.X) + Math.Abs(dragged.Y - dialog.Y) > 1, $"{screen}: the drag moved it: {dialog} → {dragged}");
            Assert.True(!dragged.Overlaps(d.View.CubeCorner), $"{screen}: dragged onto the cube, the dialog {dragged} is still clear of it {d.View.CubeCorner}");
        }
    }

    [Test]
    public static void ABoxIsMovedOffTheCornerByTheSmallerMove()
    {
        var view = new Rect(0, 0, 1000, 700);
        var cube = new Rect(840, 0, 160, 170);
        Assert.Equal(new Rect(100, 100, 200, 300), new Rect(100, 100, 200, 300).KeptOff(cube, view), "clear: left as it is");
        Assert.Equal(new Rect(632, 20, 200, 300), new Rect(700, 20, 200, 300).KeptOff(cube, view), "to the left: 68 px against 158 down");
        Assert.Equal(new Rect(700, 178, 200, 300), new Rect(700, 160, 200, 300).KeptOff(cube, view), "down: 18 px against 68 left");
        var narrow = new Rect(600, 0, 400, 700);
        Assert.Equal(new Rect(620, 178, 330, 300), new Rect(620, 20, 330, 300).KeptOff(cube, narrow), "no room on the left: under it");
        Assert.Equal(new Rect(700, 20, 200, 300), new Rect(700, 20, 200, 300).KeptOff(Rect.Empty, view), "nothing to keep clear");
    }
}
