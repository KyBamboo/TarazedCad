using TarazedCad.Core.Data;
using TarazedCad.Core.Features;
using TarazedCad.Core.Ops;
using TarazedCad.Core.Session;
using TarazedCad.Geometry;
using TarazedCad.Mathematics;
using TarazedCad.Testing;
using TarazedCad.UI;
using TarazedCad.UI.Editors;
using TarazedCad.UI.Screen;
using TarazedCad.UI.Toolkit;
using TarazedCad.UI.Viewport;

/// <summary>
/// MODIFY ▸ Move/Copy in the window: the dialog opens small and one button opens the numbers; an Align row is added
/// and filled by two picks in the view; the origin is moved while the bodies stay still; the handles show only what
/// the rows leave free. And the three small things: Convert to Component and Export Flat Pattern by right-click, and
/// the view a sketch is drawn in.
/// </summary>
public static class MoveUiTests
{
    /// <summary>A plate (100 × 60 × 5, top at z = 5) and a bracket standing on end far off (x = 200..203, y = 90..110, z = 30..70).</summary>
    private static (string Plate, string Bracket) PlateAndBracket(DialogDriver d)
    {
        var s = d.Session;
        Assert.Equal(OpStatus.Finished, s.Call("feature.box", new Dictionary<string, object?> { ["length"] = "100 mm", ["width"] = "60 mm", ["height"] = "5 mm" }));
        Assert.Equal(OpStatus.Finished, s.Call("feature.box", new Dictionary<string, object?> { ["x"] = "200 mm", ["y"] = "100 mm", ["z"] = "50 mm", ["axis"] = "X", ["length"] = "20 mm", ["width"] = "40 mm", ["height"] = "3 mm" }));
        d.Frame(); d.Frame();
        return (s.State.Bodies[0].Key, s.State.Bodies[1].Key);
    }

    private static MoveFeature OpenMove(DialogDriver d, string body)
    {
        d.Session.Selection.Set(new SelItem(SelKind.Body, body));
        Assert.True(d.Wb.Call("feature.move", null, invoke: true));
        d.Frame(); d.Frame();
        Assert.True(d.Wb.Dialog.Session != null, "the Move dialog is open");
        return (MoveFeature)d.Wb.Dialog.Session!.Feature;
    }

    /// <summary>The view brought to look at a point from 300 mm, so that the handles there are in the middle of the view, clear of the dialog.</summary>
    private static void LookAt(DialogDriver d, Vec3d p)
    {
        var cam = d.View.Camera;
        cam.StopAnimation(); cam.Target = p; cam.Distance = 300;
        d.Frame(); d.Frame();
    }

    private static void Click(DialogDriver d, Rect r) => d.ClickAt(r.X + r.W / 2, r.Y + r.H / 2);

    private static ShapeMesh Mesh(DialogDriver d, string key) => d.Session.State.Body(key)!.Mesh(d.Session.Kernel, d.Session.Evaluator.Tessellation);
    private static Box3d Box(DialogDriver d, string key) => Mesh(d, key).Bounds();

    /// <summary>A flat face of a body as it is shown now, as the view would hand it over: the one facing <paramref name="n"/>.</summary>
    private static SelItem FaceItem(DialogDriver d, string key, Vec3d n)
    {
        var mesh = Mesh(d, key);
        int i = Enumerable.Range(0, mesh.Faces.Count).First(f => mesh.Faces[f].Kind == SurfaceKind.Plane && Vec3d.Dot(mesh.FaceNormal(f), n) > 0.999);
        return new SelItem(SelKind.Face, key, i, TopoRef.Face(mesh, i));
    }

    /// <summary>The straight edge of a body, as shown now, whose middle is nearest a point.</summary>
    private static SelItem EdgeItem(DialogDriver d, string key, Vec3d near)
    {
        var mesh = Mesh(d, key);
        int i = Enumerable.Range(0, mesh.Edges.Count).Where(e => mesh.Edges[e].Kind == CurveKind.Line).OrderBy(e => Vec3d.Distance(mesh.Edges[e].Midpoint(), near)).First();
        return new SelItem(SelKind.Edge, key, i, TopoRef.Edge(mesh, i));
    }

