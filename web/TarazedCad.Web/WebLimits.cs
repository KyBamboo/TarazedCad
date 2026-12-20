using System.Reflection;
using System.Runtime.InteropServices.JavaScript;
using TarazedCad.Core.Registry;
using TarazedCad.Text;

namespace TarazedCad.Web;

/// <summary>
/// What the program cannot do while it runs in a browser page, said in one place. The menus, toolbars, the command
/// search and the list of shortcuts ask <see cref="PlatformLimits"/>: a command named here is greyed out with its
/// reason as the tooltip, and says the same if it is called from the Console; a shortcut named here is not shown.
/// </summary>
public static partial class WebHost
{
    /// <summary>The page's built-in fonts as files, where the program looks for fonts on a computer.</summary>
    private const string FontsRoot = "/fonts";

    // A still picture renders here, in slices on the page's one thread (minutes where the desktop takes seconds). An
    // animation is hundreds of such pictures, and the benchmark compares the processor with a graphics card the page
    // has not got: those two stay with the desktop.
    private const string NoAnimation =
        "Not in the browser yet: an animation is hundreds of pictures, and one picture takes minutes on a page's single thread. "
        + "Set it up here, save the design, and render the animation in the desktop app.";
    private const string NoBenchmark =
        "Not in the browser: the benchmark times the processor's threads against a graphics card, and a page has one thread and no such card.";

    private const string NoTabs =
        "Not in the browser: this page holds one design. For a second one, open TarazedCad in another browser tab.";

    private static string? WhyNotHere(string id) => id switch
    {
        "wm.quit" => "Close the browser tab to leave.",
        "export.3d_print" => "Not in the browser: a page cannot start a slicer. Use File > Export > 3MF and open that file in your slicer.",
        "render.animation" => NoAnimation,
        "render.benchmark" => NoBenchmark,
        // Several designs side by side are the desktop window's tabs. A page is one design; the browser's own tabs
        // do the rest.
        "wm.tab_new" or "wm.tab_close" or "wm.tab_next" or "wm.tab_prev" or "wm.tab_select" or "wm.tab_move" or "wm.tab_list" => NoTabs,
        // Linked models come from the library, which belongs to the desktop window. A design with links opens here and
        // builds from the copies it holds; making, updating and re-pointing links is the desktop's.
        "insert.linked_model" or "link.update" or "link.replace" or "link.open_source" => Core.Session.LinkStatus.NoLibraryHere,
        _ => null,
    };

    /// <summary>
    /// Keys a browser keeps for itself, so the program never hears them: a new window, a new tab, closing the tab,
    /// leaving the browser, the developer tools, full screen, reload.
    /// </summary>
    private static bool ChordArrivesHere(string chord) => chord is not ("Ctrl+N" or "Ctrl+Shift+N" or "Ctrl+T" or "Ctrl+Shift+T" or "Ctrl+W" or "Ctrl+Q"
        or "Ctrl+Tab" or "Ctrl+Shift+Tab"
        or "Ctrl+R" or "F5" or "F11" or "F12");

    /// <summary>The samples folder, where the program looks for it: beside the program, which in a page is the root.</summary>
    private static readonly string SamplesRoot = Path.Combine(AppContext.BaseDirectory, "samples");

    /// <summary>
    /// Writes the samples that come with the page into its folders, before anything asks what samples there are
    /// (the File menu's Open Sample list is made when the interface is). Called first of all, from Build.
    /// </summary>
    private static void PutSamples()
    {
        if (Directory.Exists(SamplesRoot)) return;
        var from = Assembly.GetExecutingAssembly();
        foreach (string name in from.GetManifestResourceNames())
        {
            if (!name.StartsWith("samples/", StringComparison.Ordinal)) continue;
            // (A build made on Windows names the files of a subfolder with its own separator.)
            string path = Path.Combine(SamplesRoot, name["samples/".Length..].Replace('\\', '/'));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var source = from.GetManifestResourceStream(name)!;
            using var to = File.Create(path);
            source.CopyTo(to);
        }
    }

    /// <summary>Called once, before the Workbench is made.</summary>
    private static void SayLimits()
    {
        PlatformLimits.Unavailable = WhyNotHere;
        PlatformLimits.ChordArrives = ChordArrivesHere;
        // The browser version: the Welcome dialog offers the desktop version, and has its garland at Christmas.
        PlatformLimits.InBrowser = true;
        // The Welcome dialog says one more line here, and explains fingers in place of the mouse on a touch screen.
        PlatformLimits.WelcomeLine = "It runs right here in your browser: nothing to install, and your designs stay on your computer.";
        PlatformLimits.Touch = _coarse;
        // One thread, which also draws the frames: a render is worked in slices between them (WebHost.Slice).
        PlatformLimits.OneThread = true;
        // A web address (the Welcome dialog's "Buy me a coffee") opens in a new tab: the page does it, the worker cannot.
        PlatformLimits.OpenLink = OpenLink;
        // Installing the page as an app: the page keeps the browser's offer and shows the browser's question when
        // asked (Help > Install TarazedCad..., the Welcome dialog's button). Whether it is offered now: Installable.
        PlatformLimits.Install = AskInstall;
        // Sketch text and decal text look for font files in the system's folders, and a page has none. The two
        // fonts that come with the page are put where the program can find them: sketch text's default family
        // (Arial) then falls back to DejaVu Sans by the program's own table of substitutes, and says so.
        try
        {
            Directory.CreateDirectory(FontsRoot);
            foreach (var file in new[] { "DejaVuSans.ttf", "DejaVuSansMono.ttf" })
            {
                using var from = Assembly.GetExecutingAssembly().GetManifestResourceStream($"font.{file}");
                if (from == null) continue;
                using var to = File.Create(Path.Combine(FontsRoot, file));
                from.CopyTo(to);
            }
            Environment.SetEnvironmentVariable(FontLocator.UiFontEnvironmentVariable, Path.Combine(FontsRoot, "DejaVuSans.ttf"));
            Environment.SetEnvironmentVariable(FontLocator.MonoFontEnvironmentVariable, Path.Combine(FontsRoot, "DejaVuSansMono.ttf"));
            FontCatalog.AddSearchDirectory(FontsRoot);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Console.WriteLine("Fonts for sketch text: " + e.Message); }
    }

    /// <summary>Has the page show the browser's own "install this as an app?" question (see page.js: install).</summary>
    [JSImport("askInstall", "tarazed-host")]
    private static partial void AskInstall();

    /// <summary>
    /// The page says whether the browser offers to install it as an app now: 0 not offered (this browser never does,
    /// or the visitor said no this visit), 1 it can be installed now, 2 it is installed (or has just been). The
    /// Help menu's entry and the Welcome dialog's button show only at 1.
    /// </summary>
    [JSExport]
    internal static void Installable(int state)
    {
        PlatformLimits.CanInstall = state == 1;
        _wb?.RequestRedraw();
        RequestFrame();
    }

    /// <summary>The visitor answered the browser's install question.</summary>
    [JSExport]
    internal static void InstallAnswered(bool accepted)
    {
        PlatformLimits.CanInstall = false;
        _wb?.Report(Core.Ops.ReportLevel.Info, accepted ? "Installed. Look for TarazedCad in your apps." : "Not installed.");
        _wb?.RequestRedraw();
        RequestFrame();
    }

    /// <summary>Has the page open a web address in a new tab (or, where the browser will not, show it as a link to press).</summary>
    [JSImport("openLink", "tarazed-host")]
    private static partial void OpenLink(string url);
}
