using TarazedCad.Core.Data;
using TarazedCad.Core.RenderBridge;
using TarazedCad.Core.Session;
using TarazedCad.Mathematics;
using TarazedCad.Testing;
using TarazedCad.UI;
using TarazedCad.UI.Editors;
using TarazedCad.UI.Screen;
using TarazedCad.UI.Toolkit;
using TarazedCad.UI.Viewport;

/// <summary>The Appearance section in the window with faces selected: it says which faces a click will paint,
/// a click paints those and nothing else, and the button beside a paint takes it off again.</summary>
public static class FaceAppearanceUiTests
{
    [Test]
    public static void WithAFaceSelectedTheSectionPaintsOnlyThatFaceAndItsButtonTakesThePaintOff()
    {
        var painter = new AddonWorkspaceTests.NoPainter { Said = new List<string>() };
        var ui = new Ui(painter, Theme.Light);
        using var session = new CadSession(KernelFactory.CreateMeshKernel());
        var view = new View3DEditor(null, new RoutePipeDialogTests.NoGpu());
        var wb = new Workbench(session, ui, new AddonWorkspaceTests.NoPlatform(), view);
        // A tall window, so that the whole section is on the screen without scrolling.
        var screen = new Rect(0, 0, 1440, 1800);
        void Frame(Action? input = null)
        {
            painter.Said!.Clear();
            ui.In.BeginFrame(); ui.In.Time += 0.016;
            input?.Invoke();
            ui.BeginFrame(); wb.Frame(screen); ui.EndFrame();
        }
        void Click(string what)
        {
            Assert.True(AppearanceUi.Drawn.TryGetValue(what, out var r), $"\"{what}\" is drawn: {string.Join(", ", AppearanceUi.Drawn.Keys.Take(30))}");
            Frame(() => ui.In.Mouse = new Vec2f(r.CenterX, r.CenterY));
            Frame(() => { ui.In.Pressed[0] = true; ui.In.Down[0] = true; });
            Frame(() => { ui.In.Down[0] = false; ui.In.Released[0] = true; });
            Frame(); Frame();
        }
        bool Says(string text) => painter.Said!.Contains(text);
        Frame(); Frame();

        // A box, its top face selected, and the Appearance section asked for (the A key does this).
        Assert.True(wb.Call("feature.box", new() { ["length"] = "40 mm", ["width"] = "30 mm", ["height"] = "20 mm" }));
        var body = session.State.Bodies.Single();
        Assert.True(wb.Call("select.faces", new() { ["body"] = body.Key, ["normal"] = "+Z" }));
        var top = session.Selection.OfKind(SelKind.Face).Single();
        wb.ShowAppearance();
        Frame(); Frame(); Frame();

        // It says what a click will paint, and offers the two helpers that grow a selection of faces.
        Assert.True(Says("1 face of Body1"), $"the section says which faces: {string.Join(" | ", painter.Said!.Where(t => t.Length < 40))}");
        Assert.True(Says("Smooth Run") && Says("Similar Faces"), "the two selection buttons are there with a face selected");
        Assert.True(Says("Colour") && Says("Material"), "colours and materials are both offered");
        Assert.True(!painter.Said!.Any(t => t.StartsWith("Painted faces of")), "nothing is painted yet, so there is no list");

        // A click on the sheet's orange paints that face and only that face: the body keeps its own look.
        Click("col:#FAA84D");
        var meta = session.Doc.Bodies[body.Key];
        Assert.Equal(1, meta.FacePaint?.Count ?? 0, "one face is painted");
        Assert.True(meta.Material == null && meta.Color == null, "the body itself was not painted");
        var mesh = session.State.Body(body.Key)!.Mesh(session.Kernel, session.Evaluator.Tessellation);
        var painted = FaceAppearance.For(session.Doc, session.State.Body(body.Key)!, mesh)!;
        Assert.Equal(1, painted.FaceGroup.Count, "one face of the mesh carries the paint");
        Assert.Equal(top.Index, painted.FaceGroup.Keys.Single(), "and it is the selected face");

        // The section now lists the paint with how many faces it is on, and a button beside it.
        Frame(); Frame();
        Assert.True(Says("Painted faces of Body1"), $"the list of painted faces: {string.Join(" | ", painter.Said!.Where(t => t.Length < 40))}");
        Assert.True(AppearanceUi.Drawn.ContainsKey($"unpaint:{body.Key}:#FAA84D"), $"the paint has its button: {string.Join(", ", AppearanceUi.Drawn.Keys.Where(k => k.StartsWith("unpaint")))}");

        // A material on the same face replaces the colour (one paint a face); the list follows.
        Click("mat:Brass - Polished");
        meta = session.Doc.Bodies[body.Key];
        Assert.Equal(1, meta.FacePaint!.Count, "still one painted face");
        Assert.Equal("Brass - Polished", meta.FacePaint[0].Material);
        Assert.True(meta.Material == null, "the body itself still was not painted");
        Frame(); Frame();
        Assert.True(AppearanceUi.Drawn.ContainsKey($"unpaint:{body.Key}:Brass - Polished") && !AppearanceUi.Drawn.ContainsKey($"unpaint:{body.Key}:#FAA84D"), "the list shows the new paint only");

        // The button takes the paint off, and the list goes with it. Undo brings the paint back.
        Click($"unpaint:{body.Key}:Brass - Polished");
        Assert.Equal(0, session.Doc.Bodies[body.Key].FacePaint?.Count ?? 0, "the paint is off");
        Frame(); Frame();
        Assert.True(!painter.Said!.Any(t => t.StartsWith("Painted faces of")), "the list is gone with the last paint");
        Assert.True(wb.Call("ed.undo"));
        Assert.Equal(1, session.Doc.Bodies[body.Key].FacePaint?.Count ?? 0, "undo brings the paint back");

        // With the body selected instead, the section names the body and a click paints the whole body: the face keeps its own paint over it.
        session.Selection.Set(new SelItem(SelKind.Body, body.Key));
        wb.ShowAppearance();
        Frame(); Frame(); Frame();
        Assert.True(Says("Body1") && !Says("1 face of Body1"), "with the body selected it names the body");
        Assert.True(!AppearanceUi.Drawn.ContainsKey("smooth"), "the face helpers are not offered for a body");
        Click("col:#9EBDE6");
        meta = session.Doc.Bodies[body.Key];
        Assert.True(meta.Color != null && meta.Material == null, "the body took the plain colour");
        Assert.Equal(1, meta.FacePaint?.Count ?? 0, "and its painted face kept its own paint");
        Frame(); Frame();
        Assert.True(Says("Painted faces of Body1"), "the body's painted faces are listed with the body selected too");
    }
}