    [Test]
    public static void TheDialogOpensSmallAndOneButtonOpensTheNumbers()
    {
        using var d = new DialogDriver();
        MoveRows.ValuesOpen = false;
        try
        {
            var (_, bracket) = PlateAndBracket(d);
            var f = OpenMove(d, bracket);
            Assert.Equal(MoveType.FreeMove, f.Type);
            foreach (var word in new[] { "Bodies", "Create Copy", "Values", "Origin", "Add", "Align: nothing lined up" })
                Assert.True(d.Says(word), $"the small dialog says \"{word}\": {string.Join(" | ", d.Painter.Said!.Where(t => t.Length < 40))}");
            foreach (var word in new[] { "Move Type", "X Distance", "Y Distance", "Z Distance", "X Angle", "Y Angle", "Z Angle", "Rotation Axis" })
                Assert.True(!d.Says(word), $"closed: no \"{word}\"");
            float small = d.Wb.Dialog.Rect.H;
            Assert.True(small < 240, $"it is small: {small}");

            // The one button opens the six numbers, and stays open.
            Click(d, MoveRows.Drawn["values"]);
            d.Park();
            Assert.True(MoveRows.ValuesOpen);
            foreach (var word in new[] { "X Distance", "Y Distance", "Z Distance", "X Angle", "Y Angle", "Z Angle" })
                Assert.True(d.Says(word), $"open: \"{word}\"");
            Assert.True(!d.Says("Move Type"), "there is no Move Type to choose");
            Assert.True(d.Wb.Dialog.Rect.H > small + 6 * 24, "the dialog grew by the six rows");
            // A number typed there moves the body.
            double before = Box(d, bracket).Min.X;
            d.Type("X Distance", "12", "Y Distance");
            Assert.Near(before + 12, Box(d, bracket).Min.X, 1e-6, "12 typed into X Distance");
            // Dragging updates the numbers whether shown or not: closed, a dragged arrow still writes X.
            Click(d, MoveRows.Drawn["values"]);
            d.Park();
            Assert.True(!MoveRows.ValuesOpen && !d.Says("X Distance"), "closed again");
            Assert.Near(12, f.Dx.Value, 1e-9);
            LookAt(d, Box(d, bracket).Center);
            var arrow = d.View.MoveHandles.First(h => h.Part == "AxisX");
            var along = arrow.At - d.View.MoveHandles.First(h => h.Part == "Centre").At;
            d.Frame(() => { d.Ui.In.Mouse = arrow.At; });
            d.Frame(() => { d.Ui.In.Pressed[0] = true; d.Ui.In.Down[0] = true; });
            for (int k = 1; k <= 5; k++) d.Frame(() => { d.Ui.In.Down[0] = true; d.Ui.In.Mouse = arrow.At + along * (0.1f * k); });
            d.Frame(() => { d.Ui.In.Down[0] = false; d.Ui.In.Released[0] = true; });
            d.Frame(); d.Park();
            Assert.True(f.Dx.Value > 12.5 && Math.Abs(f.Dy.Value) < 1e-9, $"the X arrow dragged with the numbers hidden still wrote X Distance: {f.Dx.Text}");
            d.Wb.Dialog.Cancel();
            d.Frame();
            // Opened once in the session, it is open in the next Move.
            MoveRows.ValuesOpen = true;
            OpenMove(d, bracket);
            Assert.True(d.Says("X Distance"), "the next Move opens with the numbers shown");
            d.Wb.Dialog.Cancel();
        }
        finally { MoveRows.ValuesOpen = false; }
    }

