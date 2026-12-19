using TarazedCad.Core.Ops;
using TarazedCad.Core.Features;
using TarazedCad.Core.Session;
using TarazedCad.Mathematics;
using TarazedCad.Testing;
using TarazedCad.UI.Viewport;

/// <summary>
/// With Operation Cut the body doing the cutting is not in the result, and v185's preview showed only the hole. Now,
/// while the dialog is open and Operation is Cut or Intersect, the tool is drawn see-through over the preview; with
/// OK or Cancel nothing of it remains.
/// </summary>
public static class CutToolUiTests
{
    [Test]
    public static void TheToolOfACutIsDrawnSeeThroughUntilOkOrCancel()
    {
        using var d = new DialogDriver();
        var s = d.Session;
        Assert.True(s.Call("feature.box", new Dictionary<string, object?> { ["length"] = "60 mm", ["width"] = "60 mm", ["height"] = "20 mm" }) == OpStatus.Finished);
        double plate = 60 * 60 * 20;
        // What the view draws this frame, as the window's frame builds it.
        IReadOnlyList<BodyDraw> Tools() { d.View.BuildDrawLists(); return d.View.ToolsShown; }
        double Volume() => s.State.Bodies.Where(b => b.Shape != null).Sum(b => s.Kernel.MassProperties(b.Shape!).Volume);

        Assert.True(d.Wb.Call("feature.cylinder", null, invoke: true));
        d.Frame(); d.Frame();
        var dialog = d.Wb.Dialog.Session!;
        var f = (CylinderFeature)dialog.Feature;
        f.Diameter = "20 mm"; f.Height = "30 mm";
        dialog.Preview();
        d.Frame();
        Assert.Equal(0, Tools().Count, "New Body: the cylinder is in the result, there is no tool to show");

        // Operation: Cut, picked from the dialog's list.
        d.Pick("Operation", "Cut");
        Assert.Equal(FeatureOperation.Cut, f.Operation);
        Assert.Equal(1, s.State.Bodies.Count(b => b.Shape != null), "the preview of the result: the plate with its hole");
        Assert.RelNear(plate - Math.PI * 100 * 20, Volume(), 1e-2, "the hole is cut");
        var tools = Tools();
        Assert.Equal(1, tools.Count, "the cylinder doing the cutting is drawn");
        var tool = tools[0];
        Assert.True(tool.Opacity is > 0.1f and < 0.5f, $"see-through: {tool.Opacity}");
        Assert.True(!tool.Pickable && !tool.Selected && !tool.Hover, "drawn only: it cannot be picked");
        var box = tool.Mesh.Bounds().Transformed(tool.World);
        Assert.True(box.Min.ApproxEquals(new Vec3d(-10, -10, 0), 0.05) && box.Max.ApproxEquals(new Vec3d(10, 10, 30), 0.05), $"the whole tool, also what stands out of the plate: {box.Min} .. {box.Max}");
        Assert.True(tool.Material.BaseColor.R > 0.6f && tool.Material.BaseColor.G < 0.3f, "a cut's tool is red");
        Assert.True(!s.State.Bodies.Any(b => b.Key == tool.Key), "it is no body of the design");

        // The tool follows the dialog: a diameter typed, and the see-through cylinder is that wide.
        d.Type("Diameter", "30", leaveBy: "Height");
        box = Tools().Single().Mesh.Bounds();
        Assert.True(Math.Abs(box.Max.X - 15) < 0.05 && Math.Abs(box.Min.Y + 15) < 0.05, $"the tool is Ø30 now: {box.Min} .. {box.Max}");
        Assert.RelNear(plate - Math.PI * 225 * 20, Volume(), 1e-2, "and so is the hole");

        // Hollow with a wall inside it: every wall cuts, and they are shown as one tool.
        f.Diameter = "40 mm"; f.Hollow = true; f.WallThickness = "3 mm"; f.InnerWalls = "4 2";
        dialog.Preview();
        d.Frame();
        Assert.Equal(1, Tools().Count, "the walls are one tool");
        Assert.True(Math.Abs(Tools()[0].Mesh.Bounds().Max.X - 20) < 0.05);
        f.Hollow = false; f.Diameter = "30 mm";
        dialog.Preview();
        d.Frame();

        // Intersect shows its tool too (blue); Join and New Body have the tool in the result and show none.
        d.Pick("Operation", "Intersect");
        Assert.True(Tools().Count == 1 && Tools()[0].Material.BaseColor.B > 0.6f, "Intersect: the tool, blue");
        d.Pick("Operation", "Join");
        Assert.Equal(0, Tools().Count, "Join: none");
        d.Pick("Operation", "Cut");
        Assert.Equal(1, Tools().Count);

        // Drawing it costs the tool's own mesh, made once for a preview and kept: the frames after it reuse it.
        var first = Tools()[0].Mesh;
        Assert.True(ReferenceEquals(first, Tools()[0].Mesh), "the same mesh on the next frame");

        // OK: the dialog is gone, and nothing of the tool remains: not drawn, no body, nothing see-through.
        d.Wb.Dialog.Commit();
        d.Frame(); d.Frame();
        Assert.True(d.Wb.Dialog.Session == null);
        Assert.Equal(0, Tools().Count, "after OK no tool is drawn");
        Assert.Equal(1, s.State.Bodies.Count(b => b.Shape != null), "one body: the plate with its hole");
        Assert.True(s.Doc.Bodies.Values.All(m => m.Visible && m.Opacity == 1), "nothing hidden or see-through left behind");
        Assert.RelNear(plate - Math.PI * 225 * 20, Volume(), 1e-2);

        // Editing the cut again shows its tool again (its state was kept with it); Cancel takes it away.
        var cut = s.Doc.Features.OfType<CylinderFeature>().Single();
        s.BeginFeatureEdit(cut, isNew: false);
        d.Frame(); d.Frame();
        Assert.True(d.Wb.Dialog.Session != null, "the dialog of the cut is open again");
        Assert.Equal(1, Tools().Count, "the cut's tool is shown while it is edited");
        d.Wb.Dialog.Cancel();
        d.Frame(); d.Frame();
        Assert.Equal(0, Tools().Count, "after Cancel no tool is drawn");

        // A new cut cancelled: the plate is as it was and nothing is drawn.
        Assert.True(d.Wb.Call("feature.box", new Dictionary<string, object?> { ["operation"] = "Cut", ["length"] = "10 mm", ["width"] = "10 mm", ["height"] = "40 mm" }, invoke: true));
        d.Frame(); d.Frame();
        Assert.Equal(1, Tools().Count, "a box cutting: its tool");
        d.Wb.Dialog.Cancel();
        d.Frame(); d.Frame();
        Assert.Equal(0, Tools().Count);
        Assert.RelNear(plate - Math.PI * 225 * 20, Volume(), 1e-2, "the cancelled cut left nothing");
    }
}
