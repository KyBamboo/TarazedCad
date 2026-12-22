using System.Diagnostics;
using System.Globalization;
using TarazedCad.Core.Registry;
using TarazedCad.Core.RenderBridge;
using TarazedCad.Core.Scripting;
using TarazedCad.Core.Session;
using TarazedCad.Mathematics;
using TarazedCad.Rendering;

namespace TarazedCad.App;

/// <summary>
/// Entry point. Without batch options it opens the interactive UI; with --script/--export/--render it runs
/// headless (CI, automation, server-side rendering).
/// </summary>
public static class Program
{
    /// <summary>The parsed command line (see <c>PrintUsage</c> for what each option does).</summary>
    public sealed class Options
    {
        public string? File;
        public string? Script;
        public string? Save;
        public string? Export;
        public string? Render;
        /// <summary>Render size in pixels and path-tracing samples per pixel.</summary>
        public int Width = 1280, Height = 800, Samples = 128;
        public string Environment = "Photo Booth";
        public string View = "iso";
        public Imaging.ToneMapping? Tone;
        public Rendering.RenderStyle? Style;
        public Rendering.RenderDevice? Device;
        public KernelChoice Kernel = KernelChoice.Auto;
        public bool Headless;
        public bool Strict;
        /// <summary>Feature sets switched off for this run alone (Settings > Features is not read or written): ids with commas, or "all".</summary>
        public string? FeaturesOff;
        public string? Screenshot;
        /// <summary>
        /// Screenshot frames, or animation frames when given (<see cref="FramesGiven"/>; 0 = automatic).
        /// </summary>
        public int Frames = 3;
        /// <summary>UI scale of the window (0 = the monitor's).</summary>
        public float Scale = 0;
        public bool Demo;
        public bool BackgroundPreviews;
        public string Theme = "";
        public string? Workspace;
        public List<string> Exec = new();
        public string? RenderAnimation;
        public bool FramesGiven;
        public double Fps = 30;
        public int Quality = 90;
        /// <summary>Turntable camera elevation and total turn, in degrees.</summary>
        public double? Elevation;
        public double Degrees = 360;
        public string Source = "";
        public bool FixedEnvironment;
        /// <summary>
        /// Frames held at the end of an explode or joint motion; <see cref="Return"/> plays it back to the start.
        /// </summary>
        public int Hold;
        public bool Return;
    }

    /// <summary>
    /// Process entry. Exit codes: 0 success; 1 a script stopped, an animation render failed, or the window or
    /// screenshot failed; 2 bad command line; 3 errors found with --strict; 70 an unhandled exception (EX_SOFTWARE in
    /// BSD's sysexits.h).
    /// </summary>
    [STAThread]
    public static int Main(string[] args)
    {
        // Asked by a running TarazedCad for the names of this computer's graphics cards (GraphicsCards.AskByPreference):
        // answered and gone, before anything else is set up.
        if (args.Length == 1 && args[0] == "--gpu-names")
        {
            Console.Out.Write(Platform.Win32.GraphicsCards.Report());
            return 0;
        }
        WindowsConsole.Configure();
        int code;
        try { code = Run(args); }
        catch (Exception e)
        {
            Console.Error.WriteLine("TarazedCad failed: " + e);
            code = 70;
        }
        // "Restart now" in the settings: the window has closed (after asking about unsaved changes); start again.
        if (UI.Screen.Workbench.RestartRequested && code == 0) Platform.Win32.GraphicsCards.StartAgain(args);
        WindowsConsole.Finish(code);
        if (WindowsConsole.LogPath != null) Console.WriteLine($"Exiting with code {code}{UI.Host.StartupClock.Stamp()}");
        return code;
    }

