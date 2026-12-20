using TarazedCad.Imaging;
using TarazedCad.Mathematics;
using TarazedCad.Testing;
using TarazedCad.UI;
using TarazedCad.UI.Screen;
using TarazedCad.UI.Toolkit;
using TarazedCad.UI.Viewport;

/// <summary>The view cube's shapes (a car by default), the box that comes up round a shape under the pointer, and the
/// preference that chooses them.</summary>
public static class ViewCubeTests
{
    /// <summary>
    /// Not a test: writes each shape's picture as the corner draws it (from the home view, and from the front, the top
    /// and the right), at the corner's size and four times as large, into the folder TARAZEDCAD_CUBE_PICTURES names.
    /// </summary>
    [Test]
    public static void Pictures()
    {
        var dir = Environment.GetEnvironmentVariable("TARAZEDCAD_CUBE_PICTURES");
        if (string.IsNullOrEmpty(dir)) throw new SkipException("pictures: set TARAZEDCAD_CUBE_PICTURES to a folder");
        Directory.CreateDirectory(dir);
        var views = new (string Name, Quatd Rot)[]
        {
            ("home", ViewCamera.IsoRotation()), ("front", ViewCube.RotationFor(new Vec3d(0, -1, 0))), ("top", ViewCube.RotationFor(new Vec3d(0, 0, 1))),
            ("right", ViewCube.RotationFor(new Vec3d(1, 0, 0))), ("back", ViewCube.RotationFor(new Vec3d(-1, 1, 0.8))),
        };
        foreach (var (shape, name) in ViewCubeShapes.All)
            foreach (var (view, rot) in views)
                foreach (int times in new[] { 1, 4 })
                {
                    int size = ViewCube.PictureSize * times;
                    var px = ViewCubeRaster.Render(ViewCubeShapes.Mesh(shape), rot.Rotate(Vec3d.UnitX), rot.Rotate(Vec3d.UnitY), rot.Rotate(Vec3d.UnitZ), size, ViewCube.ShapeHalfSize * times, ViewCube.EyeDistance);
                    File.WriteAllBytes(Path.Combine(dir, $"{name.ToLowerInvariant()}_{view}_{times}.png"), PngCodec.Encode(px, size, size));
                }
    }

