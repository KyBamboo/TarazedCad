using System.Text.Json;
using TarazedCad.Core.Registry;
using TarazedCad.Core.Charts;
using TarazedCad.Core.Ops;
using TarazedCad.Core.Session;
using TarazedCad.Mathematics;
using TarazedCad.Testing;
using TarazedCad.UI.Screen;
using TarazedCad.UI.Toolkit;

/// <summary>
/// The Welcome dialog (Help > Welcome, and by itself when a host asks for it at start-up) and the About dialog made
/// simple: a few plain lines, with what a bug report needs behind a Details button.
/// </summary>
public static class WelcomeAboutTests
{
    private static (Workbench Wb, Ui Ui, CadSession Session, Action<Action?> Frame, Action<float, float> Click) Make()
    {
        var ui = new Ui(new AddonWorkspaceTests.NoPainter(), Theme.Light);
        var session = new CadSession(KernelFactory.CreateMeshKernel());
        var wb = new Workbench(session, ui, new AddonWorkspaceTests.NoPlatform());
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
        void Click(float x, float y)
        {
            Frame(() => { ui.In.Mouse = new Vec2f(x, y); });
            Frame(() => { ui.In.Pressed[0] = true; ui.In.Down[0] = true; });
            Frame(() => { ui.In.Down[0] = false; ui.In.Released[0] = true; });
            Frame(null);
        }
        return (wb, ui, session, Frame, Click);
    }

    [Test]
    public static void ADefaultWorkbenchShowsNoWelcomeAndTheCommandOpensIt()
    {
        var (wb, _, session, frame, _) = Make();
        using var _s = session;
        frame(null); frame(null);
        Assert.False(wb.WelcomeOpen, "nothing shows by itself: only a host that asks gets the Welcome dialog at start-up");
        Assert.True(wb.Call("wm.welcome"), "Help > Welcome");
        frame(null);
        Assert.True(wb.WelcomeOpen, "wm.welcome opens it");
        var lines = wb.WelcomeLines();
        Assert.Equal("Free and easy 3D CAD.", lines[0]);
        Assert.True(lines[1].Contains("Kyle Tucker") && lines[1].Contains("Free to use, commercial too; open source"), lines[1]);
        Assert.Equal(3, lines.Count, "the desktop adds no line of its own");
        // A host says one more line and that fingers are in use: both show.
        PlatformLimits.WelcomeLine = "It runs right here."; PlatformLimits.Touch = true;
        try
        {
            Assert.Equal(4, wb.WelcomeLines().Count);
            frame(null);   // and it draws with them
        }
        finally { PlatformLimits.WelcomeLine = null; PlatformLimits.Touch = false; }
        // Escape closes it.
        frame(() => wb.Ui.In.Keys.Add(new KeyPress("Escape", Mods.None, false)));
        frame(null);
        Assert.False(wb.WelcomeOpen, "Escape closes it");
    }

    [Test]
    public static void ASampleRowOpensThatSample()
    {
        if (TarazedCad.Core.Ops.SampleLibrary.Directory == null) return;   // running outside the repository / package
        var (wb, _, session, frame, _) = Make();
        using var _s = session;
        wb.Call("wm.welcome");
        frame(null);
        Assert.Equal(0, session.Doc.Features.Count);
        wb.WelcomeOpenSample("fillets.apxs");   // what a click on the row calls
        Assert.False(wb.WelcomeOpen, "the dialog goes");
        for (int i = 0; i < 4; i++) frame(null);   // the busy message is shown for a frame, then the sample is built
        Assert.True(session.Doc.Features.Count > 0, "the sample was built");
        Assert.True(session.State.Bodies.Count > 0, "and has a body");
    }

    /// <summary>
    /// The samples the dialog offers: the twenty-two, in the order a newcomer should meet them, each under a short name
    /// taken from its first line; and the dialog still draws with that many rows.
    /// </summary>
    [Test]
    public static void TheSamplesComeInOrderUnderShortNames()
    {
        if (TarazedCad.Core.Ops.SampleLibrary.Directory == null) return;   // running outside the repository / package
        var want = new[] { "Rocket", "Chair", "Desk", "House", "Airplane", "Satellite", "Boat", "Flashlight", "Vise", "Pillow block", "Flange", "Bracket", "Swing arm", "Tilting stand", "Hinged box", "Tool tray", "Board case", "Polyhedra", "Pipe flow", "Car in a wind tunnel", "Enclosure airflow", "Fillets" };
        var got = TarazedCad.Core.Ops.SampleLibrary.InOrder().Select(TarazedCad.Core.Ops.SampleLibrary.ShortName).ToList();
        Assert.Equal(string.Join(", ", want), string.Join(", ", got));
        var (wb, _, session, frame, _) = Make();
        using var _s = session;
        wb.Call("wm.welcome");
        for (int i = 0; i < 3; i++) frame(null);
        Assert.True(wb.WelcomeOpen, "the dialog stays open with twenty-two samples");
    }

