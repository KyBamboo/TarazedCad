using TarazedCad.Core.Charts;
using TarazedCad.Core.Ops;
using TarazedCad.Core.Registry;
using TarazedCad.Core.Session;
using TarazedCad.Mathematics;
using TarazedCad.Testing;
using TarazedCad.UI.Screen;
using TarazedCad.UI.Toolkit;
using TarazedCad.Core.Features;
using TarazedCad.UI.Editors;
using TarazedCad.UI.Viewport;

/// <summary>
/// A Route Pipe's dialog: its points are rows (a number to pick the point, x y z, how the pipe arrives, a cross),
/// not one line of text, and the picked point is the one the view puts handles on. Driven as a user would: frames
/// of the whole workbench, with clicks where the rows' buttons were drawn.
/// </summary>
public static class RoutePipeDialogTests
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
        // The clip is honoured as the window's painter honours it: a click outside the clipped part hits nothing.
        private readonly Stack<Rect> _clips = new();
        public void PushClip(Rect r) => _clips.Push(r);
        public void PopClip() => _clips.Pop();
        public Rect CurrentClip => _clips.Count > 0 ? _clips.Peek() : new Rect(0, 0, 4000, 4000);
    }

    private sealed class NoPlatform : IPlatformServices
    {
        public string? GetClipboard() => null;
        public void SetClipboard(string text) { }
        public string? FileDialog(string title, bool save, IReadOnlyList<(string Label, string Pattern)> filters, string? defaultName, out bool available) { available = false; return null; }
        public void SetCursor(UiCursor cursor) { }
        public void SetTitle(string title) { }
        public void RequestClose() { }
    }

    [Test]
    public static void ThePointsAreRowsThatCanBePickedAddedAndTakenOut()
    {
        var ui = new Ui(new NoPainter(), Theme.Light);
        using var session = new CadSession(KernelFactory.CreateMeshKernel());
        var wb = new Workbench(session, ui, new NoPlatform());
        var screen = new Rect(0, 0, 1440, 900);
        void Frame(Action? input = null)
        {
            ui.In.BeginFrame();
            ui.In.Time += 0.016;
            input?.Invoke();
            ui.BeginFrame();
            wb.Frame(screen);
            ui.EndFrame();
        }
        void Click(Rect r)
        {
            Frame(() => { ui.In.Mouse = new Vec2f(r.X + r.W / 2, r.Y + r.H / 2); });
            Frame(() => { ui.In.Pressed[0] = true; ui.In.Down[0] = true; });
            Frame(() => { ui.In.Down[0] = false; ui.In.Released[0] = true; });
            Frame();
        }
        var f = new RoutePipeFeature { Points = "0 0 0; 0 0 30; 20 0 50 tangent; 50 0 50", Operation = FeatureOperation.NewBody };
        wb.ShowFeatureDialog(session.BeginFeatureEdit(f, true));
        Frame(); Frame();
        Assert.True(wb.Dialog.Session != null, "the dialog is open");
        Assert.Equal(4, RoutePipeRows.Drawn.Keys.Count(k => k.StartsWith("pick")), "a row to each point");
        Assert.Equal(-1, RoutePipeRows.Selected, "no point picked to begin with");

        // Picking a point by its number: it is the picked one, and it gets a second row (the dialog grows by one).
        float before = wb.Dialog.Rect.H;
        Click(RoutePipeRows.Drawn["pick1"]);
        Assert.Equal(1, RoutePipeRows.Selected, "the second point is picked");
        Frame();
        Assert.True(wb.Dialog.Rect.H > before + 10, "the picked point's own row is there");

        // Add point: after the picked one, half way to the next, and it becomes the picked one.
        Click(RoutePipeRows.Drawn["add"]);
        var points = RoutePipeFeature.Parse(f.Points);
        Assert.Equal(5, points.Count, "five points now");
        Assert.True(Vec3d.Distance(points[2].P, new Vec3d(10, 0, 40)) < 1e-9, $"the new one half way between the second and third: {points[2].P}");
        Assert.Equal(2, RoutePipeRows.Selected, "the new point is picked");
        Assert.Equal("tangent", points[3].Arrives, "the others are as they were");

        // The cross on the first row takes that point out; the picked one is still the same point, now one earlier.
        Click(RoutePipeRows.Drawn["del0"]);
        points = RoutePipeFeature.Parse(f.Points);
        Assert.Equal(4, points.Count, "four points again");
        Assert.True(Vec3d.Distance(points[0].P, new Vec3d(0, 0, 30)) < 1e-9, "the first is gone");
        Assert.Equal(1, RoutePipeRows.Selected, "the picked point moved up with its row");

        // Frames with the mouse over the view and a point picked: the route and its handles are drawn and hit-tested.
        Frame(() => { ui.In.Mouse = new Vec2f(500, 450); });
        Frame(() => { ui.In.Mouse = new Vec2f(520, 430); });
        Assert.Equal(FeatureHealth.Ok, f.Health, f.HealthMessage);
    }

    /// <summary>
    /// The picked point's two arrows in the dialog move it earlier and later in the route, and it stays the picked
    /// one. (What is drawn in the 3D view, the dots, the handles, the ring and Ctrl+click, needs a graphics card to
    /// exist at all and is not reached from here.)
    /// </summary>
    [Test]
    public static void ThePickedPointIsMovedEarlierAndLater()
    {
        var ui = new Ui(new NoPainter(), Theme.Light);
        using var session = new CadSession(KernelFactory.CreateMeshKernel());
        var wb = new Workbench(session, ui, new NoPlatform());
        var screen = new Rect(0, 0, 1440, 900);
        void Frame(Action? input = null)
        {
            ui.In.BeginFrame();
            ui.In.Time += 0.016;
            input?.Invoke();
            ui.BeginFrame();
            wb.Frame(screen);
            ui.EndFrame();
        }
        void Click(Rect r)
        {
            Frame(() => { ui.In.Mouse = new Vec2f(r.X + r.W / 2, r.Y + r.H / 2); });
            Frame(() => { ui.In.Pressed[0] = true; ui.In.Down[0] = true; });
            Frame(() => { ui.In.Down[0] = false; ui.In.Released[0] = true; });
            Frame();
        }
        var f = new RoutePipeFeature { Points = "60 0 20; 30 0 20; 0 0 20 arc 5 0", Operation = FeatureOperation.NewBody };
        wb.ShowFeatureDialog(session.BeginFeatureEdit(f, true));
        Frame(); Frame();
        List<RoutePipeFeature.RoutePoint> Points() => RoutePipeFeature.Parse(f.Points);
        Click(RoutePipeRows.Drawn["pick2"]);
        Frame();
        var third = Points()[2];
        Click(RoutePipeRows.Drawn["earlier"]);
        Assert.True(Vec3d.Distance(Points()[1].P, third.P) < 1e-9 && RoutePipeRows.Selected == 1, "the third point is now the second, and still the picked one");
        Assert.Equal("arc", Points()[1].Arrives, "and it brought its arc with it");
        Frame();
        Click(RoutePipeRows.Drawn["later"]);
        Assert.True(Vec3d.Distance(Points()[2].P, third.P) < 1e-9 && RoutePipeRows.Selected == 2, "and the third again");
    }

    /// <summary>
    /// A value dragged across its box (the mouse held down on a number and moved) does not have the pipe worked out
    /// at every step, which made the box stick fast: the route's text follows at once, and the pipe is worked out
    /// once, when the button is up (a value being typed: when it has been left alone for a moment).
    /// </summary>
    [Test]
    public static void AValueDraggedInABoxWorksThePipeOutOnLettingGo()
    {
        var ui = new Ui(new NoPainter(), Theme.Light);
        using var session = new CadSession(KernelFactory.CreateMeshKernel());
        var wb = new Workbench(session, ui, new NoPlatform());
        var screen = new Rect(0, 0, 1440, 900);
        void Frame(Action? input = null)
        {
            ui.In.BeginFrame();
            ui.In.Time += 0.016;
            input?.Invoke();
            ui.BeginFrame();
            wb.Frame(screen);
            ui.EndFrame();
        }
        var f = new RoutePipeFeature { Points = "60 0 20; 30 0 20; 0 0 20", Operation = FeatureOperation.NewBody };
        wb.ShowFeatureDialog(session.BeginFeatureEdit(f, true));
        for (int i = 0; i < 4; i++) Frame();
        int worked = 0;
        session.Evaluated += _ => worked++;
        // The first point's X box is just right of its number button.
        var pick = RoutePipeRows.Drawn["pick0"];
        var at = new Vec2f(pick.Right + 26, pick.Y + pick.H / 2);
        string before = f.Points;
        Frame(() => { ui.In.Mouse = at; });
        Frame(() => { ui.In.Pressed[0] = true; ui.In.Down[0] = true; });
        // (A box reads the mouse's steps, not its place: the cursor is held where it was pressed while a value is dragged.)
        for (int k = 1; k <= 8; k++) Frame(() => { ui.In.MouseDelta = new Vec2f(6, 0); ui.In.Down[0] = true; });
        Assert.True(f.Points != before, "the value follows the mouse at once: " + f.Points);
        for (int k = 0; k < 30; k++) Frame(() => { ui.In.Down[0] = true; });
        Assert.Equal(0, worked, "the pipe is not worked out while the button is down, moving or still");
        Assert.True(RoutePipeRows.Behind, "it is known to be behind");
        Frame(() => { ui.In.Down[0] = false; ui.In.Released[0] = true; });
        for (int k = 0; k < 30; k++) Frame();
        Assert.Equal(1, worked, "it is worked out once, on letting go");
        Assert.True(!RoutePipeRows.Behind, "and is no longer behind");
        Assert.Equal(FeatureHealth.Ok, f.Health, f.HealthMessage);
    }

    /// <summary>A graphics layer that does nothing: enough for the 3D view to exist and lay out what it draws over the model.</summary>
    internal sealed class NoGpu : TarazedCad.UI.Viewport.IGpu
    {
        public int CreateProgram(string vertexSource, string fragmentSource, string name) => 1;
        public void UseProgram(int program) { }
        public void SetMat4(int program, string name, Mat4d m) { }
        public void SetVec3(int program, string name, Vec3d v) { }
        public void SetVec4(int program, string name, float x, float y, float z, float w) { }
        public void SetFloat(int program, string name, float v) { }
        public void SetInt(int program, string name, int v) { }
        public GpuMesh CreateMesh(float[] vertices, int[] attributeSizes, uint[] indices, bool dynamic = false) => new();
        public void UpdateMesh(GpuMesh mesh, float[] vertices, uint[] indices) { }
        public void UpdateIndices(GpuMesh mesh, uint[] indices) { }
        public void DeleteMesh(GpuMesh mesh) { }
        public void DrawTriangles(GpuMesh mesh, int firstIndex = 0, int indexCount = -1) { }
        public void DrawLines(GpuMesh mesh, int firstIndex = 0, int indexCount = -1) { }
        public void DrawPoints(GpuMesh mesh, int firstIndex = 0, int indexCount = -1) { }
        public int CreateTexture(byte[] rgba, int width, int height, bool srgb, bool repeatU, bool repeatV) => 1;
        public void DeleteTexture(int texture) { }
        public void BindTexture(int unit, int texture) { }
        public RenderTarget CreateTarget(int width, int height, int samples) => new();
        public void DeleteTarget(RenderTarget target) { }
        public void BindTarget(RenderTarget? target) { }
        public void Resolve(RenderTarget target) { }
        public byte[] ReadPixels(RenderTarget target, int x, int y, int w, int h) => new byte[Math.Max(1, w * h * 4)];
        public void Clear(float r, float g, float b, float a, bool depth = true) { }
        public void SetDepthTest(bool enabled, bool lessEqual = false) { }
        public void SetDepthWrite(bool enabled) { }
        public void SetBlend(bool enabled) { }
        public void SetCull(bool enabled) { }
        public void SetPolygonOffset(bool enabled, float factor = 1, float units = 1) { }
        public void SetLineWidth(float width) { }
        public void SetPointSize(float size) { }
        public void ResetState() { }
    }

    /// <summary>
    /// In the 3D view, which needs a graphics layer to exist (here one that does nothing): a dot on each point picks
    /// it; Ctrl+click on a body puts the picked point on that body, and exactly on a corner when the click is at one;
    /// the ring round a point reached by an arc turns the arc; an arrow moves the point along its own axis only.
    /// </summary>
    [Test]
    public static void InTheViewPointsArePickedPutOnABodyTurnedAndDragged()
    {
        var ui = new Ui(new NoPainter(), Theme.Light);
        using var session = new CadSession(KernelFactory.CreateMeshKernel());
        var view = new TarazedCad.UI.Viewport.View3DEditor(null, new NoGpu());
        var wb = new Workbench(session, ui, new NoPlatform(), view);
        var screen = new Rect(0, 0, 1440, 900);
        Mods mods = Mods.None;
        void Frame(Action? input = null)
        {
            ui.In.BeginFrame();
            ui.In.Time += 0.016;
            ui.In.Mods = mods;
            input?.Invoke();
            ui.BeginFrame();
            wb.Frame(screen);
            ui.EndFrame();
        }
        void Drag(Vec2f from, Vec2f to, int steps = 6)
        {
            Frame(() => { ui.In.Mouse = from; });
            Frame(() => { ui.In.Mouse = from; ui.In.Pressed[0] = true; ui.In.Down[0] = true; });
            for (int k = 1; k <= steps; k++) { var at = from + (to - from) * ((float)k / steps); Frame(() => { ui.In.Mouse = at; ui.In.Down[0] = true; }); }
            Frame(() => { ui.In.Mouse = to; ui.In.Down[0] = false; ui.In.Released[0] = true; });
            Frame(() => { ui.In.Mouse = to; });
        }
        void Click(Vec2f at) => Drag(at, at, 1);
        session.Call("feature.box", new Dictionary<string, object?> { ["length"] = "40 mm", ["width"] = "40 mm", ["height"] = "40 mm" });
        var f = new RoutePipeFeature { Points = "60 0 20; 30 0 20; 0 0 20 arc 5 0", Operation = FeatureOperation.Cut, Section = RouteSection.Square };
        // (The pipe cuts the block, as it would cut an igloo: the block is then a new body after every change to the route.)
        wb.ShowFeatureDialog(session.BeginFeatureEdit(f, true));
        for (int i = 0; i < 6; i++) Frame();
        Assert.Equal(3, view.RouteDotsDrawn.Count, "a dot on each point");
        List<RoutePipeFeature.RoutePoint> Points() => RoutePipeFeature.Parse(f.Points);

        // A dot picks its point.
        Click(view.RouteDotsDrawn[0].At);
        Assert.Equal(0, RoutePipeRows.Selected, "the first point is picked by its dot");

        // Ctrl held over the block (beside the third point's dot, which is inside it): a place on the block is shown,
        // and a click puts the picked point there, on the block's skin.
        mods = Mods.Ctrl;
        var over = view.RouteDotsDrawn[2].At + new Vec2f(16, 12);
        Frame(() => { ui.In.Mouse = over; }); Frame(() => { ui.In.Mouse = over; });
        Assert.True(view.RouteSnapShown != null, "where the click would land is shown");
        Click(over);
        mods = Mods.None;
        var on = Points()[0].P;
        double outside = Math.Max(Math.Max(Math.Abs(on.X), Math.Abs(on.Y)) - 20, Math.Max(-on.Z, on.Z - 40));
        Assert.True(Math.Abs(outside) < 0.01, $"the point is on the block's skin: {on}");

        // Ctrl+click within a few pixels of something exact lands on it exactly: the corner of the block nearest the
        // eye, then the middle of the top's edge from that corner (3 pixels off both times).
        var eye = view.Camera.RayAt(new Vec2f(720, 450)).Direction;
        var corner = new Vec3d(eye.X > 0 ? -20 : 20, eye.Y > 0 ? -20 : 20, eye.Z > 0 ? 0 : 40);
        var middle = new Vec3d(0, corner.Y, corner.Z);
        foreach (var (exact, what) in new[] { (corner, "corner"), (middle, "middle of the edge") })
        {
            mods = Mods.Ctrl;
            var near = view.Camera.Project(exact).Screen + new Vec2f(3, 0);
            Frame(() => { ui.In.Mouse = near; }); Frame(() => { ui.In.Mouse = near; });
            Assert.True(view.RouteSnapShown is { } shown && shown.What.Contains(what), $"it says it will land on the {what}: {view.RouteSnapShown?.What}");
            Click(near);
            mods = Mods.None;
            Assert.True(Vec3d.Distance(Points()[0].P, exact) < 1e-3, $"the point is on the {what} exactly: {Points()[0].P}");
        }

        // The ring round a point reached by an arc turns the arc: a quarter of the way round it, anticlockwise.
        Click(view.RouteDotsDrawn[2].At);
        Assert.Equal(2, RoutePipeRows.Selected, "the third point is picked");
        Frame();
        Assert.True(view.RouteRingDrawn is { What: "arc" }, "it has a ring for its arc");
        var ring = view.RouteRingDrawn!.Value;
        Vec2f OnRing(double degrees) => new(ring.Centre.X + ring.Radius * (float)Math.Cos(degrees * Math.PI / 180), ring.Centre.Y - ring.Radius * (float)Math.Sin(degrees * Math.PI / 180));
        // (Started somewhere clear of the arrows and squares; taken round in small steps as a hand would.)
        static float FromSegment(Vec2f p, Vec2f a, Vec2f b)
        {
            var d = b - a; float square = d.X * d.X + d.Y * d.Y;
            float along = square > 0 ? Math.Clamp(((p.X - a.X) * d.X + (p.Y - a.Y) * d.Y) / square, 0, 1) : 0;
            return (p - (a + d * along)).Length;
        }
        bool Clear(double a) => view.RouteHandlesDrawn.All(h => Enumerable.Range(0, h.Pts.Length).All(k => FromSegment(OnRing(a), h.Pts[k], h.Pts[(k + 1) % h.Pts.Length]) > 16))
            && view.RouteDotsDrawn.All(d => (d.At - OnRing(a)).Length > 16);
        // (Nine steps of ten degrees, every one of them clear: the drag ends when the mouse comes up, wherever that is.)
        double start = Enumerable.Range(0, 72).Select(k => 5.0 * k).First(a => Clear(a) && Clear(a + 5));
        Frame(() => { ui.In.Mouse = OnRing(start); });
        Frame(() => { ui.In.Mouse = OnRing(start); ui.In.Pressed[0] = true; ui.In.Down[0] = true; });
        for (int k = 1; k <= 9; k++) { double a = start + 10 * k; Frame(() => { ui.In.Mouse = OnRing(a); ui.In.Down[0] = true; }); }
        Frame(() => { ui.In.Down[0] = false; ui.In.Released[0] = true; });
        Frame();
        Assert.Near(90, Points()[2].Angle, 1.01, "the arc is turned by the quarter turn of the ring");

        // An arrow moves the point along its own axis only.
        var before = Points()[2].P;
        var arrow = view.RouteHandlesDrawn.First(h => h.Part == "AxisZ").Pts;
        // While the arrow is dragged the pipe is not worked out at every step of the mouse (that made the handles
        // crawl: it takes far longer than a frame): the points follow at once, the pipe when the mouse lets go,
        // however long it is held still before that.
        Vec2f grab = (arrow[0] + arrow[1]) * 0.5f, drop = grab + (arrow[1] - arrow[0]) * 0.6f;
        int worked = view.RouteWorkedOut;
        Frame(() => { ui.In.Mouse = grab; });
        Frame(() => { ui.In.Mouse = grab; ui.In.Pressed[0] = true; ui.In.Down[0] = true; });
        for (int k = 1; k <= 6; k++) { var at = grab + (drop - grab) * (k / 6f); Frame(() => { ui.In.Mouse = at; ui.In.Down[0] = true; }); }
        Assert.True(Math.Abs(Points()[2].P.Z - before.Z) > 0.4, "the point follows the mouse at once");
        Assert.Equal(worked, view.RouteWorkedOut, "the pipe is not worked out while the mouse is moving");
        for (int k = 0; k < 25; k++) Frame(() => { ui.In.Mouse = drop; ui.In.Down[0] = true; });
        Assert.Equal(worked, view.RouteWorkedOut, "nor while it is held still");
        Frame(() => { ui.In.Mouse = drop; ui.In.Down[0] = false; ui.In.Released[0] = true; });
        Frame(() => { ui.In.Mouse = drop; });
        Assert.Equal(worked + 1, view.RouteWorkedOut, "it is worked out once, on letting go");
        // And a quick drag the same.
        var again = view.RouteHandlesDrawn.First(h => h.Part == "AxisZ").Pts;
        worked = view.RouteWorkedOut;
        Drag((again[0] + again[1]) * 0.5f, (again[0] + again[1]) * 0.5f + (again[1] - again[0]) * 0.3f);
        Assert.Equal(worked + 1, view.RouteWorkedOut, "a quick drag works the pipe out once, on letting go");
        var after = Points()[2].P;
        Assert.True(Math.Abs(after.X - before.X) < 1e-9 && Math.Abs(after.Y - before.Y) < 1e-9 && Math.Abs(after.Z - before.Z) > 0.4, $"moved along Z only: {before} to {after}");
        Assert.Equal(FeatureHealth.Ok, f.Health, f.HealthMessage);
    }
}