    private static int Run(string[] args)
    {
        // Invariant culture throughout: decimal points in scripts, files and printed numbers never follow the system
        // locale.
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        // AVIF/HEIC (and other installed codecs) through the Windows Imaging Component, after the built-in decoders.
        if (OperatingSystem.IsWindows()) Platform.Win32.WicImageDecoder.Register();
        Options o;
        try { o = Parse(args); }
        catch (ArgumentException e) { Console.Error.WriteLine(e.Message); PrintUsage(); return 2; }
        if (args.Contains("--help") || args.Contains("-h")) { PrintUsage(); return 0; }
        // Batch options run without a window unless --gui is given; interactive runs keep a log file (Windows).
        bool batch = o.Script != null || o.Export != null || o.Render != null || o.Save != null || o.Demo;
        if (!o.Headless && o.Screenshot == null && (!batch || args.Contains("--gui"))) WindowsConsole.EnsureLog();

        // The graphics card chosen in the settings (Windows only; "Any" asks for nothing). Windows keeps the wish
        // by the program's full path and reads it when the program starts: where its list does not have it for this
        // path (the folder was moved, or the list was cleared), it is written now and the program started once more,
        // so that this run is already on the card asked for. Once only: the second start is told not to try again.
        if (!o.Headless && !batch && o.Screenshot == null && Platform.Win32.GraphicsCards.IsSupported
            && Environment.GetEnvironmentVariable("TARAZEDCAD_GPU_RESTARTED") == null && Environment.ProcessPath is { } program
            && Enum.TryParse<Platform.Win32.GraphicsCardChoice>(UI.Screen.Preferences.Load().GraphicsCard, out var card) && card != Platform.Win32.GraphicsCardChoice.Any
            && Platform.Win32.GraphicsCards.Stored(program) != card
            && Platform.Win32.GraphicsCards.Store(program, card) && Platform.Win32.GraphicsCards.StartAgain(args, "TARAZEDCAD_GPU_RESTARTED"))
        {
            Console.WriteLine($"Starting again on the graphics card chosen in the settings ({card}).");
            return 0;
        }

        // Settings > Features: what is switched off is known before the add-ons are looked at, because an add-on
        // that is off is not loaded at all. --features-off gives the list for this run alone ("all", or ids with
        // commas) and leaves the preferences as they are: a test run of the samples with everything put away.
        var prefs0 = UI.Screen.Preferences.Load();
        bool featuresOffAll = false;
        if (o.FeaturesOff != null)
        {
            FeatureSets.Pinned = true;
            var named = o.FeaturesOff.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            bool all = named.Any(n => n.Equals("all", StringComparison.OrdinalIgnoreCase));
            foreach (var n in named)
                if (!all && FeatureSets.Find(n) == null && !n.StartsWith("addon:", StringComparison.Ordinal))
                    Console.Error.WriteLine($"--features-off: no feature set '{n}'. There are: {string.Join(", ", FeatureSets.BuiltIn.Select(s => s.Id))}, addon:<dll name>, all.");
            featuresOffAll = all;
            FeatureSets.SetOff(all ? FeatureSets.BuiltIn.Select(s => s.Id) : named.Select(n => FeatureSets.Find(n)?.Id ?? n));
        }
        else FeatureSets.SetOff(prefs0.FeaturesOff);

        // Add-ons next to the executable and in the user folder.
        foreach (var dir in new[] { Path.Combine(AppContext.BaseDirectory, "addons"), Path.Combine(Path.GetDirectoryName(UI.Screen.Preferences.FilePath)!, "addons") })
            foreach (var a in AddonLoader.LoadDirectory(dir, prefs0.Addons))
                Console.WriteLine(a.Skipped ? $"Add-on not loaded (off in Settings > Features): {a.Name}" : a.Error == null ? $"Add-on loaded: {a.Name}" : $"Add-on failed: {a.Name}: {a.Error}");

        // (--features-off all: the add-ons too. They are loaded first, since their ids are their DLLs' names, and
        // a script may need their feature types; switched off, all their tools are put away like the rest.)
        if (featuresOffAll) FeatureSets.SetOff(FeatureSets.All.Select(s => s.Id));
        Console.WriteLine($"Add-ons checked{UI.Host.StartupClock.Stamp()}");
        // Auto's measured CPU-or-GPU verdicts, next to the preferences (shared by the UI and batch renders).
        AutoDevice.StorePath = Path.Combine(Path.GetDirectoryName(UI.Screen.Preferences.FilePath)!, "render-devices.json");
        var kernel = KernelFactory.Create(o.Kernel, out var kernelInfo);
        Console.WriteLine($"TarazedCad — {kernelInfo}{UI.Host.StartupClock.Stamp()}");
        using var session = new CadSession(kernel);

        if (o.File != null)
        {
            // .apx opens the design and .apxs runs as a script; anything else goes through wm.open, which starts a new
            // design and imports exchange formats (STEP, STL, OBJ, glTF, DXF, KiCad).
            var ext = Path.GetExtension(o.File).ToLowerInvariant();
            if (ext == ".apx") session.Open(o.File);
            else if (ext is ".apxs") o.Script ??= o.File;
            else session.Call("wm.open", new Dictionary<string, object?> { ["file_path"] = o.File });
        }
        if (o.Demo) o.Script ??= FindSample("rocket.apxs");
        if (o.Script != null)
        {
            var sw = Stopwatch.StartNew();
            var output = new ConsoleInterpreter(session).ExecuteScriptFile(o.Script);
            if (output.Length > 0) Console.WriteLine(output);
            Console.WriteLine($"Script {Path.GetFileName(o.Script)} finished in {sw.Elapsed.TotalSeconds:F2}s: {session.Doc.Features.Count} features, {session.State.Bodies.Count} bodies.");
            if (output.Contains("Script stopped")) return 1;
            if (o.Strict && output.Split('\n').Any(l => l.StartsWith("Error", StringComparison.Ordinal)))
            {
                Console.Error.WriteLine("Script reported errors (--strict).");
                return 3;
            }
        }
        // Batch runs (no window) run --exec lines here, after the file and script; the UI runs them once it is up.
        bool windowless = o.Headless || ((o.Script != null || o.Export != null || o.Render != null || o.Save != null) && o.Screenshot == null && !args.Contains("--gui"));
        if (windowless && o.Exec.Count > 0)
        {
            var console = new ConsoleInterpreter(session);
            foreach (var line in o.Exec)
            {
                var output = console.Execute(line);
                if (output.Length > 0) Console.WriteLine(output);
                if (o.Strict && output.StartsWith("Error", StringComparison.Ordinal)) { Console.Error.WriteLine("--exec reported errors (--strict)."); return 3; }
            }
        }
        // --strict: any timeline feature in error fails the run (exit code 3).
        if (o.Strict && (o.Script != null || o.File != null))
        {
            var result = session.Result ?? session.Recompute();
            var failed = result.Statuses.Where(st => st.Health == Core.Features.FeatureHealth.Error).ToList();
            foreach (var st in failed)
                Console.Error.WriteLine($"Feature failed: {session.Doc.Features.FirstOrDefault(f => f.Id == st.FeatureId)?.Name ?? st.FeatureId}: {st.Message}");
            if (failed.Count > 0) return 3;
        }
        if (o.Save != null) { session.Save(o.Save); Console.WriteLine($"Saved {o.Save}"); }
        if (o.Export != null)
        {
            var st = session.Call("export.file", new Dictionary<string, object?> { ["file_path"] = o.Export });
            Console.WriteLine(st == Core.Ops.OpStatus.Finished ? $"Exported {o.Export}" : "Export failed.");
        }
        if (o.RenderAnimation != null)
        {
            if (o.Render == null) { Console.Error.WriteLine("--render-animation needs --render <file.avi|file.gif|frames/%04d.png>."); return 2; }
            if (!RenderAnimationHeadless(session, o)) return 1;
        }
        else if (o.Render != null)
        {
            RenderHeadless(session, o);
        }
        if (o.Headless || ((o.Script != null || o.Export != null || o.Render != null || o.Save != null) && o.Screenshot == null && !args.Contains("--gui")))
            return 0;

        // From here on the window is up: every command, every message shown and every feature that fails goes into the
        // log with its settings (ActivityLog), so a problem can be looked up in TarazedCad.log afterwards.
        _ = new Core.Session.ActivityLog(session, Console.Out);
        return UI.AppHost.Run(session, new UI.AppHostOptions
        {
            ScreenshotPath = o.Screenshot, ScreenshotFrames = o.Frames, Scale = o.Scale, Theme = o.Theme, Workspace = o.Workspace,
            KernelDescription = kernelInfo, StartupCommands = o.Exec, LogPath = WindowsConsole.LogPath, BackgroundPreviews = o.BackgroundPreviews,
            // A design opened in another tab is a session of its own on the same kernel, logged as the first is.
            NewSession = () => { var s = new CadSession(kernel); _ = new Core.Session.ActivityLog(s, Console.Out); return s; },
            // The Welcome dialog, when the window opens with nothing asked of it (and its checkbox has not turned it off).
            Welcome = o.File == null && o.Script == null && o.Screenshot == null && o.Render == null && o.Export == null && o.Save == null && o.Exec.Count == 0,
        });
    }