    /// <summary>The words the Welcome dialog draws in a frame, with a painter that keeps them.</summary>
    private static (Workbench Wb, CadSession Session, Action<Action?> Frame, Action<float, float> Click, List<string> Said) MakeHearing(float width = 1440, float height = 900)
    {
        var painter = new AddonWorkspaceTests.NoPainter { Said = new List<string>() };
        var ui = new Ui(painter, Theme.Light);
        var session = new CadSession(KernelFactory.CreateMeshKernel());
        var wb = new Workbench(session, ui, new AddonWorkspaceTests.NoPlatform());
        var screen = new Rect(0, 0, width, height);
        void Frame(Action? input = null)
        {
            painter.Said!.Clear();
            ui.In.BeginFrame();
            ui.In.Time += 0.016;
            input?.Invoke();
            ui.BeginFrame();
            wb.Frame(screen);
            ui.EndFrame();
        }
        void Click(float x, float y)
        {
            Frame(() => { ui.In.Mouse = new Vec2f(x, y); });
            Frame(() => { ui.In.Pressed[0] = true; ui.In.Down[0] = true; });
            Frame(() => { ui.In.Down[0] = false; ui.In.Released[0] = true; });
            Frame(null);
        }
        return (wb, session, Frame, Click, painter.Said!);
    }

    /// <summary>
    /// The dialog has two faces. The front: New Design, Open a File, the two featured samples (Rocket, Airplane),
    /// "More examples" and "Try our games". "More examples" turns it to the other: a small Back, the heading
    /// "Examples" and every sample; the dialog is taller for it, and Back (or Escape) turns it to the front again.
    /// It always opens on the front. Nowhere does it explain moving the view any more.
    /// </summary>
    [Test]
    public static void TheFrontShowsTwoSamplesMoreAndGamesAndMoreShowsThemAll()
    {
        if (TarazedCad.Core.Ops.SampleLibrary.Directory == null) return;   // running outside the repository / package
        Assert.Equal("rocket, airplane", string.Join(", ", TarazedCad.Core.Ops.SampleLibrary.Featured));
        Assert.Equal("rocket.apxs, airplane.apxs", string.Join(", ", TarazedCad.Core.Ops.SampleLibrary.FeaturedNames()));
        var (wb, session, frame, click, said) = MakeHearing();
        using var _s = session;
        int all = TarazedCad.Core.Ops.SampleLibrary.Names().Count;
        Assert.Equal(22, all);
        wb.Call("wm.welcome");
        frame(null); frame(null);
        Assert.True(wb.WelcomeOpen && !wb.WelcomeShowsExamples, "it opens on the front");
        var front = wb.WelcomeButtons.Keys.ToList();
        Assert.Equal("welcome.new, welcome.open, welcome.sample.rocket.apxs, welcome.sample.airplane.apxs, welcome.more, welcome.games, welcome.support, welcome.source, welcome.close", string.Join(", ", front));
        foreach (var word in new[] { "New Design", "Open a File...", "Or start from a sample", "Rocket", "Airplane", "More examples", "Try our games", "Close" })
            Assert.True(said.Contains(word), $"the front says \"{word}\": {string.Join(" | ", said)}");
        Assert.False(said.Contains("Chair") || said.Contains("Examples") || said.Contains("Back"), "and no other sample, nor the other face's words");
        // The three sample buttons stand in one row; the games button is one wide button under them; all on the dialog.
        var (rocket, airplane, more, games) = (wb.WelcomeButtons["welcome.sample.rocket.apxs"], wb.WelcomeButtons["welcome.sample.airplane.apxs"], wb.WelcomeButtons["welcome.more"], wb.WelcomeButtons["welcome.games"]);
        Assert.True(rocket.Y == airplane.Y && airplane.Y == more.Y && rocket.Right < airplane.X && airplane.Right < more.X, "one row of three");
        Assert.True(games.Y > more.Bottom && games.W > 3 * more.W && games.X == rocket.X, "the games button is wide, under them");
        var frontRect = wb.WelcomeRect;
        foreach (var b in wb.WelcomeButtons.Values) Assert.True(b.Y >= frontRect.Y && b.Bottom <= frontRect.Bottom && b.X >= frontRect.X && b.Right <= frontRect.Right, "every button is on the dialog");
        float footFromBottom = frontRect.Bottom - wb.WelcomeButtons["welcome.close"].Y;

        // More examples: the other face.
        click(more.CenterX, more.CenterY);
        Assert.True(wb.WelcomeOpen && wb.WelcomeShowsExamples, "More examples turns the dialog over");
        frame(null);
        var back = wb.WelcomeButtons.Keys.ToList();
        Assert.Equal(all, back.Count(k => k.StartsWith("welcome.sample.")));
        Assert.Equal("welcome.back", back[0]);
        Assert.False(back.Contains("welcome.new") || back.Contains("welcome.open") || back.Contains("welcome.more") || back.Contains("welcome.games"), "the front's buttons are not on this face");
        Assert.True(back.Contains("welcome.support") && back.Contains("welcome.source") && back.Contains("welcome.close"), "the foot is on both");
        Assert.True(said.Contains("Examples") && said.Contains("Back") && said.Contains("Chair") && said.Contains("Tool tray") && said.Contains("Fillets"), string.Join(" | ", said));
        var backRect = wb.WelcomeRect;
        Assert.True(backRect.H > frontRect.H + 60, $"the dialog grows to show them: {frontRect.H} -> {backRect.H}");
        Assert.Equal(footFromBottom, backRect.Bottom - wb.WelcomeButtons["welcome.close"].Y, "the foot stays where it is from the bottom");
        var backButton = wb.WelcomeButtons["welcome.back"];
        Assert.True(backButton.W <= 80 && backButton.H <= 26 && backButton.X < backRect.X + 30, "a small Back at the top left of the panel");
        Assert.True(wb.WelcomeButtons.Where(b => b.Key.StartsWith("welcome.sample.")).All(b => b.Value.Y > backButton.Bottom && b.Value.Bottom <= backRect.Bottom - 44), "the samples under it, above the foot");
        Assert.Equal(3, wb.WelcomeButtons.Where(b => b.Key.StartsWith("welcome.sample.")).Select(b => b.Value.X).Distinct().Count());

        // Back returns to the front; so does Escape, and Escape on the front closes.
        click(backButton.CenterX, backButton.CenterY);
        Assert.True(wb.WelcomeOpen && !wb.WelcomeShowsExamples, "Back turns it to the front");
        frame(null);
        Assert.Equal(frontRect.H, wb.WelcomeRect.H);
        Assert.Equal(string.Join(", ", front), string.Join(", ", wb.WelcomeButtons.Keys));
        wb.WelcomeMore();
        frame(null);
        frame(() => wb.Ui.In.Keys.Add(new KeyPress("Escape", Mods.None, false)));
        frame(null);
        Assert.True(wb.WelcomeOpen && !wb.WelcomeShowsExamples, "Escape on the list goes back to the front");
        frame(() => wb.Ui.In.Keys.Add(new KeyPress("Escape", Mods.None, false)));
        frame(null);
        Assert.False(wb.WelcomeOpen, "Escape on the front closes");
        // Opened again after being left on the list: the front.
        wb.Call("wm.welcome"); wb.WelcomeMore(); frame(null);
        wb.CloseWelcomeDialog(); frame(null);
        wb.Call("wm.welcome"); frame(null);
        Assert.True(wb.WelcomeOpen && !wb.WelcomeShowsExamples, "it always opens on the front");
        // (The command can open it at the list, for a script or a picture.)
        wb.Call("wm.welcome", new() { ["examples"] = true }); frame(null);
        Assert.True(wb.WelcomeShowsExamples);
    }

