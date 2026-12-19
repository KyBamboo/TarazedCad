using TarazedCad.Core.Features;
using TarazedCad.Core.Registry;
using TarazedCad.Core.Session;
using TarazedCad.Mathematics;
using TarazedCad.Testing;
using TarazedCad.UI;
using TarazedCad.UI.Screen;
using TarazedCad.UI.Toolkit;
using TarazedCad.UI.Viewport;

/// <summary>CREATE ▸ Polyhedron in the window: it is on the menu, its dialog opens with a preview, and OK makes the body.</summary>
public static class PolyhedronUiTests
{
    [Test]
    public static void ItIsOnCreateAndItsDialogMakesABody()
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
        Frame(); Frame();

        // On the Design workspace's CREATE group, after Cone.
        var create = wb.ToolbarGroups("Design").Single(g => g.Name == "CREATE").Operators;
        Assert.True(create.Contains("feature.polyhedron"), "CREATE has Polyhedron");
        Assert.Equal(create.IndexOf("feature.cone") + 1, create.IndexOf("feature.polyhedron"));

        // The tool opens its dialog with the usual shape already previewed.
        Assert.True(wb.Call("feature.polyhedron", null, invoke: true));
        Frame(); Frame();
        Assert.True(wb.Dialog.Session != null && session.ActiveEdit != null, "the dialog is open");
        var f = (PolyhedronFeature)wb.Dialog.Session!.Feature;
        Assert.Equal(1, session.State.Bodies.Count, "the preview is a body");
        foreach (var word in new[] { "Faces", "Shape", "Dodecahedron", "Size", "Size Is", "Across Points", "Points", "Sharp", "Face Style", "Sits", "On Face", "Dodecahedron: 12 faces." })
            Assert.True(painter.Said!.Contains(word), $"the dialog says \"{word}\": {string.Join(" | ", painter.Said!.Where(t => t.Length < 40))}");
        // Sharp points: no Point Size row; Flat faces: no Face Depth row. A pentagonal shape has no Stretch.
        Assert.True(!painter.Said!.Contains("Point Size") && !painter.Said.Contains("Face Depth") && !painter.Said.Contains("Stretch"), "rows that do not apply are not shown");

        // A change in the dialog is previewed: ten faces is the trapezohedron, which has a Stretch; rounded points have a size.
        f.Faces = 10; f.Points = PolyhedronPoints.Rounded; f.PointSize = "0.8 mm";
        wb.Dialog.Session.Preview();
        Frame(); Frame();
        Assert.Equal("Trapezohedron", f.Shape);
        Assert.Equal(FeatureHealth.Ok, wb.Dialog.Session.Health, $"preview: {wb.Dialog.Session.Message}");
        foreach (var word in new[] { "Trapezohedron", "Stretch", "Point Size", "Pentagonal Trapezohedron: 10 faces." })
            Assert.True(painter.Said!.Contains(word), $"the dialog says \"{word}\"");
        Assert.True(!painter.Said!.Contains("Face Style"), "rounded points: the faces stay flat, the row is not shown");

        // Too much is said in the dialog itself, with how much fits; the dialog stays open.
        f.PointSize = "40 mm";
        wb.Dialog.Session.Preview();
        Frame(); Frame();
        Assert.Equal(FeatureHealth.Error, wb.Dialog.Session.Health);
        Assert.True((wb.Dialog.Session.Message ?? "").Contains("Point Size can be up to"), $"said: {wb.Dialog.Session.Message}");
        f.PointSize = "0.8 mm";
        wb.Dialog.Session.Preview();
        Frame();

        // Depth is a row only for the two inward choices. Until one is typed it reads as Point Size does, and the
        // note says so; Flat In is previewed with its hollows.
        Assert.True(!painter.Said!.Contains("Depth"), "rounded points: no Depth row");
        f.Faces = 12; f.Shape = "Dodecahedron"; f.Points = PolyhedronPoints.FlatIn; f.PointSize = "1.2 mm";
        wb.Dialog.Session.Preview();
        Frame(); Frame();
        Assert.Equal(FeatureHealth.Ok, wb.Dialog.Session.Health, $"flat in: {wb.Dialog.Session.Message}");
        foreach (var word in new[] { "Flat In", "Point Size", "Depth", "Dodecahedron: 12 faces. Depth is the same as Point Size (1.2 mm) until another is typed: each point pushed in as far as it stood out." })
            Assert.True(painter.Said!.Any(t => t.Contains(word)) || string.Join(" ", painter.Said!).Contains(word), $"the dialog says \"{word}\": {string.Join(" | ", painter.Said!.Where(t => t.Length < 60))}");
        Assert.True(!painter.Said!.Contains("Face Style"), "inward points: the faces stay flat, the row is not shown");
        double mirrored = session.Kernel.MassProperties(session.State.Bodies.Single().Shape!).Volume;
        // A depth typed is previewed, and too deep is said with how much fits.
        f.Depth = "3 mm";
        wb.Dialog.Session.Preview();
        Frame(); Frame();
        Assert.Equal(FeatureHealth.Ok, wb.Dialog.Session.Health, $"flat in, 3 deep: {wb.Dialog.Session.Message}");
        Assert.True(session.Kernel.MassProperties(session.State.Bodies.Single().Shape!).Volume < mirrored - 1, "deeper hollows take more");
        f.Depth = "60 mm";
        wb.Dialog.Session.Preview();
        Frame(); Frame();
        Assert.Equal(FeatureHealth.Error, wb.Dialog.Session.Health);
        Assert.True((wb.Dialog.Session.Message ?? "").Contains("Depth can be up to"), $"said: {wb.Dialog.Session.Message}");
        // Rounded In has the row too; the other choices do not.
        f.Points = PolyhedronPoints.RoundedIn; f.PointSize = "3 mm"; f.Depth = "2 mm";
        wb.Dialog.Session.Preview();
        Frame(); Frame();
        Assert.Equal(FeatureHealth.Ok, wb.Dialog.Session.Health, $"rounded in, 2 deep: {wb.Dialog.Session.Message}");
        Assert.True(painter.Said!.Contains("Depth"), "rounded in: a Depth row");
        f.Points = PolyhedronPoints.Tumbled; f.PointSize = "0.8 mm";
        wb.Dialog.Session.Preview();
        Frame(); Frame();
        Assert.True(!painter.Said!.Contains("Depth"), "tumbled: no Depth row");
        f.Faces = 10; f.Shape = "Trapezohedron"; f.Points = PolyhedronPoints.Rounded;
        wb.Dialog.Session.Preview();
        Frame();

        // OK: one feature, one body.
        wb.Dialog.Commit();
        Frame();
        Assert.True(wb.Dialog.Session == null && session.ActiveEdit == null, "the dialog closed");
        Assert.Equal(1, session.Doc.Features.OfType<PolyhedronFeature>().Count());
        Assert.Equal(1, session.State.Bodies.Count);
        Assert.Equal(FeatureHealth.Ok, session.Doc.Features.Last().Health);
    }
}