    /// <summary>
    /// Christmas (1 December to 6 January, Screen.Season): where no shape was ever chosen, Santa's sleigh stands in for
    /// the car; a shape chosen (the car too) stays; out of season it is the car again. A preferences file from before
    /// the choice was kept reads as not chosen; a shape in it other than the car was chosen.
    /// </summary>
    [Test]
    public static void AtChristmasTheSleighStandsInForTheCarUntilAShapeIsChosen()
    {
        var was = Season.TodayOverride;
        try
        {
            // The season's edges.
            Assert.False(Season.IsChristmas(new DateTime(2026, 11, 30)), "30 November is before it");
            Assert.True(Season.IsChristmas(new DateTime(2026, 12, 1)), "1 December is its first day");
            Assert.True(Season.IsChristmas(new DateTime(2026, 12, 25)), "Christmas Day");
            Assert.True(Season.IsChristmas(new DateTime(2027, 1, 6)), "6 January is its last day");
            Assert.False(Season.IsChristmas(new DateTime(2027, 1, 7)), "7 January is after it");
            Assert.False(Season.IsChristmas(new DateTime(2027, 7, 1)), "July is not");
            Assert.Equal("1 December to 6 January", Season.Span, "the season in words");

            Season.TodayOverride = new DateTime(2026, 12, 20);
            Assert.Equal(ViewCubeShape.Sleigh, ViewCubeShapes.Shown("Car", chosen: false), "the default car gives way to the sleigh");
            Assert.Equal(ViewCubeShape.Car, ViewCubeShapes.Shown("Car", chosen: true), "a chosen car stays");
            Assert.Equal(ViewCubeShape.Dog, ViewCubeShapes.Shown("Dog", chosen: false), "a shape other than the car was chosen: it stays");
            Assert.Equal(ViewCubeShape.Sleigh, ViewCubeShapes.Shown("Sleigh", chosen: true), "the sleigh can be chosen");
            Season.TodayOverride = new DateTime(2027, 1, 7);
            Assert.Equal(ViewCubeShape.Car, ViewCubeShapes.Shown("Car", chosen: false), "after the season, the car again");
            Assert.Equal(ViewCubeShape.Sleigh, ViewCubeShapes.Shown("Sleigh", chosen: true), "a chosen sleigh stays all year");

            // The day given by the environment variable, as the proofs and pictures give it.
            Season.TodayOverride = null;
            var env = Environment.GetEnvironmentVariable(Season.DateVariable);
            try
            {
                Environment.SetEnvironmentVariable(Season.DateVariable, "2026-12-01");
                Assert.True(Season.IsChristmas(), "TARAZEDCAD_DATE=2026-12-01 is in season");
                Environment.SetEnvironmentVariable(Season.DateVariable, "2026-07-01");
                Assert.False(Season.IsChristmas(), "TARAZEDCAD_DATE=2026-07-01 is not");
            }
            finally { Environment.SetEnvironmentVariable(Season.DateVariable, env); }

            // In the window: a fresh installation shows the sleigh; choosing the car (the list or a script) keeps it.
            Season.TodayOverride = new DateTime(2026, 12, 20);
            using var scratch = new Scratch();
            var ui = new Ui(new AddonWorkspaceTests.NoPainter(), Theme.Light);
            using var session = new TarazedCad.Core.Session.CadSession(TarazedCad.Core.Session.KernelFactory.CreateMeshKernel());
            var view = new View3DEditor(null, new RoutePipeDialogTests.NoGpu());
            var wb = new Workbench(session, ui, new AddonWorkspaceTests.NoPlatform(), view);
            var screen = new Rect(0, 0, 1440, 900);
            void Frame() { ui.In.BeginFrame(); ui.In.Time += 0.016; ui.BeginFrame(); wb.Frame(screen); ui.EndFrame(); }
            Frame(); Frame();
            Assert.False(wb.Prefs.ViewCubeChosen, "nothing chosen yet");
            Assert.Equal(ViewCubeShape.Sleigh, view.Cube.Shape, "the corner shows the sleigh at Christmas");
            Assert.True(wb.Call("prefs.view_cube", new() { ["shape"] = "car" }));
            Frame(); Frame();
            Assert.True(wb.Prefs.ViewCubeChosen, "choosing is kept");
            Assert.Equal(ViewCubeShape.Car, view.Cube.Shape, "the chosen car stays at Christmas");
            var back = Preferences.Load();
            Assert.True(back.ViewCubeChosen && back.ViewCube == "Car", "and in the preferences file");

            // Files from before: no ViewCubeChosen in them.
            System.IO.File.WriteAllText(scratch.File, "{\"ViewCube\":\"Car\"}");
            var old = Preferences.Load();
            Assert.False(old.ViewCubeChosen, "an old file reads as not chosen");
            Assert.Equal(ViewCubeShape.Sleigh, ViewCubeShapes.Shown(old.ViewCube, old.ViewCubeChosen), "its car gives way to the sleigh");
            System.IO.File.WriteAllText(scratch.File, "{\"ViewCube\":\"Rocket\"}");
            old = Preferences.Load();
            Assert.Equal(ViewCubeShape.Rocket, ViewCubeShapes.Shown(old.ViewCube, old.ViewCubeChosen), "an old file's rocket stays");
        }
        finally { Season.TodayOverride = was; }
    }

    /// <summary>A scratch preferences file for a test, and the user's own again when it is over.</summary>
    private sealed class Scratch : IDisposable
    {
        public string File { get; } = Path.Combine(Path.GetTempPath(), $"tarazed_prefs_{Guid.NewGuid():N}.json");
        public Scratch() { Preferences.FileOverride = File; }
        public void Dispose() { Preferences.FileOverride = null; try { System.IO.File.Delete(File); } catch (IOException) { } }
    }

    /// <summary>A cube on its own in an 800 x 600 view, as the 3D view draws it; a frame, and a click at a place.</summary>
    private sealed class Corner
    {
        public readonly Ui Ui = new(new AddonWorkspaceTests.NoPainter(), Theme.Light);
        public readonly ViewCamera Cam = new();
        public readonly ViewCube Cube = new();
        public readonly Rect Area = new(0, 0, 800, 600);
        public ViewCubeAction Did;
        public Vec2f Centre => new(Area.Right - 78, Area.Y + 80);
        public void Frame(Action? input = null)
        {
            Ui.In.BeginFrame(); Ui.In.Time += 0.016;
            input?.Invoke();
            Ui.BeginFrame(); Did = Cube.Draw(Ui, Cam, Area); Ui.EndFrame();
        }
        /// <summary>The pointer moved to a place and clicked there: the view it asks for (null when the click is on nothing).</summary>
        public Vec3d? Click(Vec2f at)
        {
            Frame(() => Ui.In.Mouse = at);
            Frame();
            Frame(() => { Ui.In.Pressed[0] = true; Ui.In.Down[0] = true; });
            Frame(() => { Ui.In.Down[0] = false; Ui.In.Released[0] = true; });
            var eye = Did.EyeDir;
            Frame();
            return eye;
        }
        /// <summary>Where a point of the cube's own space (half-size 1) is drawn, by the cube's own perspective.</summary>
        public Vec2f Where(Vec3d p, float halfSize)
        {
            double x = Vec3d.Dot(p, Cam.Right), y = Vec3d.Dot(p, Cam.Up), z = Vec3d.Dot(p, Cam.Back);
            double s = ViewCube.EyeDistance / (ViewCube.EyeDistance - z);
            return new Vec2f(Centre.X + (float)(x * s) * halfSize, Centre.Y - (float)(y * s) * halfSize);
        }
    }