    [Test]
    public static void AnOlderRotateMoveShowsItsAxisAndAngle()
    {
        using var d = new DialogDriver();
        var (_, bracket) = PlateAndBracket(d);
        Assert.Equal(OpStatus.Finished, d.Session.Call("feature.move", new Dictionary<string, object?> { ["bodies"] = new List<string> { bracket }, ["type"] = "Rotate", ["axis"] = "Z", ["angle"] = "30 deg" }));
        var f = d.Session.Doc.Features.OfType<MoveFeature>().Single();
        Assert.True(d.Wb.Call("timeline.edit_feature", new() { ["feature"] = f.Id }, invoke: true));
        d.Frame(); d.Frame();
        foreach (var word in new[] { "Rotation Axis", "Angle", "X Distance", "Create Copy" })
            Assert.True(d.Says(word), $"an older Rotate shows \"{word}\"");
        foreach (var word in new[] { "X Angle", "Move Type", "Align: nothing lined up" })
            Assert.True(!d.Says(word), $"and no \"{word}\"");
        Assert.Equal(0, MoveRows.Drawn.Count, "none of the free move's rows: no Values, no Origin, no Align list");
        Assert.True(d.AllSaid.Contains("An older move"), "its note says what it is");
        d.Wb.Dialog.Cancel();
    }

    [Test]
    public static void ARowIsAddedByTwoPicks()
    {
        using var d = new DialogDriver();
        var (plate, bracket) = PlateAndBracket(d);
        var f = OpenMove(d, bracket);
        var session = d.Wb.Dialog.Session!;
        // Add opens a list of the three kinds; Face to Face is taken.
        Click(d, MoveRows.Drawn["add"]);
        Assert.True(d.Ui.HasPopups, "Add opens its list");
        foreach (var word in new[] { "Face to Face", "Hole to Hole (axis to axis)", "Point to Point" }) Assert.True(d.Says(word), $"the list offers \"{word}\"");
        var entry = d.At("Face to Face");
        d.ClickAt(entry.X + 8, entry.Y + 5);
        d.Frame(); d.Park();
        Assert.Equal(1, f.AlignRows.Count);
        Assert.True(MoveRows.Waiting == (0, 0) && d.Wb.RowPick != null, "the row's first pick is waiting for a click in the view");
        Assert.True(d.Wb.PickFilter is { } pf && pf.Contains(SelKind.Face) && pf.Contains(SelKind.Edge), "the view picks faces and edges");
        Assert.True(d.Says("Click moving body"), "the waiting box says what to click: " + string.Join(" | ", d.Painter.Said!.Where(t => t.Length < 40)));

        // A click on the plate (it stays) does not suit the first pick: a word under the row, nothing taken.
        d.Wb.RowPick!(FaceItem(d, plate, Vec3d.UnitZ), _ => 0);
        d.Frame(); d.Park();
        Assert.True(f.AlignRows[0].Moving == null && d.AllSaid.Contains("Pick on the body being moved."), "the wrong body is refused in the row");
        // The bracket's underside (it faces −X): taken, and the second pick waits.
        d.Wb.RowPick!(FaceItem(d, bracket, -Vec3d.UnitX), _ => 0);
        d.Frame(); d.Park();
        Assert.True(f.AlignRows[0].Moving is { Topo: not null } && MoveRows.Waiting == (0, 1), "first pick taken, second waiting");
        Assert.True(d.Says("Click what stays"));
        // The bracket again for the second pick: refused; the plate's top: taken.
        d.Wb.RowPick!(FaceItem(d, bracket, Vec3d.UnitX), _ => 0);
        d.Frame(); d.Park();
        Assert.True(f.AlignRows[0].Fixed == null && d.AllSaid.Contains("Pick on a body that stays."), "a pick on the moving body is refused for the second");
        d.Wb.RowPick!(FaceItem(d, plate, Vec3d.UnitZ), _ => 0);
        d.Frame(); d.Park();
        Assert.True(f.AlignRows[0].Fixed != null && MoveRows.Waiting == null && d.Wb.RowPick == null, "both picked: nothing waits");
        Assert.Equal(FeatureHealth.Ok, session.Health, session.Message ?? "");
        Assert.True(f.Solved!.States[0].Met, "the row holds");
        Assert.Near(5, Box(d, bracket).Min.Z, 1e-6, "the bracket lies on the plate's top");
        Assert.Near(8, Box(d, bracket).Max.Z, 1e-6);
        Assert.True(d.Says("Moves: flat face") && d.Says("Stays: flat face"), "the boxes say what was picked");

        // Flip: flush, the bracket under the level of the top. A gap of 2: its face 2 mm above it.
        Click(d, MoveRows.Drawn["flip0"]);
        d.Park();
        Assert.True(f.AlignRows[0].Flip);
        Assert.Near(5, Box(d, bracket).Max.Z, 1e-6, "flush: the face level with the top, the bracket below");
        f.AlignRows[0].Offset = 2; session.Preview();
        d.Frame();
        Assert.Near(7, Box(d, bracket).Max.Z, 1e-6, "a gap of 2");
        f.AlignRows[0].Offset = 0; f.AlignRows[0].Flip = false; session.Preview();
        d.Frame();

        // A second row, picked on the bracket WHERE IT IS SHOWN (moved): the pick is kept on the body as it was before the move.
        MoveRows.Add(d.Wb, session, f, AlignKind.PointToPoint);
        d.Frame();
        var shown = Mesh(d, bracket);
        var edge = EdgeItem(d, bracket, Box(d, bracket).Center);
        var end = shown.Edges[edge.Index].Points[0];
        d.Wb.RowPick!(edge, p => Vec3d.Distance(p, end));
        d.Frame(); d.Park();
        var kept = f.AlignRows[1].Moving!;
        Assert.True(kept.At != AlignAt.Middle, "the click was at an end of the edge: a corner");
        var before = d.Session.InputState.Body(bracket)!.Mesh(d.Session.Kernel, d.Session.Evaluator.Tessellation);
        Assert.True(before.Edges.Any(e => Vec3d.Distance(e.Midpoint(), kept.Topo!.Value.Hint) < 1e-6), "the pick names an edge of the bracket where it was before the move");
        Assert.Near(200, kept.Topo!.Value.Hint.X, 3.01, "(which was out at x = 200..203)");
        // The cross takes a row out.
        Click(d, MoveRows.Drawn["del1"]);
        d.Park();
        Assert.Equal(1, f.AlignRows.Count);
        d.Wb.Dialog.Cancel();
        d.Frame();
        Assert.True(d.Wb.RowPick == null && MoveRows.Waiting == null, "closing the dialog ends any waiting pick");
    }