    [Test]
    public static void NothingInTheDialogExplainsMovingTheViewAnyMore()
    {
        var (wb, session, frame, _, said) = MakeHearing();
        using var _s = session;
        var before = (TarazedCad.Core.Registry.PlatformLimits.WelcomeLine, TarazedCad.Core.Registry.PlatformLimits.Touch);
        try
        {
            foreach (bool touch in new[] { false, true })
                foreach (bool examples in new[] { false, true })
                {
                    TarazedCad.Core.Registry.PlatformLimits.Touch = touch;
                    TarazedCad.Core.Registry.PlatformLimits.WelcomeLine = touch ? "It runs right here in your browser." : null;
                    wb.Call("wm.welcome", new() { ["examples"] = examples });
                    frame(null); frame(null);
                    Assert.True(wb.WelcomeOpen);
                    string text = string.Join(" | ", said);
                    foreach (var gone in new[] { "Moving the view", "Turn", "Slide", "Zoom", "drag", "finger", "wheel" })
                        Assert.False(said.Any(x => x.Contains(gone)), $"\"{gone}\" (touch {touch}, examples {examples}): {text}");
                    // What stays: the sentence of what one does, and the page's own line when it has one.
                    Assert.True(said.Any(x => x.Contains("Draw a sketch, pull it into a solid")), text);
                    if (touch) Assert.True(said.Any(x => x.Contains("It runs right here")), text);
                }
        }
        finally { (TarazedCad.Core.Registry.PlatformLimits.WelcomeLine, TarazedCad.Core.Registry.PlatformLimits.Touch) = before; }
        Assert.False(typeof(Workbench).GetMethod("WelcomeHints", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public) != null, "no hints left in the code");
    }

