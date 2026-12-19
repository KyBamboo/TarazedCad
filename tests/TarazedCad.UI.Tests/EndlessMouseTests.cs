using TarazedCad.Mathematics;
using TarazedCad.Testing;
using TarazedCad.UI.Toolkit;
using TarazedCad.UI.Viewport;

/// <summary>
/// The endless mouse: while a number is dragged up or down, or the ViewCube is turned, the cursor is hidden and held
/// in place so the drag does not stop at the edge of the screen. The window then reports only how far the mouse
/// travelled; its position no longer changes. So these drags must go by the travel alone, and must ask for the
/// endless mouse while they last and not a frame longer.
///
/// The toolkit is run here with a painter that draws nothing, and the mouse is given as the window gives it once
/// the cursor is held: the position standing still, the travel in MouseDelta.
/// </summary>
public static class EndlessMouseTests
{
    private sealed class NoPainter : IPainter
    {
        public float Scale => 1;
        public void FillRect(Rect r, Col c) { }
        public void FillRoundRect(Rect r, float radius, Col c, Corners corners = Corners.All) { }
        public void StrokeRoundRect(Rect r, float radius, float thickness, Col c, Corners corners = Corners.All) { }
        public void GradientRect(Rect r, Col top, Col bottom) { }
        public void Shadow(Rect r, float radius, float blur, Col c) { }
        public void Line(Vec2f a, Vec2f b, float thickness, Col c) { }
        public void Polyline(ReadOnlySpan<Vec2f> points, float thickness, Col c, bool closed = false) { }
        public void FillCircle(Vec2f center, float radius, Col c) { }
        public void StrokeCircle(Vec2f center, float radius, float thickness, Col c) { }
        public void Arc(Vec2f center, float radius, float a0, float a1, float thickness, Col c) { }
        public void FillTriangle(Vec2f a, Vec2f b, Vec2f c, Col col) { }
        public void FillPolygon(ReadOnlySpan<Vec2f> points, Col c) { }
        public void Text(string text, float x, float y, Col c, FontSize size = FontSize.Normal, bool mono = false) { }
        public Vec2f MeasureText(string text, FontSize size = FontSize.Normal, bool mono = false) => new(7 * text.Length, 14);
        public void TextWarped(string text, FontSize size, Func<Vec2f, Vec2f> map, Col c) { }
        public float LineHeight(FontSize size = FontSize.Normal, bool mono = false) => 14;
        public void Image(int texture, Rect r, float u0, float v0, float u1, float v1, Col tint) { }
        public int UpdateTexture(int texture, byte[] rgba, int width, int height) => 1;
        public void DeleteTexture(int texture) { }
        public void PushClip(Rect r) { }
        public void PopClip() { }
        public Rect CurrentClip => new(0, 0, 2000, 2000);
    }

    /// <summary>
    /// A number field 100 px from the left edge of a 300 px wide "screen", dragged left by 2000 px of travel: far
    /// past the edge. One step of 1 for every 4 px, so the value falls by 500. The cursor is asked to be held from
    /// the moment the press becomes a drag (more than 3 px) until the button is let go, and a plain click is not a
    /// drag: it opens the field for typing and never asks.
    /// </summary>
    [Test]
    public static void ANumberIsDraggedPastTheEdgeOfTheScreen()
    {
        var ui = new Ui(new NoPainter(), Theme.Light);
        double value = 100;
        var fmt = new NumberFormat("", 3, 1);
        var field = new Rect(100, 10, 80, 22);
        bool changed = false;
        void Frame(Action? input = null)
        {
            ui.In.BeginFrame();
            ui.In.Time += 0.016;
            input?.Invoke();
            ui.BeginFrame();
            changed = ui.NumberField(field, "n", ref value, fmt);
            ui.EndFrame();
        }
        var at = new Vec2f(140, 20);
        Frame(() => ui.In.Mouse = at);
        Frame(() => { ui.In.Pressed[0] = true; ui.In.Down[0] = true; });
        Assert.False(ui.EndlessMouseWanted, "a press alone does not hide the cursor");
        // 2 px: still a click.
        Frame(() => ui.In.MouseDelta = new Vec2f(-2, 0));
        Assert.False(ui.EndlessMouseWanted, "2 px is not a drag yet");
        Assert.Equal(100.0, value);
        // The window's mouse position stands still from here on (the cursor is held); only the travel comes.
        Frame(() => ui.In.MouseDelta = new Vec2f(-6, 0));
        Assert.True(ui.EndlessMouseWanted, "the drag asks for the cursor to be hidden and held");
        Assert.Equal(98.0, value);                       // 8 px of travel: two steps
        for (int i = 0; i < 20; i++)
        {
            Frame(() => ui.In.MouseDelta = new Vec2f(-99.6f, 0));
            Assert.True(ui.EndlessMouseWanted, "every frame of the drag asks again");
            Assert.True((ui.In.Mouse - at).Length == 0, "the mouse position has not moved");
        }
        // 8 + 20 x 99.6 = 2000 px of travel: 500 steps down from 100.
        Assert.Equal(-400.0, value);
        Assert.True(changed, "the last step changed the value");
        // Let go: the drag is over, the cursor is no longer asked for, and the field has not opened for typing.
        Frame(() => { ui.In.Down[0] = false; ui.In.Released[0] = true; });
        Assert.False(ui.EndlessMouseWanted, "let go: the cursor is given back");
        Assert.False(ui.IsEditingText, "a drag does not open the field for typing");
        Frame();
        Assert.Equal(-400.0, value);

        // A plain click (press and release without moving) opens the field for typing and never hides the cursor.
        Frame(() => { ui.In.Pressed[0] = true; ui.In.Down[0] = true; });
        Assert.False(ui.EndlessMouseWanted);
        Frame(() => { ui.In.Down[0] = false; ui.In.Released[0] = true; });
        Assert.False(ui.EndlessMouseWanted);
        Frame();
        Assert.True(ui.IsEditingText, "a click opens the field for typing");
    }