    [Test]
    public static void TheOriginIsMovedAndTheBodiesStayStill()
    {
        using var d = new DialogDriver();
        var (_, bracket) = PlateAndBracket(d);
        var f = OpenMove(d, bracket);
        var session = d.Wb.Dialog.Session!;
        f.Rz = "30 deg"; f.Dx = "10 mm";
        session.Preview();
        d.Frame(); d.Frame();
        var still = Box(d, bracket);
        // Origin down: the next click on a corner puts the origin there.
        Click(d, MoveRows.Drawn["origin"]);
        d.Park();
        Assert.True(MoveRows.OriginMode && d.Wb.RowPick != null, "Origin is down and the view's clicks are its");
        var shown = Mesh(d, bracket);
        var edge = EdgeItem(d, bracket, still.Center + new Vec3d(0, 0, 100));
        var corner = shown.Edges[edge.Index].Points[^1];
        d.Wb.RowPick!(edge, p => Vec3d.Distance(p, corner));
        d.Frame(); d.Park();
        Assert.True(f.OriginSet && f.Pivot != null, "the origin was put somewhere");
        Assert.True(!MoveRows.OriginMode && d.Wb.RowPick == null, "one click and it is done");
        Assert.True(f.Solved!.Transform.TransformPoint(f.Pivot!.Value).ApproxEquals(corner, 1e-6), $"the handles are on the clicked corner: {f.Solved.Transform.TransformPoint(f.Pivot.Value)} vs {corner}");
        var after = Box(d, bracket);
        Assert.True(after.Min.ApproxEquals(still.Min, 1e-6) && after.Max.ApproxEquals(still.Max, 1e-6), "the bodies did not move");
        // Turning now turns about that corner: the corner itself stays where it is.
        f.Rz = "75 deg";
        session.Preview();
        d.Frame();
        Assert.True(f.Solved!.Transform.TransformPoint(f.Pivot!.Value).ApproxEquals(corner, 1e-6), "a turn leaves the origin where it is");
        // Dragging the origin by a handle: the bodies stay still again.
        Click(d, MoveRows.Drawn["origin"]);
        d.Park();
        still = Box(d, bracket);
        LookAt(d, corner);
        var handles = d.View.MoveHandles;
        Assert.True(handles.Count(h => h.Part.StartsWith("Axis")) == 3 && !handles.Any(h => h.Part.StartsWith("Rot")), "moving the origin: three arrows and no rings");
        var arrow = handles.First(h => h.Part == "AxisZ");
        var was = f.Pivot!.Value;
        d.Frame(() => { d.Ui.In.Mouse = arrow.At; });
        d.Frame(() => { d.Ui.In.Pressed[0] = true; d.Ui.In.Down[0] = true; });
        for (int k = 1; k <= 6; k++) d.Frame(() => { d.Ui.In.Down[0] = true; d.Ui.In.Mouse = arrow.At + new Vec2f(0, -8 * k); });
        d.Frame(() => { d.Ui.In.Down[0] = false; d.Ui.In.Released[0] = true; });
        d.Frame(); d.Park();
        Assert.True(Vec3d.Distance(was, f.Pivot!.Value) > 1, $"the origin was dragged: {was} to {f.Pivot.Value}");
        after = Box(d, bracket);
        Assert.True(after.Min.ApproxEquals(still.Min, 1e-6) && after.Max.ApproxEquals(still.Max, 1e-6), "dragging the origin moves no body");
        // Back to the centre of the bodies, bodies still.
        Click(d, MoveRows.Drawn["reset"]);
        d.Park();
        Assert.True(!f.OriginSet, "the origin is the bodies' centre again");
        after = Box(d, bracket);
        Assert.True(after.Min.ApproxEquals(still.Min, 1e-6) && after.Max.ApproxEquals(still.Max, 1e-6), "and still nothing moved");
        d.Wb.Dialog.Cancel();
    }