    private static string Place(Vec3d? eye) => eye is { } e ? ViewCubeRaster.ViewName(ViewCubeRaster.Snap26(e)) : "nothing";

    [Test]
    public static void TheDefaultIsTheCarAndThePreferenceIsKept()
    {
        using var scratch = new Scratch();
        var fresh = new Preferences();
        Assert.Equal("Car", fresh.ViewCube, "a new installation shows the car");
        Assert.True(fresh.ViewCubeBoxOnHover, "and the box comes up under the pointer");
        Assert.Equal(ViewCubeShape.Car, new ViewCube().Shape, "a cube on its own is the car too");
        Assert.Equal(11, ViewCubeShapes.All.Length, "eleven shapes are offered (the sleigh the eleventh)");
        Assert.Equal(ViewCubeShape.Car, ViewCubeShapes.Parse("no such thing"), "a name that is none of them counts as the car");

        var ui = new Ui(new AddonWorkspaceTests.NoPainter(), Theme.Light);
        using var session = new TarazedCad.Core.Session.CadSession(TarazedCad.Core.Session.KernelFactory.CreateMeshKernel());
        var view = new View3DEditor(null, new RoutePipeDialogTests.NoGpu());
        var wb = new Workbench(session, ui, new AddonWorkspaceTests.NoPlatform(), view);
        var screen = new Rect(0, 0, 1440, 900);
        void Frame() { ui.In.BeginFrame(); ui.In.Time += 0.016; ui.BeginFrame(); wb.Frame(screen); ui.EndFrame(); }
        Frame(); Frame();
        Assert.Equal(ViewCubeShape.Car, view.Cube.Shape, "the 3D view's corner shows the car");

        // The operator a script or the Preferences list calls: the shape by its name in any case; kept in the file.
        Assert.True(wb.Call("prefs.view_cube", new() { ["shape"] = "plane" }));
        Assert.Equal("Plane", wb.Prefs.ViewCube);
        Assert.True(wb.Prefs.ViewCubeBoxOnHover, "the box under the pointer is left as it was when only the shape is given");
        Frame();
        Assert.Equal(ViewCubeShape.Plane, view.Cube.Shape, "the corner follows the preference");
        Assert.True(wb.Call("prefs.view_cube", new() { ["box_on_hover"] = false }));
        Assert.Equal("Plane", wb.Prefs.ViewCube, "the shape is left as it was when only the box is given");
        Frame();
        Assert.False(view.Cube.BoxOnHover);
        // A restart: the preferences read again from the file.
        var again = Preferences.Load();
        Assert.Equal("Plane", again.ViewCube, "the shape survives a restart");
        Assert.False(again.ViewCubeBoxOnHover, "and so does the box under the pointer");
        // A wrong name is refused in a sentence that lists the shapes, and changes nothing.
        Assert.False(wb.Call("prefs.view_cube", new() { ["shape"] = "tank" }));
        Assert.Equal("Plane", wb.Prefs.ViewCube);
        foreach (var (shape, name) in ViewCubeShapes.All)
        {
            Assert.True(wb.Call("prefs.view_cube", new() { ["shape"] = name.ToUpperInvariant() }), name);
            Frame();
            Assert.Equal(shape, view.Cube.Shape, name);
        }
    }