    [Test]
    public static void AFeaturedSampleOpensAndTheGamesButtonOpensTheGamesPage()
    {
        if (TarazedCad.Core.Ops.SampleLibrary.Directory == null) return;
        var (wb, session, frame, click, _) = MakeHearing();
        using var _s = session;
        var before = TarazedCad.Core.Registry.PlatformLimits.OpenLink;
        string? opened = null;
        TarazedCad.Core.Registry.PlatformLimits.OpenLink = url => opened = url;
        try
        {
            wb.Call("wm.welcome");
            frame(null); frame(null);
            var games = wb.WelcomeButtons["welcome.games"];
            click(games.CenterX, games.CenterY);
            Assert.Equal("https://kybamboo.github.io/#games", Workbench.AboutInfo.Games);
            Assert.Equal("https://kybamboo.github.io/#games", opened);
            Assert.True(wb.WelcomeOpen, "the dialog stays, as with the other links");
            // A featured sample, by a click on its button: the dialog goes and the sample is built.
            var airplane = wb.WelcomeButtons["welcome.sample.airplane.apxs"];
            Assert.Equal(0, session.Doc.Features.Count);
            click(airplane.CenterX, airplane.CenterY);
            Assert.False(wb.WelcomeOpen, "the dialog goes");
            for (int i = 0; i < 4; i++) frame(null);
            Assert.Equal(30, session.Doc.Features.Count);
        }
        finally { TarazedCad.Core.Registry.PlatformLimits.OpenLink = before; }
    }

    /// <summary>
    /// On a low page (1280 x 657, a laptop's browser) both faces keep their foot on the screen, and on a phone
    /// (412 x 915) both are one column: the front's three sample buttons one under another, the list scrolling inside.
    /// </summary>
    [Test]
    public static void BothFacesFitALowPageAndAPhone()
    {
        if (TarazedCad.Core.Ops.SampleLibrary.Directory == null) return;
        foreach (var (width, height) in new[] { (1280f, 657f), (412f, 915f), (360f, 560f) })
        {
            var (wb, session, frame, click, _) = MakeHearing(width, height);
            using var _s = session;
            foreach (bool examples in new[] { false, true })
            {
                wb.Call("wm.welcome", new() { ["examples"] = examples });
                frame(null); frame(null);
                var r = wb.WelcomeRect;
                Assert.True(r.Y >= 0 && r.Bottom <= height && r.X >= 0 && r.Right <= width, $"{width} x {height}, examples {examples}: the dialog is on the screen: {r}");
                var close = wb.WelcomeButtons["welcome.close"];
                Assert.True(close.Bottom <= height - 12 && close.Right <= width, "its foot too");
                if (!examples && width < 520)
                {
                    var (a, b, more) = (wb.WelcomeButtons["welcome.sample.rocket.apxs"], wb.WelcomeButtons["welcome.sample.airplane.apxs"], wb.WelcomeButtons["welcome.more"]);
                    Assert.True(a.X == b.X && b.X == more.X && a.Y < b.Y && b.Y < more.Y, "one column on a narrow screen");
                }
                if (!examples && (width, height) == (1280f, 657f))
                    Assert.True(wb.WelcomeButtons.Values.All(b => b.Bottom <= r.Bottom && b.Y >= r.Y), "the front needs no scrolling on a 1280 x 657 page");
            }
            // More examples works by a click at this size too.
            wb.Call("wm.welcome"); frame(null); frame(null);
            var m = wb.WelcomeButtons["welcome.more"];
            if (m.Bottom <= wb.WelcomeRect.Bottom - 52) { click(m.CenterX, m.CenterY); Assert.True(wb.WelcomeShowsExamples, $"{width} x {height}"); }
        }
    }

    [Test]
    public static void ItShowsAtEveryStartAndAnOldSwitchIsIgnored()
    {
        // The dialog had a checkbox "Show this at start-up", taken out again: a preferences file that still holds the
        // old switch, turned off, must load as usual (the unknown line is passed over).
        var old = JsonSerializer.Deserialize<Preferences>("{\"Theme\": \"Light\", \"ShowWelcome\": false}");
        Assert.True(old != null, "the old file still reads");
        Assert.False(typeof(Preferences).GetProperty("ShowWelcome") != null, "no such preference any more");
    }