    [Test]
    public static void TheHandlesShowOnlyWhatTheRowsLeave()
    {
        using var d = new DialogDriver();
        var (plate, bracket) = PlateAndBracket(d);
        var f = OpenMove(d, bracket);
        var session = d.Wb.Dialog.Session!;
        LookAt(d, Box(d, bracket).Center);
        var all = d.View.MoveHandles;
        Assert.True(all.Count(h => h.Part.StartsWith("Axis")) == 3 && all.Count(h => h.Part.StartsWith("Rot")) >= 2 && all.Any(h => h.Part == "Centre"), "free: three arrows, the rings, the dot: " + string.Join(",", all.Select(h => h.Part)));
        // Face to face on the plate's top: two slides in the plane and the turn about its normal are left.
        MoveRows.Add(d.Wb, session, f, AlignKind.FaceToFace);
        d.Wb.RowPick!(FaceItem(d, bracket, -Vec3d.UnitX), _ => 0);
        d.Wb.RowPick!(FaceItem(d, plate, Vec3d.UnitZ), _ => 0);
        d.Frame(); d.Frame(); d.Park();
        LookAt(d, Box(d, bracket).Center);
        var left = d.View.MoveHandles;
        var arrows = left.Where(h => h.Part.StartsWith("Axis")).ToList();
        Assert.Equal(2, arrows.Count, "two arrows: " + string.Join(",", left.Select(h => h.Part)));
        Assert.True(arrows.All(a => Math.Abs(a.Along[0].Z) < 1e-9), "both in the plate's top");
        var rings = left.Where(h => h.Part.StartsWith("Rot")).ToList();
        Assert.True(rings.Count <= 1 && rings.All(r => Math.Abs(Math.Abs(r.Along[0].Z) - 1) < 1e-9), "one ring at most (seen edge-on it is not drawn), about the normal");
        // Dragging an arrow slides the bracket on the plate: it stays on the top.
        var arrow = arrows[0];
        var start = Box(d, bracket);
        d.Frame(() => { d.Ui.In.Mouse = arrow.At; });
        d.Frame(() => { d.Ui.In.Pressed[0] = true; d.Ui.In.Down[0] = true; });
        var tip = arrow.At + (arrow.At - d.View.MoveHandles.First(h => h.Part == "Centre").At) * 0.5f;
        for (int k = 1; k <= 5; k++) d.Frame(() => { d.Ui.In.Down[0] = true; d.Ui.In.Mouse = arrow.At + (tip - arrow.At) * (k / 5f); });
        d.Frame(() => { d.Ui.In.Down[0] = false; d.Ui.In.Released[0] = true; });
        d.Frame(); d.Park();
        var end = Box(d, bracket);
        Assert.True(Vec3d.Distance(start.Center, end.Center) > 1, "the bracket slid");
        Assert.Near(5, end.Min.Z, 1e-6, "and is still on the plate's top");
        Assert.Near(start.Center.Z, end.Center.Z, 1e-6);
        d.Wb.Dialog.Cancel();
    }

