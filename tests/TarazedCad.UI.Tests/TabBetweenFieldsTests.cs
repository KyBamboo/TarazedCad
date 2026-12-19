using TarazedCad.Mathematics;
using TarazedCad.Testing;
using TarazedCad.UI.Toolkit;

/// <summary>
/// Tab in a text field goes on to the next field of the same form, Shift+Tab back to the one before (Ui.TextField).
/// Found by driving the real window: in the Box dialog Tab took the value and then left the keyboard nowhere, so
/// the next number typed went to nothing.
///
/// The toolkit is run here with a painter that draws nothing: a column of three fields with a list's row between
/// two of them and a narrower field beside, as a dialog has; the mouse clicks the first and the keys do the rest.
/// </summary>
public static class TabBetweenFieldsTests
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
        public Rect CurrentClip => new(0, 0, 1000, 1000);
    }

    [Test]
    public static void TabGoesOnAndShiftTabGoesBack()
    {
        var ui = new Ui(new NoPainter(), Theme.Light);
        string length = "40 mm", width = "30 mm", height = "20 mm", beside = "x";
        var committed = new List<string>();
        // One frame: the form is drawn; what was committed in it is noted.
        void Frame(Action? input = null)
        {
            ui.In.BeginFrame();
            ui.In.Time += 0.016;
            input?.Invoke();
            ui.BeginFrame();
            if (ui.TextField(new Rect(100, 10, 120, 20), "length", ref length)) committed.Add("length=" + length);
            // (A narrower field beside the column, and a row with no field in it, as a list has.)
            if (ui.TextField(new Rect(230, 10, 40, 20), "beside", ref beside)) committed.Add("beside=" + beside);
            if (ui.TextField(new Rect(100, 52, 120, 20), "width", ref width)) committed.Add("width=" + width);
            if (ui.TextField(new Rect(100, 73, 120, 20), "height", ref height)) committed.Add("height=" + height);
            ui.EndFrame();
        }
        void Key(string key, Mods mods = Mods.None) { ui.In.Mods = mods; ui.In.Keys.Add(new KeyPress(key, mods, false)); }

        Frame();
        Frame(() => { ui.In.Mouse = new Vec2f(150, 20); ui.In.Pressed[0] = true; ui.In.Down[0] = true; });
        Frame(() => { ui.In.Down[0] = false; ui.In.Released[0] = true; ui.In.Mouse = new Vec2f(500, 500); });
        // (A click puts the caret where it lands; Ctrl+A takes the whole value.) Tab takes what is typed and goes on,
        // and a field reached by Tab has all of its value selected, so typing replaces it.
        Frame(() => Key("A", Mods.Ctrl));
        Frame(() => { ui.In.Mods = Mods.None; ui.In.Text.Append("60"); });
        Frame(() => Key("Tab"));
        Assert.Equal("length=60", string.Join(";", committed), "Tab takes the value");
        Frame(() => ui.In.Text.Append("45"));
        Frame(() => Key("Tab"));
        Assert.Equal("length=60;width=45", string.Join(";", committed), "the next field of the column had the keyboard, not the one beside");
        Frame(() => ui.In.Text.Append("6"));
        // Shift+Tab: back to the field before.
        Frame(() => Key("Tab", Mods.Shift));
        Frame(() => ui.In.Mods = Mods.None);
        Assert.Equal("length=60;width=45;height=6", string.Join(";", committed), "Shift+Tab takes the value too");
        Frame(() => ui.In.Text.Append("44"));
        Frame(() => Key("Enter"));
        Assert.Equal("length=60;width=45;height=6;width=44", string.Join(";", committed), "and goes back one field");
        Assert.Equal("x", beside, "the field beside the column was never entered");
        // After the last field Tab only takes the value: nothing has the keyboard, and typing goes nowhere.
        Frame(() => { ui.In.Mouse = new Vec2f(150, 83); ui.In.Pressed[0] = true; ui.In.Down[0] = true; });
        Frame(() => { ui.In.Down[0] = false; ui.In.Released[0] = true; ui.In.Mouse = new Vec2f(500, 500); });
        Frame(() => Key("A", Mods.Ctrl));
        Frame(() => { ui.In.Mods = Mods.None; ui.In.Text.Append("7"); });
        Frame(() => Key("Tab"));
        Frame(() => ui.In.Text.Append("99"));
        Frame();
        Assert.Equal("length=60;width=45;height=6;width=44;height=7", string.Join(";", committed), "the last field");
        Assert.Equal((uint)0, ui.Focus, "nothing has the keyboard after the last field");
    }
}