    [Test]
    public static void TheCoffeeAndGitHubButtonsOpenTheirPages()
    {
        var (wb, _, session, _, _) = Make();
        using var _s = session;
        var before = TarazedCad.Core.Registry.PlatformLimits.OpenLink;
        string? opened = null;
        TarazedCad.Core.Registry.PlatformLimits.OpenLink = url => opened = url;
        try
        {
            wb.WelcomeSupport();
            Assert.Equal("https://buymeacoffee.com/kybamboo", Workbench.AboutInfo.Support);
            Assert.Equal(Workbench.AboutInfo.Support, opened);
            wb.WelcomeSource();
            Assert.Equal("https://github.com/KyBamboo/TarazedCad", Workbench.AboutInfo.Source);
            Assert.Equal(Workbench.AboutInfo.Source, opened);
        }
        finally { TarazedCad.Core.Registry.PlatformLimits.OpenLink = before; }
    }

    /// <summary>A question asked in the window: nothing behind it takes a click or a key, each button gives its answer once,
    /// Enter the main one, and "Save a Copy" leaves the question up.</summary>
    [Test]
    public static void AQuestionIsAskedInTheWindow()
    {
        var (wb, _, session, frame, click) = Make();
        using var _s = session;
        var given = new List<string>();
        InnerQuestion Q(int escape = -1) => new("Your last design has a problem", () => "It was not opened by itself.\n\nOne feature has an error.",
            new[] { ("Save a Copy", (Action)(() => given.Add("copy"))), ("Start Without It", () => given.Add("without")), ("Open It Anyway", () => given.Add("open")) }, escape) { StaysAfter = 0 };
        wb.AskInside(Q()); frame(null); frame(null);
        Assert.Equal(3, wb.QuestionButtons.Count);
        // About's own key, and a click on the menu bar, go nowhere while it is up.
        int features = session.Doc.Features.Count;
        frame(() => wb.Ui.In.Keys.Add(new KeyPress("Escape", Mods.None, false)));
        frame(() => wb.Ui.In.Keys.Add(new KeyPress("E", Mods.None, false)));
        click(60, 17);
        Assert.True(wb.Question != null && given.Count == 0 && !wb.Ui.HasPopups && session.Doc.Features.Count == features, "nothing behind it answers");
        var b = wb.QuestionButtons[0]; click(b.CenterX, b.CenterY);
        Assert.Equal("copy", string.Join(",", given));
        Assert.True(wb.Question != null, "it stays after a copy");
        b = wb.QuestionButtons[1]; click(b.CenterX, b.CenterY); frame(null);
        Assert.Equal("copy,without", string.Join(",", given));
        Assert.Null(wb.Question);
        wb.AskInside(Q()); frame(null);
        frame(() => wb.Ui.In.Keys.Add(new KeyPress("Enter", Mods.None, false))); frame(null);
        Assert.Equal("copy,without,open", string.Join(",", given));
        wb.AskInside(Q(escape: 1)); frame(null);
        frame(() => wb.Ui.In.Keys.Add(new KeyPress("Escape", Mods.None, false))); frame(null);
        Assert.Equal("copy,without,open,without", string.Join(",", given));
        Assert.Null(wb.Question);
    }

    [Test]
    public static void AboutIsShortAndTheDetailsComeWithTheButton()
    {
        var (wb, _, session, frame, click) = Make();
        using var _s = session;
        Assert.True(wb.Call("wm.about"));
        frame(null);
        Assert.True(wb.AboutOpen);
        var lines = wb.AboutLines();
        Assert.Equal(5, lines.Count);
        Assert.Equal("Free and easy 3D CAD.", lines[0]);
        Assert.True(lines[1].StartsWith("By Kyle Tucker"), lines[1]);
        Assert.True(lines[2].Contains("MIT"), lines[2]);
        Assert.True(lines[3].Contains("design is yours") && lines[3].Contains("commercial"), lines[3]);
        // The release as tagged on GitHub (TarazedRelease), and the commit where the build had git.
        Assert.True(System.Text.RegularExpressions.Regex.IsMatch(lines[4], @"^Version v\d+(  ·  build [0-9a-f]{7})?$"), lines[4]);
        Assert.False(lines.Any(l => l.Contains("Geometry engine") || l.Contains(".NET")), "no technical lines in the short text");
        Assert.False(wb.AboutDetailsShown, "the details are hidden until asked for");
        var b = wb.AboutDetailsButton;
        click(b.CenterX, b.CenterY);
        Assert.True(wb.AboutDetailsShown, "the Details button shows them");
        Assert.True(wb.AboutDetailsText().Contains("Geometry engine") && wb.AboutDetailsText().Contains("Runs on: .NET"), wb.AboutDetailsText());
        frame(() => wb.Ui.In.Keys.Add(new KeyPress("Escape", Mods.None, false)));
        frame(null);
        Assert.False(wb.AboutOpen, "Escape closes it");
        wb.Call("wm.about"); frame(null);
        Assert.False(wb.AboutDetailsShown, "opened again, it is the short dialog again");
    }