    [Test]
    public static void RightClickConvertsBodiesToAComponentAndExportsAFlatPattern()
    {
        using var d = new DialogDriver();
        var (plate, bracket) = PlateAndBracket(d);
        // In the view: one body picked.
        d.Session.Selection.Set(new SelItem(SelKind.Body, bracket));
        var menu = d.View.ContextMenu().ToList();
        Assert.True(menu.Any(m => m.Label == "Convert to Component"), "the view's right-click: " + string.Join(" | ", menu.Select(m => m.Label)));
        Assert.True(menu.FindIndex(m => m.Label == "Convert to Component") == menu.FindIndex(m => m.Label == "Move/Copy") + 1, "right under Move/Copy");
        Assert.True(!menu.Any(m => m.Label.StartsWith("Export Flat Pattern")), "an ordinary body has no flat pattern to export");
        // Several picked: one component of them all, and the item says so.
        d.Session.Selection.Set(new SelItem(SelKind.Body, plate), new SelItem(SelKind.Body, bracket));
        menu = d.View.ContextMenu().ToList();
        Assert.True(menu.Any(m => m.Label == "Convert 2 Bodies to One Component"), string.Join(" | ", menu.Select(m => m.Label)));
        // In the Browser: the right-clicked body's own menu has it too.
        var browser = (BrowserEditor)d.Wb.EditorOf(SpaceType.Browser);
        d.Session.Selection.Clear();
        var one = browser.BodyMenu(d.Session.State.Body(bracket)!).First(m => m.Label == "Convert to Component");
        int before = d.Session.Doc.Components.Count;
        one.OnClick!();
        d.Frame();
        Assert.Equal(before + 1, d.Session.Doc.Components.Count, "a component was made");
        Assert.True(d.Session.State.Body(bracket)!.ComponentId == d.Session.Doc.Components[^1].Id, "and the body is in it");
        Assert.True(d.Session.State.Body(plate)!.ComponentId != d.Session.Doc.Components[^1].Id, "the other body is not");
        // A Flat Pattern's own right-click has the export, by name.
        var flat = new SheetFlatPatternFeature { Id = "flat1", Name = "Flat Pattern1" };
        var items = d.Wb.FeatureContextMenu(flat);
        Assert.True(items.Any(m => m.Label == "Export Flat Pattern (DXF)…") && items.Any(m => m.Label == "Flat Pattern Report"), string.Join(" | ", items.Select(m => m.Label)));
        Assert.True(!d.Wb.FeatureContextMenu(d.Session.Doc.Features[0]).Any(m => m.Label.StartsWith("Export Flat Pattern")), "other features do not");
        // And SHEET METAL's menu has it (it had: File > Export is not the only place).
        Assert.True(TarazedCad.Core.Registry.UiRegistry.Menu("sheetmetal").Any(m => m.OperatorId == "export.flat_pattern"), "SHEET METAL > Export Flat Pattern (DXF)");
    }