    /// <summary>
    /// With the box coming up under the pointer, a click anywhere on it asks for the same view as a click at the same
    /// place of the box alone, for every shape: all 26 places (6 faces, 12 edges, 8 corners), from several directions.
    /// The shapes are drawn larger than the box alone, so "the same place" is the same number of half-sizes from the centre.
    /// </summary>
    [Test]
    public static void TheBoxRoundAShapeGivesTheSame26ViewsAsTheBoxAlone()
    {
        var eyes = new[] { new Vec3d(1, -1, 0.8), new Vec3d(-1, 1, 0.8), new Vec3d(1, 1, -0.8), new Vec3d(-1, -1, -0.8), new Vec3d(0, -1, 0), new Vec3d(0, 0, 1), new Vec3d(-1, 0, 0) };
        var alone = new Corner(); alone.Cube.Shape = ViewCubeShape.Box;
        // Places to click, in half-sizes from the centre: a grid across the whole cube and a little past it.
        var offsets = new List<Vec2f>();
        for (double y = -1.9; y <= 1.9; y += 0.19) for (double x = -1.9; x <= 1.9; x += 0.19) offsets.Add(new Vec2f((float)x, (float)y));
        var asked = new Dictionary<(int Eye, int Offset), string>();
        var seen = new HashSet<string>();
        for (int e = 0; e < eyes.Length; e++)
        {
            alone.Cam.Rotation = ViewCube.RotationFor(eyes[e]);
            for (int o = 0; o < offsets.Count; o++)
            {
                var place = Place(alone.Click(alone.Centre + offsets[o] * 31f));
                asked[(e, o)] = place;
                if (place != "nothing") seen.Add(place);
            }
        }
        Assert.Equal(26, seen.Count, $"the box alone was clicked at all 26 places: {string.Join(", ", seen.OrderBy(s => s))}");
        foreach (var (shape, name) in ViewCubeShapes.All)
        {
            if (shape == ViewCubeShape.Box) continue;
            var c = new Corner(); c.Cube.Shape = shape; c.Cube.BoxOnHover = true;
            for (int e = 0; e < eyes.Length; e++)
            {
                c.Cam.Rotation = ViewCube.RotationFor(eyes[e]);
                for (int o = 0; o < offsets.Count; o++)
                {
                    var place = Place(c.Click(c.Centre + offsets[o] * ViewCube.ShapeHalfSize));
                    Assert.Equal(asked[(e, o)], place, $"{name}, seen from ({eyes[e].X}, {eyes[e].Y}, {eyes[e].Z}), a click {offsets[o].X:F2}, {offsets[o].Y:F2} half-sizes from the centre");
                }
            }
        }
    }

    /// <summary>The box round a shape is there only while the pointer is over the corner: it fades in, and out again.</summary>
    [Test]
    public static void TheBoxShowsOnlyWhileThePointerIsOverTheCorner()
    {
        var c = new Corner();
        Assert.Equal(ViewCubeShape.Car, c.Cube.Shape);
        var away = new Vec2f(200, 400);
        c.Frame(() => c.Ui.In.Mouse = away); c.Frame(); c.Frame();
        Assert.Equal(0f, c.Cube.BoxShown, "the pointer is elsewhere: the car alone");
        Assert.False(c.Cube.Animating);
        // The pointer comes over the car: the box is on its way at once (and can be clicked at once), fully there soon.
        c.Frame(() => c.Ui.In.Mouse = c.Centre); c.Frame();
        Assert.True(c.Cube.BoxShown > 0 && c.Cube.BoxShown < 1, $"the box fades in: {c.Cube.BoxShown}");
        Assert.True(c.Cube.Animating, "and asks to be drawn again while it does");
        Assert.True(c.Cube.HoverView != null, "the place under the pointer is already named");
        for (int i = 0; i < 12; i++) c.Frame();
        Assert.Equal(1f, c.Cube.BoxShown, "the box is fully shown");
        Assert.False(c.Cube.Animating);
        // Over the corner but beside the box (near the home button): the box stays.
        c.Frame(() => c.Ui.In.Mouse = c.Centre + new Vec2f(-70, -70)); c.Frame();
        Assert.Equal(1f, c.Cube.BoxShown, "anywhere over the corner keeps the box");
        // The pointer leaves: it fades away.
        c.Frame(() => c.Ui.In.Mouse = away); c.Frame();
        Assert.True(c.Cube.BoxShown < 1, "the box fades out");
        for (int i = 0; i < 12; i++) c.Frame();
        Assert.Equal(0f, c.Cube.BoxShown, "the car alone again");
        Assert.True(c.Cube.HoverView == null);

        // Switched off, or the box alone: nothing ever comes up.
        c.Cube.BoxOnHover = false;
        c.Frame(() => c.Ui.In.Mouse = c.Centre); for (int i = 0; i < 12; i++) c.Frame();
        Assert.Equal(0f, c.Cube.BoxShown, "switched off: no box");
        c.Cube.BoxOnHover = true; c.Cube.Shape = ViewCubeShape.Box;
        for (int i = 0; i < 12; i++) c.Frame();
        Assert.Equal(0f, c.Cube.BoxShown, "the box alone has no box round it");
        Assert.False(c.Cube.Animating);
    }