    private static void RenderHeadless(CadSession session, Options o)
    {
        session.Doc.Render.Environment = o.Environment;
        session.Doc.Render.Width = o.Width; session.Doc.Render.Height = o.Height; session.Doc.Render.Samples = o.Samples;
        if (o.Tone is { } tone) session.Doc.Render.ToneMapping = tone;
        if (o.Style is { } style) session.Doc.Render.Style = style;
        if (o.Device is { } device) session.Doc.Render.Device = device;
        // Named views as directions from the model toward the camera, slightly raised; "top" is tilted a hair off
        // vertical so the camera's up direction stays defined.
        var dir = o.View.ToLowerInvariant() switch
        {
            "front" => new Vec3d(0, -1, 0.15), "top" => new Vec3d(0.01, -0.01, 1), "right" => new Vec3d(1, 0, 0.15),
            "left-iso" or "iso-left" => new Vec3d(-1, -1.1, 0.75),
            "iso" => new Vec3d(1, -1.25, 0.85),
            var v => ParseDirection(v) ?? throw new ArgumentException($"Unknown view '{o.View}' (iso, left-iso, front, top, right or x,y,z toward the camera)."),
        };
        // dir points from the model towards the camera; FrameAll takes the viewing direction.
        var cam = RenderService.FrameAll(session, -dir, MathX.Rad(35), o.Width / (double)o.Height);
        var scene = RenderService.BuildScene(session, cam);
        var settings = RenderService.Settings(session.Doc.Render);
        var sw = Stopwatch.StartNew();
        using var tracer = new PathTracer(scene, settings);
        Console.WriteLine($"Device: {tracer.Device}");
        var lastReport = 0.0;
        var img = tracer.Render(default, new Progress<RenderProgress>(p =>
        {
            if (p.SecondsElapsed - lastReport > 5) { lastReport = p.SecondsElapsed; Console.WriteLine($"  pass {p.Pass}/{p.TotalPasses}  {p.RaysPerSecond / 1e6:F2} Mrays/s"); }
        }));
        // The path tracer's image is linear HDR; exposure and tone mapping bring it into 8-bit sRGB for the PNG.
        img.SavePng(o.Render!, settings.Exposure, settings.ToneMapping);
        Console.WriteLine($"Rendered {o.Render} ({o.Width}×{o.Height}, {session.Doc.Render.Style}, {settings.SamplesPerPixel} spp, {o.Environment}, {tracer.Device}) in {sw.Elapsed.TotalSeconds:F1}s");
    }