    [Test]
    public static void TheMottoStandsInBothDialogsOnTwoLines()
    {
        Assert.Equal("CAD should be as easy to reach as finding a star without a telescope in the night sky.", Workbench.AboutInfo.Motto);
        var (wb, _, session, frame, _) = Make();
        using var _s = session;
        // Both dialogs give it two lines' room (36) across their text width: 532 in Welcome, 392 in About.
        float inWelcome = 0, inAbout = 0;
        wb.Call("wm.welcome");
        frame(() =>
        {
            inWelcome = wb.Ui.P.TextWrapped(Workbench.AboutInfo.Motto, new TarazedCad.UI.Toolkit.Rect(0, 0, 532, 1000), wb.Ui.Theme.TextDim, TarazedCad.UI.Toolkit.FontSize.Small, draw: false);
            inAbout = wb.Ui.P.TextWrapped(Workbench.AboutInfo.Motto, new TarazedCad.UI.Toolkit.Rect(0, 0, 392, 1000), wb.Ui.Theme.TextDim, TarazedCad.UI.Toolkit.FontSize.Small, draw: false);
        });
        Assert.True(inWelcome > 0 && inWelcome <= 36, $"Welcome: {inWelcome} high");
        Assert.True(inAbout > 0 && inAbout <= 36, $"About: {inAbout} high");
        Assert.True(wb.WelcomeOpen, "the dialog draws with the motto in it");
        wb.Call("wm.about"); frame(null);
        Assert.True(wb.AboutOpen);
    }

    [Test]
    public static void TheWelcomeBannerShowsWhereThereIsRoomAndTheCompactHeaderWhereNot()
    {
        var (wb, _, session, frame, _) = Make();
        using var _s = session;
        // The picture is in the assembly, twice the size it is shown at, on the light dialog colour exactly.
        var img = TarazedCad.UI.Host.WelcomeBanner.Image;
        Assert.True(img != null, "the banner resource loads");
        Assert.Equal(1280, img!.Width); Assert.Equal(340, img.Height);
        Assert.True(img.Rgba[0] == 0xFA && img.Rgba[1] == 0xFA && img.Rgba[2] == 0xFA && img.Rgba[3] == 0xFF, "its left background is the dialog's colour");
        int last = (339 * 1280 + 1279) * 4;
        Assert.True(img.Rgba[last] == 0xFA && img.Rgba[last + 1] == 0xFA && img.Rgba[last + 2] == 0xFA, "and it has faded to that colour at its bottom edge");
        // Wide enough: the banner. Narrow: the compact header.
        Assert.True(wb.WelcomeHasBanner(640), "640 wide: the banner");
        Assert.True(wb.WelcomeHasBanner(520), "520 wide: still the banner, drawn smaller");
        Assert.False(wb.WelcomeHasBanner(456), "a narrow dialog keeps the compact header");
        // The dialog draws with it (a frame with the dialog open goes through), and opens a sample as before.
        wb.Call("wm.welcome"); frame(null); frame(null);
        Assert.True(wb.WelcomeOpen);
    }

    [Test]
    public static void CommandsThePlatformLacksAreLeftOutOfMenusAndToolbars()
    {
        var (wb, _, session, _, _) = Make();
        using var _s = session;
        var before = PlatformLimits.Unavailable;
        try
        {
            // The desktop: everything is there.
            PlatformLimits.Unavailable = null;
            Assert.True(wb.ToolbarGroups("Design").Any(g => g.Name == "MAKE"), "the MAKE group");
            var file = wb.BuildMenu("file");
            Assert.True(file.Any(e => e.Label == "Quit"), "Quit in the File menu");
            int entries = file.Count;
            // A platform without 3D Print and Quit (the browser version): the group and the entries are gone, and no
            // separator is left first, last or doubled.
            PlatformLimits.Unavailable = id => id is "export.3d_print" or "wm.quit" ? "Not here." : null;
            Assert.False(wb.ToolbarGroups("Design").Any(g => g.Name == "MAKE"), "MAKE held only 3D Print: the group goes");
            Assert.True(wb.ToolbarGroups("Design").Any(g => g.Name == "CREATE"), "the other groups stay");
            file = wb.BuildMenu("file");
            Assert.False(file.Any(e => e.Label == "Quit" || e.Label.Contains("3D Print")), "no Quit, no 3D Print");
            Assert.True(file.Count < entries);
            Assert.False(file[0].IsSeparator || file[^1].IsSeparator, "no separator first or last");
            for (int i = 1; i < file.Count; i++) Assert.False(file[i].IsSeparator && file[i - 1].IsSeparator, "no two separators together");
            // Reached another way, the command still says why.
            Assert.False(wb.PollOk("wm.quit", out var why));
            Assert.Equal("Not here.", why);
        }
        finally { PlatformLimits.Unavailable = before; }
    }