    /// <summary>
    /// With the box switched off, a click on the car goes by which way the clicked part faces: the nose looks from the
    /// front, the roof from the top, a side from that side, the sloping screen from between front and top; a click
    /// beside the car asks for nothing.
    /// </summary>
    [Test]
    public static void WithTheBoxOffAClickGoesByTheWayTheClickedPartFaces()
    {
        var c = new Corner(); c.Cube.Shape = ViewCubeShape.Car; c.Cube.BoxOnHover = false;
        float hs = ViewCube.ShapeHalfSize;
        // From the home view (front, right, top): the nose, the roof, the right side, the screen.
        c.Cam.Rotation = ViewCamera.IsoRotation();
        Assert.Equal("Front", Place(c.Click(c.Where(new Vec3d(0, -0.96, -0.68), hs))), "the nose (under the lamps)");
        c.Frame(() => c.Ui.In.Mouse = c.Where(new Vec3d(0, -0.96, -0.68), hs)); c.Frame();
        Assert.Equal("Front", c.Cube.HoverView, "the hint names the view under the pointer");
        Assert.Equal(0f, c.Cube.BoxShown, "no box comes up");
        Assert.Equal("Top", Place(c.Click(c.Where(new Vec3d(0, 0.15, 0.42), hs))), "the roof");
        Assert.Equal("Right", Place(c.Click(c.Where(new Vec3d(0.62, 0.0, -0.50), hs))), "the right side");
        Assert.Equal("Top Front", Place(c.Click(c.Where(new Vec3d(0, -0.33, 0.03), hs))), "the sloping screen");
        Assert.Equal("nothing", Place(c.Click(c.Centre + new Vec2f(0, -1.5f * hs))), "above the car there is nothing to click");
        // From the back left: the tail and the left side.
        c.Cam.Rotation = ViewCube.RotationFor(new Vec3d(-1, 1, 0.8));
        Assert.Equal("Back", Place(c.Click(c.Where(new Vec3d(0, 0.96, -0.68), hs))), "the tail");
        Assert.Equal("Left", Place(c.Click(c.Where(new Vec3d(-0.62, 0.0, -0.50), hs))), "the left side");
        // Every shape can be clicked somewhere from the home view, and what it asks for is one of the 26 places.
        c.Cam.Rotation = ViewCamera.IsoRotation();
        foreach (var (shape, name) in ViewCubeShapes.All)
        {
            if (shape == ViewCubeShape.Box) continue;
            c.Cube.Shape = shape;
            int hits = 0;
            for (float y = -1.2f; y <= 1.2f; y += 0.2f)
                for (float x = -1.2f; x <= 1.2f; x += 0.2f)
                    if (c.Click(c.Centre + new Vec2f(x, y) * hs) is { } eye) { hits++; Assert.True(Place(eye).Length > 0, name); }
            Assert.True(hits >= 5, $"{name} can be clicked: {hits} of the places tried are on it");
        }
    }

    /// <summary>
    /// While the view turns a picture of the shape is made every frame, so those are made quickly (the plain size, two
    /// samples a pixel); the fine one is made once the view has stood still for 0.15 s, and until then the corner asks
    /// to be drawn again. The quick picture shows the same thing: nearly the same pixels are covered.
    /// </summary>
    [Test]
    public static void WhileTheViewTurnsThePictureIsQuickAndFineAgainWhenItStands()
    {
        var c = new Corner();
        c.Frame(); c.Frame();
        Assert.False(c.Cube.QuickPicture, "the first picture of a shape is the fine one");
        Assert.False(c.Cube.Animating, "and nothing more is asked for");
        for (int k = 1; k <= 3; k++)
        {
            c.Cam.Rotation = ViewCube.RotationFor(new Vec3d(1, -1 + 0.2 * k, 0.6));
            c.Frame();
            Assert.True(c.Cube.QuickPicture, "the view turned: a quick picture");
            Assert.True(c.Cube.Animating, "and another frame is asked for");
        }
        int frames = 0;
        while (c.Cube.QuickPicture && frames < 40) { c.Frame(); frames++; }
        Assert.True(frames >= 9 && frames <= 11, $"the fine picture comes after the view has stood still 0.15 s: {frames} frames of 16 ms");
        Assert.False(c.Cube.Animating, "then the corner is at rest");
        c.Frame();
        Assert.False(c.Cube.QuickPicture);
        // The box alone has no picture and never asks.
        c.Cube.Shape = ViewCubeShape.Box;
        c.Cam.Rotation = ViewCube.RotationFor(new Vec3d(1, -1, 0.6)); c.Frame();
        Assert.False(c.Cube.Animating, "the box alone asks for nothing");

        foreach (var (shape, name) in ViewCubeShapes.All)
        {
            var rot = ViewCamera.IsoRotation(); var m = ViewCubeShapes.Mesh(shape);
            int n = ViewCube.PictureSize;
            var fine = ViewCubeRaster.Render(m, rot.Rotate(Vec3d.UnitX), rot.Rotate(Vec3d.UnitY), rot.Rotate(Vec3d.UnitZ), n, ViewCube.ShapeHalfSize, ViewCube.EyeDistance);
            var quick = ViewCubeRaster.Render(m, rot.Rotate(Vec3d.UnitX), rot.Rotate(Vec3d.UnitY), rot.Rotate(Vec3d.UnitZ), n, ViewCube.ShapeHalfSize, ViewCube.EyeDistance, 2);
            int a = 0, b = 0, differ = 0;
            for (int i = 3; i < fine.Length; i += 4) { if (fine[i] > 128) a++; if (quick[i] > 128) b++; if ((fine[i] > 128) != (quick[i] > 128)) differ++; }
            // (Thin parts, a rotor blade or a skid a pixel wide, come out a little fainter with fewer samples: up to one pixel in twenty.)
            Assert.True(differ <= a * 0.05, $"{name}: the quick picture covers the same pixels as the fine one ({a} and {b}, {differ} differ)");
        }
    }