    /// <summary>--render-animation: renders the frames into --render (AVI, GIF or an image sequence), reporting each frame.</summary>
    private static bool RenderAnimationHeadless(CadSession session, Options o)
    {
        session.Doc.Render.Environment = o.Environment;
        if (o.Tone is { } tone) session.Doc.Render.ToneMapping = tone;
        if (o.Style is { } style) session.Doc.Render.Style = style;
        if (o.Device is { } device) session.Doc.Render.Device = device;
        if (Imaging.Video.FrameWriters.Unsupported(o.Render!) is { } why) { Console.Error.WriteLine(why); return false; }
        AnimationPlan plan;
        try
        {
            var options = new AnimationOptions
            {
                Kind = AnimationOptions.ParseKind(o.RenderAnimation!), Frames = o.FramesGiven ? o.Frames : 0, Fps = o.Fps,
                Width = o.Width, Height = o.Height, Samples = o.Samples, TurnDegrees = o.Degrees, ElevationDegrees = o.Elevation,
                StudioFollowsCamera = !o.FixedEnvironment, Source = o.Source, Hold = o.Hold, Return = o.Return,
                ViewDirection = AnimationOptions.ViewDirectionFor(o.View),
            };
            plan = AnimationPlan.Create(session, options);
        }
        catch (Exception e) when (e is FormatException or InvalidOperationException or ArgumentException)
        {
            Console.Error.WriteLine("Animation: " + e.Message);
            return false;
        }
        Console.WriteLine($"Animation: {plan.FrameCount} frames at {plan.FramesPerSecond:0.###} fps ({plan.DurationSeconds:0.##} s), {o.Width}×{o.Height}, {o.Samples} spp, {o.Environment}{(plan.SourceLabel.Length > 0 ? ", " + plan.SourceLabel : "")}");
        string? deviceShown = null;
        var result = AnimationExport.Render(plan, o.Render!, new Imaging.Video.FrameWriterOptions { Quality = o.Quality }, default, p =>
        {
            if (p.Pass is { } pass && pass.Device != deviceShown) Console.WriteLine($"  device: {deviceShown = pass.Device}");
            if (p.Pass != null || p.Frame == 0) return;
            Console.WriteLine($"  frame {p.Frame}/{p.FrameCount} done  {p.SecondsElapsed:F1}s{(p.SecondsRemaining is { } r ? $"  ~{r:F0}s left" : "")}");
        });
        Console.WriteLine(result.Summary());
        return !result.Cancelled;
    }