    private static bool SameRotation(Quatd a, Quatd b) =>
        new[] { Vec3d.UnitX, Vec3d.UnitY, Vec3d.UnitZ }.All(v => a.Rotate(v).ApproxEquals(b.Rotate(v), 1e-6));

    /// <summary>A turn of the view taken to its end (the window with no screen does not run the camera's clock).</summary>
    private static void Settle(DialogDriver d) { d.Frame(); d.View.Camera.Finish(); d.Frame(); }

    [Test]
    public static void ASketchIsDrawnFlatAndLeftAtAnAngle()
    {
        using var d = new DialogDriver();
        PlateAndBracket(d);
        var cam = d.View.Camera;
        Assert.True(d.Wb.Prefs.SketchFlatView, "on unless switched off");
        Assert.True(!cam.Orthographic, "perspective to begin with");
        // Into a sketch on XY: no perspective.
        Assert.True(d.Wb.Call("sketch.create", new() { ["plane"] = "XY" }));
        Settle(d);
        Assert.True(d.Session.ActiveSketchId != null && cam.Orthographic, "while sketching the view is parallel");
        Assert.True(cam.Rotation.Rotate(Vec3d.UnitZ).ApproxEquals(Vec3d.UnitZ, 1e-6), "and straight on to the sketch");
        Assert.True(d.Wb.Call("sketch.rectangle", new() { ["x1"] = 0.0, ["y1"] = 0.0, ["x2"] = 10.0, ["y2"] = 10.0 }));
        Assert.True(d.Wb.Call("sketch.finish"));
        Settle(d);
        Assert.True(!cam.Orthographic, "after Finish: perspective again");
        Assert.True(SameRotation(cam.Rotation, ViewCamera.IsoRotation()), "and turned to the home angle (the sketch faced up)");
        // A sketch on a standing plane is left looking from its own side, off to one side and from above.
        Assert.True(d.Wb.Call("sketch.create", new() { ["plane"] = "XZ" }));
        Settle(d);
        Assert.True(cam.Orthographic);
        var frame = d.Session.State.Sketches[d.Session.ActiveSketchId!].Frame;
        var id = d.Session.ActiveSketchId!;
        // Left by deleting it (a cancel): the same.
        Assert.True(d.Wb.Call("timeline.delete_feature", new() { ["feature"] = id }));
        Settle(d);
        Assert.True(d.Session.ActiveSketchId == null && !cam.Orthographic, "leaving by Cancel puts perspective back too");
        var eye = cam.Rotation.Rotate(Vec3d.UnitZ); // the view looks along −Z of the camera: its Z points at the eye
        Assert.True(SameRotation(cam.Rotation, View3DEditor.AngledRotation(frame)), $"turned to the angled view from the sketch's side: eye {eye}, asked {View3DEditor.AngledRotation(frame).Rotate(Vec3d.UnitZ)}, sketch faces {frame.ZDir}");
        Assert.True(Vec3d.Dot(eye, frame.ZDir) > 0.3 && eye.Z > 0.3, $"from the side the sketch faces, and from above: {eye}");
        // Perspective already off: it is left off afterwards.
        cam.Orthographic = true;
        Assert.True(d.Wb.Call("sketch.create", new() { ["plane"] = "XY" }));
        d.Frame();
        Assert.True(d.Wb.Call("sketch.finish"));
        Settle(d);
        Assert.True(cam.Orthographic, "a view that was parallel before the sketch is parallel after it");
        // With the preference off the view only turns to face the sketch, as it used to.
        cam.Orthographic = false;
        d.Wb.Prefs.SketchFlatView = false;
        try
        {
            Assert.True(d.Wb.Call("sketch.create", new() { ["plane"] = "XY" }));
            Settle(d);
            Assert.True(!cam.Orthographic, "preference off: perspective stays while sketching");
            var facing = cam.Rotation;
            Assert.True(d.Wb.Call("sketch.finish"));
            Settle(d);
            Assert.True(SameRotation(cam.Rotation, facing), "and Finish leaves the view where it was");
        }
        finally { d.Wb.Prefs.SketchFlatView = true; }
    }
}