    [Test]
    public static void HelpMenuIsWelcomeShortcutsAbout()
    {
        var help = UiRegistry.Menu("help").Select(m => m.Label).ToList();
        Assert.Equal("Welcome | Install TarazedCad... | Keyboard Shortcuts | About TarazedCad", string.Join(" | ", help));
        // As drawn on the desktop: no Install (it is the installed program).
        var (wb, _, session, _, _) = Make();
        using var _s = session;
        Assert.Equal("Welcome | Keyboard Shortcuts | About TarazedCad", string.Join(" | ", wb.BuildMenu("help").Select(e => e.Label)));
    }

    [Test]
    public static void InstallShowsOnlyWhileThePlatformOffersIt()
    {
        var (wb, _, session, frame, _) = Make();
        using var _s = session;
        var (install, can) = (PlatformLimits.Install, PlatformLimits.CanInstall);
        int asked = 0;
        string Help() => string.Join(" | ", wb.BuildMenu("help").Select(e => e.Label));
        string Foot(float w) => string.Join(" | ", wb.WelcomeFoot(w).Select(b => b.Label));
        try
        {
            // The desktop (no way to install, nothing offered): not in the Help menu, not at the Welcome dialog's
            // foot, not in the command search (its Poll says why), and called all the same it says why and does nothing.
            PlatformLimits.Install = null; PlatformLimits.CanInstall = false;
            Assert.Equal("Welcome | Keyboard Shortcuts | About TarazedCad", Help());
            Assert.Equal("Buy me a coffee | GitHub", Foot(640));
            Assert.False(wb.PollOk("wm.install", out var why));
            Assert.True(why!.Contains("installed already"), why);
            // Even "offered" means nothing without a way to do it.
            PlatformLimits.CanInstall = true;
            Assert.Equal("Welcome | Keyboard Shortcuts | About TarazedCad", Help());
            // A page whose browser has not offered it (Firefox, Safari, or not yet): the same, with the page's reason.
            PlatformLimits.Install = () => asked++; PlatformLimits.CanInstall = false;
            Assert.Equal("Welcome | Keyboard Shortcuts | About TarazedCad", Help());
            Assert.Equal("Buy me a coffee | GitHub", Foot(640));
            Assert.False(wb.PollOk("wm.install", out why));
            Assert.True(why!.Contains("not offering"), why);
            wb.Call("wm.install");
            Assert.Equal(0, asked);
            // The browser offers it: the Help entry under Welcome, and the third button at the foot (short words
            // where the dialog is narrow, so that Close keeps its place).
            PlatformLimits.CanInstall = true;
            Assert.Equal("Welcome | Install TarazedCad... | Keyboard Shortcuts | About TarazedCad", Help());
            Assert.Equal("Buy me a coffee | GitHub | Install as an app", Foot(640));
            Assert.Equal("Coffee | GitHub | Install", Foot(456));
            foreach (float w in new[] { 640f, 580f, 579f, 520f, 456f })
                Assert.True(16 + wb.WelcomeFoot(w).Sum(b => b.Width + 8) <= w - 100, $"the foot fits beside Close at {w}");
            Assert.True(wb.PollOk("wm.install", out _));
            // The dialog draws with the third button, and both ways ask the platform.
            wb.Call("wm.welcome"); frame(null); frame(null);
            Assert.True(wb.WelcomeOpen);
            wb.WelcomeFoot(640).Single(b => b.Id == "welcome.install").Do();
            Assert.Equal(1, asked);
            wb.BuildMenu("help").Single(e => e.Label == "Install TarazedCad...").OnClick!();
            Assert.Equal(2, asked);
            // Installed (or declined): gone again.
            PlatformLimits.CanInstall = false;
            Assert.Equal("Buy me a coffee | GitHub", Foot(640));
            Assert.Equal("Welcome | Keyboard Shortcuts | About TarazedCad", Help());
        }
        finally { PlatformLimits.Install = install; PlatformLimits.CanInstall = can; }
    }

    [Test]
    public static void AFileHandedToTheProgramClosesTheWelcome()
    {
        var (wb, _, session, frame, _) = Make();
        using var _s = session;
        wb.Call("wm.welcome"); frame(null);
        Assert.True(wb.WelcomeOpen);
        wb.CloseWelcomeDialog(); frame(null);
        Assert.False(wb.WelcomeOpen);
    }