    /// <summary>"x,y,z": direction from the model toward the camera.</summary>
    private static Vec3d? ParseDirection(string text)
    {
        var parts = text.Split(',');
        if (parts.Length != 3) return null;
        var v = new double[3];
        for (int i = 0; i < 3; i++)
            if (!double.TryParse(parts[i].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v[i])) return null;
        var d = new Vec3d(v[0], v[1], v[2]);
        return d.LengthSquared > 1e-12 ? d : null;
    }

    private static string? FindSample(string name)
    {
        foreach (var dir in new[] { Path.Combine(AppContext.BaseDirectory, "samples"), Path.Combine(Directory.GetCurrentDirectory(), "samples") })
        {
            var p = Path.Combine(dir, name);
            if (File.Exists(p)) return p;
        }
        Console.Error.WriteLine($"Sample {name} not found.");
        return null;
    }

    private static Options Parse(string[] args)
    {
        var o = new Options();
        for (int i = 0; i < args.Length; i++)
        {
            // Options are matched exactly and take their value from the next argument; an argument without a leading
            // '-' is the file to open.
            string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{args[i]} needs a value.");
            // Numbers in the invariant culture. A bad value is a command-line error (usage, exit code 2), not a crash.
            int Int()
            {
                var name = args[i]; var v = Next();
                return int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n
                    : throw new ArgumentException($"{name} needs a whole number, not '{v}'.");
            }
            double Number()
            {
                var name = args[i]; var v = Next();
                return double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var x) && double.IsFinite(x) ? x
                    : throw new ArgumentException($"{name} needs a number, not '{v}'.");
            }
            switch (args[i])
            {
                case "--script": o.Script = Next(); break;
                case "--save": o.Save = Next(); break;
                case "--export": o.Export = Next(); break;
                case "--render": o.Render = Next(); break;
                case "--width": o.Width = Int(); break;
                case "--height": o.Height = Int(); break;
                case "--samples": o.Samples = Int(); break;
                case "--env": o.Environment = Next(); break;
                case "--style":
                    var sn = Next();
                    o.Style = Enum.TryParse<Rendering.RenderStyle>(sn, true, out var rs) ? rs
                        : throw new ArgumentException($"Unknown style '{sn}' ({string.Join(", ", Enum.GetNames<Rendering.RenderStyle>()).ToLowerInvariant()}).");
                    break;
                case "--device":
                    var dn = Next();
                    o.Device = Enum.TryParse<Rendering.RenderDevice>(dn, true, out var rd) ? rd
                        : throw new ArgumentException($"Unknown device '{dn}' (auto, cpu, gpu).");
                    break;
                case "--view": o.View = Next(); break;
                case "--tone":
                    o.Tone = Next().ToLowerInvariant() switch
                    {
                        "none" => Imaging.ToneMapping.None, "filmic" or "aces" => Imaging.ToneMapping.Filmic, "agx" => Imaging.ToneMapping.AgX,
                        "agx-contrast" or "agx-high" => Imaging.ToneMapping.AgXContrast,
                        var x => throw new ArgumentException($"Unknown tone mapping '{x}' (none, filmic, agx, agx-contrast)."),
                    };
                    break;
                case "--kernel":
                    // One exact kernel, TarazedCad's own: every name but "mesh" is it.
                    o.Kernel = Next().ToLowerInvariant() == "mesh" ? KernelChoice.Mesh : KernelChoice.Auto;
                    break;
                case "--headless": o.Headless = true; break;
                case "--strict": o.Strict = true; break;
                case "--features-off": o.FeaturesOff = Next(); break;
                case "--screenshot": o.Screenshot = Next(); break;
                case "--frames": o.Frames = Int(); o.FramesGiven = true; break;
                case "--render-animation": o.RenderAnimation = Next(); break;
                case "--fps": o.Fps = Number(); break;
                case "--quality": o.Quality = Math.Clamp(Int(), 1, 100); break;
                case "--elevation": o.Elevation = Number(); break;
                case "--degrees": o.Degrees = Number(); break;
                case "--source": o.Source = Next(); break;
                case "--fixed-env": o.FixedEnvironment = true; break;
                case "--hold": o.Hold = Int(); break;
                case "--return": o.Return = true; break;
                case "--scale": o.Scale = (float)Number(); break;
                case "--demo": o.Demo = true; break;
                case "--background-previews": o.BackgroundPreviews = true; break;
                case "--theme": o.Theme = Next(); break;
                case "--workspace": o.Workspace = Next(); break;
                case "--exec": o.Exec.Add(Next()); break;
                // Handled in Run from the raw arguments.
                case "--gui": case "--help": case "-h": break;
                default:
                    if (args[i].StartsWith('-')) throw new ArgumentException($"Unknown option {args[i]}");
                    o.File = args[i];
                    break;
            }
        }
        return o;
    }

    private const string KernelUsage = @"  --kernel auto|mesh         geometry kernel (default auto: TarazedCad's own exact kernel, the Tarazed kernel;
                              mesh: the built-in mesh kernel, which makes bodies of flat triangles)
