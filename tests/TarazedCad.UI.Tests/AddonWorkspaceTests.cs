using TarazedCad.Core.Charts;
using TarazedCad.Core.Ops;
using TarazedCad.Core.Registry;
using TarazedCad.Core.Session;
using TarazedCad.Mathematics;
using TarazedCad.Testing;
using TarazedCad.UI.Screen;
using TarazedCad.UI.Toolkit;

/// <summary>
/// Stand-ins for the window's painter and platform: they draw nothing and ask nothing, so that a test can run the
/// whole workbench frame by frame, the mouse and the keys given as the window gives them.
/// </summary>
public static class AddonWorkspaceTests
{
    internal sealed class NoPainter : IPainter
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
        /// <summary>When set, every string drawn is added to it (a test reads what a dialog says).</summary>
        public List<string>? Said;
        /// <summary>When set, where every string was drawn too (a test finds a row by its label and reads or clicks beside it).</summary>
        public List<(string Text, float X, float Y)>? Placed;
        public void Text(string text, float x, float y, Col c, FontSize size = FontSize.Normal, bool mono = false) { Said?.Add(text); Placed?.Add((text, x, y)); }
        public Vec2f MeasureText(string text, FontSize size = FontSize.Normal, bool mono = false) => new(7 * text.Length, 14);
        public void TextWarped(string text, FontSize size, Func<Vec2f, Vec2f> map, Col c) { }
        public float LineHeight(FontSize size = FontSize.Normal, bool mono = false) => 14;
        public void Image(int texture, Rect r, float u0, float v0, float u1, float v1, Col tint) { }
        public int UpdateTexture(int texture, byte[] rgba, int width, int height) => 1;
        public void DeleteTexture(int texture) { }
        // The clip is honoured as the window's painter honours it: a click outside the clipped part hits nothing.
        private readonly Stack<Rect> _clips = new();
        public void PushClip(Rect r) => _clips.Push(r);
        public void PopClip() => _clips.Pop();
        public Rect CurrentClip => _clips.Count > 0 ? _clips.Peek() : new Rect(0, 0, 4000, 4000);
    }

    internal sealed class NoPlatform : IPlatformServices
    {
        public string? GetClipboard() => null;
        public void SetClipboard(string text) { }
        public string? FileDialog(string title, bool save, IReadOnlyList<(string Label, string Pattern)> filters, string? defaultName, out bool available) { available = false; return null; }
        public void SetCursor(UiCursor cursor) { }
        public void SetTitle(string title) { }
        public void RequestClose() { }
    }

}