    /// <summary>
    /// At Christmas (Season: 1 December to 6 January) the browser version's Welcome dialog has a garland in a strip of
    /// its own along the top: nothing of the dialog lies under it, the front still needs no scrolling on a 1280 x 657
    /// page, and the dialog still fits a phone. Out of season it has none, and the desktop's dialog never has one.
    /// </summary>
    [Test]
    public static void AtChristmasThePagesWelcomeHasAGarlandAndTheDesktopsNever()
    {
        if (TarazedCad.Core.Ops.SampleLibrary.Directory == null) return;
        var (dayWas, pageWas) = (Season.TodayOverride, PlatformLimits.InBrowser);
        try
        {
            foreach (var (width, height) in new[] { (1280f, 657f), (412f, 915f), (360f, 560f) })
                foreach (bool page in new[] { true, false })
                    foreach (var day in new[] { new DateTime(2026, 12, 20), new DateTime(2026, 11, 30), new DateTime(2027, 1, 6), new DateTime(2027, 1, 7) })
                    {
                        PlatformLimits.InBrowser = page; Season.TodayOverride = day;
                        var (wb, session, frame, _, _) = MakeHearing(width, height);
                        using var _s = session;
                        wb.Call("wm.welcome");
                        frame(null); frame(null);
                        string what = $"{width} x {height}, {(page ? "the page" : "the desktop")}, {day:d MMM yyyy}";
                        bool should = page && Season.IsChristmas(day);
                        Assert.Equal(should, wb.WelcomeGarland != null, $"{what}: a garland {(should ? "" : "not ")}expected");
                        var r = wb.WelcomeRect;
                        Assert.True(r.Y >= 0 && r.Bottom <= height && r.X >= 0 && r.Right <= width, $"{what}: the dialog is on the screen: {r}");
                        Assert.True(wb.WelcomeButtons["welcome.close"].Bottom <= height - 12, $"{what}: its foot too");
                        if (wb.WelcomeGarland is { } g)
                        {
                            Assert.True(Math.Abs(g.Y - r.Y) <= 1 && g.W > r.W - 4 && g.H == Workbench.GarlandHeight, $"{what}: the garland runs along the top: {g} of {r}");
                            foreach (var (id, b) in wb.WelcomeButtons)
                                Assert.True(b.Y >= g.Bottom, $"{what}: {id} lies below the garland ({b.Y} < {g.Bottom})");
                        }
                        if ((width, height) == (1280f, 657f))
                            Assert.True(wb.WelcomeButtons.Values.All(b => b.Bottom <= r.Bottom && b.Y >= r.Y), $"{what}: the front needs no scrolling");
                    }
        }
        finally { Season.TodayOverride = dayWas; PlatformLimits.InBrowser = pageWas; }
    }

    /// <summary>
    /// The browser version's Welcome dialog offers the desktop version all year: "Try our desktop version" beside "Try
    /// our games" (under it on a phone) opens the page the desktop version is downloaded from. The desktop has none.
    /// </summary>
    [Test]
    public static void ThePageOffersTheDesktopVersionAndTheDesktopDoesNot()
    {
        if (TarazedCad.Core.Ops.SampleLibrary.Directory == null) return;
        var (pageWas, linkWas) = (PlatformLimits.InBrowser, PlatformLimits.OpenLink);
        string? opened = null;
        try
        {
            Assert.Equal("https://github.com/KyBamboo/TarazedCad/releases/latest", Workbench.AboutInfo.Desktop, "the Releases page's latest");
            PlatformLimits.OpenLink = url => opened = url;
            foreach (var (width, height) in new[] { (1280f, 800f), (360f, 760f) })
            {
                PlatformLimits.InBrowser = true;
                var (wb, session, frame, click, _) = MakeHearing(width, height);
                using var _s = session;
                wb.Call("wm.welcome");
                frame(null); frame(null);
                Assert.True(wb.WelcomeButtons.TryGetValue("welcome.desktop", out var desktop), $"{width}: the page offers the desktop version");
                var games = wb.WelcomeButtons["welcome.games"];
                if (width >= 520) Assert.True(games.Y == desktop.Y && games.Right < desktop.X, "beside Try our games on a wide page");
                else Assert.True(games.X == desktop.X && games.Bottom < desktop.Y, "under Try our games on a phone");
                opened = null;
                if (desktop.Bottom <= wb.WelcomeRect.Bottom - 52) click(desktop.CenterX, desktop.CenterY); else wb.WelcomeDesktop();
                Assert.Equal(Workbench.AboutInfo.Desktop, opened, $"{width}: it opens the download page");
                Assert.True(wb.WelcomeOpen, "the dialog stays, as with the other links");
            }
            PlatformLimits.InBrowser = false;
            var (dwb, dsession, dframe, _, _) = MakeHearing();
            using var _d = dsession;
            dwb.Call("wm.welcome");
            dframe(null); dframe(null);
            Assert.False(dwb.WelcomeButtons.ContainsKey("welcome.desktop"), "the desktop does not offer itself");
        }
        finally { PlatformLimits.InBrowser = pageWas; PlatformLimits.OpenLink = linkWas; }
    }
}