";

    private static void PrintUsage() => Console.WriteLine(@"Usage: TarazedCad [file.apx|file.step|file.stl|script.apxs] [options]
" + KernelUsage + @"  --script <file.apxs>        run a console script (ops.* calls, param assignments)
  --demo                      build the sample rocket
  --save <file.apx>           save the design (with full history)
  --export <file.step|stl|obj> export visible bodies
  --render <file.png>         path-trace a photo-box render (--width --height --samples --env ""<preset>""
                              --view iso|left-iso|front|top|right|x,y,z  --tone filmic|agx|agx-contrast|none
                              --style realistic|clay|cartoon|technical|blueprint|sketch
                              --device auto|cpu|gpu: GPU = OpenGL 4.3 compute, falls back to the CPU with the reason)
  --render-animation <kind>   render an animation into --render out.avi | preview.gif | frames/%04d.png
                              kind: turntable, explode, joint, gltf, explode+turntable
                              --frames N (0/omitted = auto) --fps 30 --quality 90 --degrees 360 --elevation 25
                              --source <joint or glTF animation> --hold N --return --fixed-env
                              (plus --width --height --samples --env --view --tone --style --device as for --render)
  --headless                  do not open the window
  --strict                    exit with code 3 if any timeline feature failed (CI)
  --features-off <ids|all>    switch feature sets off for this run only (sheet_metal,drawings,... or all)
  --screenshot <file.png>     open the UI, render a few frames, save a screenshot and exit (--frames N --scale S)
  --background-previews       in a screenshot run too, work dialog previews out apart from the window (as an
                              interactive window does), to shoot one while it is still being worked out
  --theme light|dark  --workspace design|render|drawing
  --exec ""ops.sketch.edit(sketch='Sketch1')""   run a console line once the UI is up, or after the script/file
                              in batch runs (repeatable)");
}