    /// <summary>
    /// A flat face is two triangles; the samples that fall exactly on the line they share must belong to one of them,
    /// or a thin line shows across the face. The plain block seen straight at each of its faces, at the corner's size
    /// and four times as large, quick and fine: the middle of the face is one colour all over.
    /// </summary>
    [Test]
    public static void AFlatFaceSeenStraightOnHasNoLineAcrossIt()
    {
        var m = ViewCubeShapes.Mesh(ViewCubeShape.Box);
        foreach (var eye in new[] { new Vec3d(1, 0, 0), new Vec3d(-1, 0, 0), new Vec3d(0, 1, 0), new Vec3d(0, -1, 0), new Vec3d(0, 0, 1), new Vec3d(0, 0, -1) })
            foreach (var (times, samples) in new[] { (1, 0), (1, 2), (4, 0), (2, 3) })
            {
                var rot = ViewCube.RotationFor(eye);
                int n = ViewCube.PictureSize * times;
                var px = ViewCubeRaster.Render(m, rot.Rotate(Vec3d.UnitX), rot.Rotate(Vec3d.UnitY), rot.Rotate(Vec3d.UnitZ), n, ViewCube.ShapeHalfSize * times, ViewCube.EyeDistance, samples);
                int c = (n / 2 * n + n / 2 + 3) * 4, reach = (int)(ViewCube.ShapeHalfSize * times * 0.8), other = 0;
                Assert.Equal(255, (int)px[c + 3], "the face covers the middle of the picture");
                for (int y = n / 2 - reach; y <= n / 2 + reach; y++)
                    for (int x = n / 2 - reach; x <= n / 2 + reach; x++)
                    {
                        int i = (y * n + x) * 4;
                        if (px[i] != px[c] || px[i + 1] != px[c + 1] || px[i + 2] != px[c + 2] || px[i + 3] != 255) other++;
                    }
                Assert.Equal(0, other, $"from ({eye.X}, {eye.Y}, {eye.Z}), {times} times the size, {(samples == 0 ? "the usual" : samples.ToString())} samples: pixels of the face that are not its colour");
            }
    }