    /// <summary>
    /// The ViewCube turned with the cursor held: the press on the cube becomes a drag after 3 px, and from then on
    /// each frame's travel comes back as the orbit, whatever the (unmoving) mouse position, and the cursor is asked
    /// to be held until the button is let go. A click without a drag gives a view direction instead and asks nothing.
    /// </summary>
    [Test]
    public static void TheViewCubeIsTurnedPastTheEdgeOfTheScreen()
    {
        var ui = new Ui(new NoPainter(), Theme.Light);
        var cam = new ViewCamera();
        var cube = new ViewCube();
        var area = new Rect(0, 0, 800, 600);
        ViewCubeAction did = default;
        void Frame(Action? input = null)
        {
            ui.In.BeginFrame();
            ui.In.Time += 0.016;
            input?.Invoke();
            ui.BeginFrame();
            did = cube.Draw(ui, cam, area);
            ui.EndFrame();
        }
        // The cube's centre: 78 px in from the right, 80 px down (ViewCube.Draw).
        var at = new Vec2f(area.Right - 78, area.Y + 80);
        Frame(() => ui.In.Mouse = at);
        Frame();
        Frame(() => { ui.In.Pressed[0] = true; ui.In.Down[0] = true; });
        Assert.False(ui.EndlessMouseWanted, "a press alone does not hide the cursor");
        // The first 5 px are still seen as a move of the mouse (the cursor is not held yet).
        Frame(() => { ui.In.Mouse = at + new Vec2f(5, 0); ui.In.MouseDelta = new Vec2f(5, 0); });
        Assert.True(ui.EndlessMouseWanted, "the drag asks for the cursor to be hidden and held");
        var held = ui.In.Mouse;
        float turned = 0;
        for (int i = 0; i < 30; i++)
        {
            Frame(() => ui.In.MouseDelta = new Vec2f(100, 0));
            Assert.True(ui.EndlessMouseWanted, "every frame of the drag asks again");
            Assert.True(did.Orbit is { } o && o.X == 100 && o.Y == 0, "the travel is the orbit, with the mouse standing still");
            turned += did.Orbit!.Value.X;
        }
        // 3000 px of turning from a cube 78 px from the edge of an 800 px wide view.
        Assert.Equal(3000f, turned);
        Assert.True((ui.In.Mouse - held).Length == 0, "the mouse position has not moved");
        Frame(() => { ui.In.Down[0] = false; ui.In.Released[0] = true; });
        Assert.False(ui.EndlessMouseWanted, "let go: the cursor is given back");
        Assert.True(did.EyeDir == null && did.Rotation == null, "a drag is not a click on a face");
        Frame();
        Assert.False(ui.EndlessMouseWanted);

        // A click on the cube without moving: a view direction, and the cursor is never asked for.
        Frame(() => { ui.In.Pressed[0] = true; ui.In.Down[0] = true; });
        Assert.False(ui.EndlessMouseWanted);
        Frame(() => { ui.In.Down[0] = false; ui.In.Released[0] = true; });
        Assert.False(ui.EndlessMouseWanted);
        Assert.True(did.EyeDir != null, "a click on the cube turns the view to that face, edge or corner");
    }
}