    /// <summary>
    /// The rest of what the corner does, on every shape and with the box under the pointer on and off: a drag on the
    /// shape orbits and is not taken for a click, a drag on the ring turns about the vertical only, the home button
    /// asks for the home view, and, looking straight at the front, the arrow on the right steps to the Right view and
    /// the roll arrow keeps the view direction.
    /// </summary>
    [Test]
    public static void DragRingArrowsAndHomeWorkOnEveryShape()
    {
        foreach (var (shape, name) in ViewCubeShapes.All)
            foreach (bool onHover in new[] { true, false })
            {
                string what = $"{name}, box under the pointer {(onHover ? "on" : "off")}";
                var c = new Corner(); c.Cube.Shape = shape; c.Cube.BoxOnHover = onHover;
                float hs = shape == ViewCubeShape.Box ? 31 : ViewCube.ShapeHalfSize;
                // A drag from the middle of the shape: an orbit by the pointer's travel, and no view asked for at the end.
                c.Frame(() => c.Ui.In.Mouse = c.Centre); c.Frame();
                c.Frame(() => { c.Ui.In.Pressed[0] = true; c.Ui.In.Down[0] = true; });
                Vec2f? orbit = null;
                for (int k = 1; k <= 4; k++)
                {
                    c.Frame(() => { c.Ui.In.Down[0] = true; c.Ui.In.Mouse = c.Centre + new Vec2f(3 * k, 2 * k); c.Ui.In.MouseDelta = new Vec2f(3, 2); });
                    orbit ??= c.Did.Orbit;
                }
                Assert.True(orbit is { X: 3, Y: 2 }, $"{what}: a drag on it orbits by the pointer's travel");
                c.Frame(() => { c.Ui.In.Down[0] = false; c.Ui.In.Released[0] = true; });
                Assert.True(c.Did.EyeDir is null && !c.Did.Home, $"{what}: a drag is not taken for a click");
                c.Frame();

                // The ring under it, at its front: a drag turns about the vertical only.
                var ring = c.Where(new Vec3d(0, -1.75, -1), hs);
                c.Frame(() => c.Ui.In.Mouse = ring); c.Frame();
                c.Frame(() => { c.Ui.In.Pressed[0] = true; c.Ui.In.Down[0] = true; });
                orbit = null;
                for (int k = 1; k <= 4; k++)
                {
                    c.Frame(() => { c.Ui.In.Down[0] = true; c.Ui.In.Mouse = ring + new Vec2f(3 * k, 2 * k); c.Ui.In.MouseDelta = new Vec2f(3, 2); });
                    orbit ??= c.Did.Orbit;
                }
                Assert.True(orbit is { X: 3, Y: 0 }, $"{what}: a drag on the ring turns about the vertical only");
                c.Frame(() => { c.Ui.In.Down[0] = false; c.Ui.In.Released[0] = true; });
                c.Frame();

                // The home button, up and to the left of it.
                var homeAt = new Vec2f(c.Centre.X - hs * 1.7f, c.Centre.Y - hs * 1.7f);
                bool home = false;
                c.Frame(() => c.Ui.In.Mouse = homeAt); c.Frame();
                c.Frame(() => { c.Ui.In.Pressed[0] = true; c.Ui.In.Down[0] = true; }); home |= c.Did.Home;
                c.Frame(() => { c.Ui.In.Down[0] = false; c.Ui.In.Released[0] = true; }); home |= c.Did.Home;
                c.Frame();
                Assert.True(home, $"{what}: the home button asks for the home view");

                // Straight at the front: the arrow on the right steps to the Right view, upright.
                c.Cam.Rotation = ViewCube.RotationFor(new Vec3d(0, -1, 0));
                Quatd? turned = null;
                void ClickAt(Vec2f at)
                {
                    turned = null;
                    c.Frame(() => c.Ui.In.Mouse = at); c.Frame();
                    c.Frame(() => { c.Ui.In.Pressed[0] = true; c.Ui.In.Down[0] = true; }); turned ??= c.Did.Rotation;
                    c.Frame(() => { c.Ui.In.Down[0] = false; c.Ui.In.Released[0] = true; }); turned ??= c.Did.Rotation;
                    c.Frame();
                }
                ClickAt(new Vec2f(c.Centre.X + hs * 1.62f - 5, c.Centre.Y));
                Assert.True(turned is not null, $"{what}: the arrow on the right is there when looking straight at the front");
                Assert.True((turned!.Value.Rotate(Vec3d.UnitZ) - new Vec3d(1, 0, 0)).Length < 1e-6, $"{what}: it steps to the Right view");
                Assert.True((turned.Value.Rotate(Vec3d.UnitY) - new Vec3d(0, 0, 1)).Length < 1e-6, $"{what}: and keeps the top upward");
                // The roll arrow by the top right corner: the same view direction, turned a quarter.
                ClickAt(new Vec2f(c.Centre.X + hs * 1.62f, c.Centre.Y - hs * 1.02f));
                Assert.True(turned is not null, $"{what}: the roll arrow is there too");
                Assert.True((turned!.Value.Rotate(Vec3d.UnitZ) - new Vec3d(0, -1, 0)).Length < 1e-6, $"{what}: a roll keeps the view direction");
                Assert.True(Math.Abs(Vec3d.Dot(turned.Value.Rotate(Vec3d.UnitY), new Vec3d(0, 0, 1))) < 1e-6, $"{what}: and turns the view a quarter");
            }
    }

    /// <summary>Every shape is a small model that fits the cube, stands the right way up, and draws something from every side.</summary>
    [Test]
    public static void EveryShapeFitsTheCubeAndDrawsFromEverySide()
    {
        foreach (var (shape, name) in ViewCubeShapes.All)
        {
            var m = ViewCubeShapes.Mesh(shape);
            Assert.True(m.Triangles >= 12 && m.Triangles <= 1500, $"{name}: {m.Triangles} triangles (a small model)");
            double far = m.P.Max(p => Math.Max(Math.Abs(p.X), Math.Max(Math.Abs(p.Y), Math.Abs(p.Z))));
            Assert.True(far <= 1.0 + 1e-9, $"{name} stays inside the cube: {far}");
            if (shape == ViewCubeShape.Box) continue;
            // Its nose is to the front: it reaches further to the front (−Y) or stands on the cube's floor.
            Assert.True(m.P.Min(p => p.Y) < -0.9 || m.P.Min(p => p.Z) < -0.9, $"{name} reaches the front or stands on the floor");
            foreach (var eye in new[] { new Vec3d(1, -1, 0.8), new Vec3d(0, -1, 0), new Vec3d(0, 0, 1), new Vec3d(1, 0, 0), new Vec3d(0, 1, 0), new Vec3d(0, 0, -1), new Vec3d(-1, 0, 0) })
            {
                var rot = ViewCube.RotationFor(eye);
                var px = ViewCubeRaster.Render(m, rot.Rotate(Vec3d.UnitX), rot.Rotate(Vec3d.UnitY), rot.Rotate(Vec3d.UnitZ), ViewCube.PictureSize, ViewCube.ShapeHalfSize, ViewCube.EyeDistance);
                int covered = 0, edge = 0, n = ViewCube.PictureSize;
                for (int i = 3; i < px.Length; i += 4) if (px[i] > 128) covered++;
                for (int i = 0; i < n; i++) { if (px[i * 4 + 3] != 0 || px[((n - 1) * n + i) * 4 + 3] != 0 || px[(i * n) * 4 + 3] != 0 || px[(i * n + n - 1) * 4 + 3] != 0) edge++; }
                Assert.True(covered > 250, $"{name} from ({eye.X}, {eye.Y}, {eye.Z}) covers {covered} pixels");
                Assert.Equal(0, edge, $"{name} from ({eye.X}, {eye.Y}, {eye.Z}) is not cut off by its picture's edge");
            }
        }
    }

    /// <summary>Preferences > View Cube: a click on a shape's picture chooses it, and the checkbox switches the box under the pointer.</summary>
    [Test]
    public static void ThePreferencesListChoosesTheShape()
    {
        using var scratch = new Scratch();
        var painter = new AddonWorkspaceTests.NoPainter { Said = new List<string>() };
        var ui = new Ui(painter, Theme.Light);
        using var session = new TarazedCad.Core.Session.CadSession(TarazedCad.Core.Session.KernelFactory.CreateMeshKernel());
        var view = new View3DEditor(null, new RoutePipeDialogTests.NoGpu());
        var wb = new Workbench(session, ui, new AddonWorkspaceTests.NoPlatform(), view);
        var screen = new Rect(0, 0, 1440, 1800);
        void Frame(Action? input = null) { painter.Said!.Clear(); ui.In.BeginFrame(); ui.In.Time += 0.016; input?.Invoke(); ui.BeginFrame(); wb.Frame(screen); ui.EndFrame(); }
        void Click(string what)
        {
            Assert.True(TarazedCad.UI.Editors.ViewCubeUi.Drawn.TryGetValue(what, out var r), $"\"{what}\" is drawn: {string.Join(", ", TarazedCad.UI.Editors.ViewCubeUi.Drawn.Keys)}");
            Frame(() => ui.In.Mouse = new Vec2f(r.X + 12, r.CenterY));
            Frame(() => { ui.In.Pressed[0] = true; ui.In.Down[0] = true; });
            Frame(() => { ui.In.Down[0] = false; ui.In.Released[0] = true; });
            Frame(); Frame();
        }
        Frame(); Frame();
        wb.ShowDocumentSettings("viewcube");
        Frame(); Frame(); Frame();
        foreach (var (_, name) in ViewCubeShapes.All) Assert.True(painter.Said!.Contains(name) || TarazedCad.UI.Editors.ViewCubeUi.Drawn.ContainsKey("shape:" + name), $"{name} is in the list");
        Assert.Equal(11, TarazedCad.UI.Editors.ViewCubeUi.Drawn.Keys.Count(k => k.StartsWith("shape:")), "eleven shapes are listed");
        Click("shape:Boat");
        Assert.Equal("Boat", wb.Prefs.ViewCube, "a click on the boat's picture chooses the boat");
        Assert.Equal(ViewCubeShape.Boat, view.Cube.Shape);
        Assert.Equal("Boat", Preferences.Load().ViewCube, "and it is kept");
        Click("box-on-hover");
        Assert.False(wb.Prefs.ViewCubeBoxOnHover, "the checkbox switches the box under the pointer off");
        Click("box-on-hover");
        Assert.True(wb.Prefs.ViewCubeBoxOnHover, "and on again");
        Click("shape:Box");
        Assert.Equal("Box", wb.Prefs.ViewCube);
        Click("shape:Car");
        Assert.Equal("Car", wb.Prefs.ViewCube);
    }
}
