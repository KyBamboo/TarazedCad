using System.Diagnostics;
using TarazedCad.Core.Data;
using TarazedCad.Core.Eval;
using TarazedCad.Core.Features;
using TarazedCad.Core.IO;
using TarazedCad.Core.Rna;
using TarazedCad.Kernel;

namespace TarazedCad.Core.Ops;

/// <summary>A slicer program: its name and the executable (or macOS .app bundle) that opens a 3MF file.</summary>
public sealed record SlicerApp(string Name, string Path);

/// <summary>
/// Finds an installed slicer for 3D Print: the one set in Document Settings → 3D Print, otherwise the first of
/// OrcaSlicer, Bambu Studio, PrusaSlicer and UltiMaker Cura found in their default install folders (Windows: Program
/// Files and the per-user Programs folder; macOS: Applications; Linux: the PATH).
/// </summary>
public static class Slicers
{
    /// <summary>Preference: the slicer program to use (path to its .exe or .app); empty = the first one found.</summary>
    public static string PreferencePath { get; set; } = "";

    /// <summary>Known slicers in order of preference: Windows paths under an install root (a '*' matches a version), Linux commands, macOS bundle.</summary>
    public static readonly IReadOnlyList<(string Name, string[] Windows, string[] Commands, string MacApp)> Known = new[]
    {
        ("OrcaSlicer", new[] { @"OrcaSlicer\orca-slicer.exe" }, new[] { "orca-slicer", "OrcaSlicer" }, "OrcaSlicer.app"),
        ("Bambu Studio", new[] { @"Bambu Studio\bambu-studio.exe" }, new[] { "bambu-studio" }, "BambuStudio.app"),
        ("PrusaSlicer", new[] { @"Prusa3D\PrusaSlicer\prusa-slicer.exe" }, new[] { "prusa-slicer" }, "PrusaSlicer.app"),
        ("UltiMaker Cura", new[] { @"UltiMaker Cura *\UltiMaker-Cura.exe", @"Ultimaker Cura *\Cura.exe" }, new[] { "UltiMaker-Cura", "cura" }, "UltiMaker Cura.app"),
    };

    // The settings panel calls Installed() while it is drawn; probing the disk every frame would be slow, so results
    // are kept for 5 s.
    private static (DateTime At, List<SlicerApp> Apps)? s_cache;

    /// <summary>Installed slicers in order of preference (looked up at most every few seconds).</summary>
    public static IReadOnlyList<SlicerApp> Installed()
    {
        if (s_cache is { } c && DateTime.UtcNow - c.At < TimeSpan.FromSeconds(5)) return c.Apps;
        List<SlicerApp> apps;
        if (OperatingSystem.IsWindows())
        {
            var roots = new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"),
            };
            apps = FindInFolders(roots.Where(r => !string.IsNullOrEmpty(r)).Distinct(StringComparer.OrdinalIgnoreCase));
        }
        else if (OperatingSystem.IsMacOS())
            apps = Known.Select(k => (k.Name, Path: System.IO.Path.Combine("/Applications", k.MacApp))).Where(k => Directory.Exists(k.Path))
                .Select(k => new SlicerApp(k.Name, k.Path)).ToList();
        else
            apps = FindOnPath((Environment.GetEnvironmentVariable("PATH") ?? "").Split(System.IO.Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries));
        s_cache = (DateTime.UtcNow, apps);
        return apps;
    }

    /// <summary>Windows layout: the known slicers under the given install roots (the newest version folder when a '*' matches several).</summary>
    public static List<SlicerApp> FindInFolders(IEnumerable<string> roots)
    {
        var found = new List<SlicerApp>();
        var rootList = roots.ToList();
        foreach (var (name, windows, _, _) in Known)
        {
            string? hit = null;
            foreach (var root in rootList)
            {
                foreach (var rel in windows)
                {
                    // Walk the relative path one folder at a time; a folder name with '*' expands to every match,
                    // sorted descending by name so the highest version number is tried first. The last part is
                    // the executable file name.
                    var parts = rel.Split('\\');
                    IEnumerable<string> dirs = new[] { root };
                    foreach (var part in parts[..^1])
                        dirs = dirs.SelectMany(d => part.Contains('*')
                            ? (Directory.Exists(d) ? Directory.GetDirectories(d, part).OrderByDescending(x => x, StringComparer.OrdinalIgnoreCase) : Enumerable.Empty<string>())
                            : new[] { System.IO.Path.Combine(d, part) });
                    hit = dirs.Select(d => System.IO.Path.Combine(d, parts[^1])).FirstOrDefault(File.Exists);
                    if (hit != null) break;
                }
                if (hit != null) break;
            }
            if (hit != null) found.Add(new SlicerApp(name, hit));
        }
        return found;
    }

    /// <summary>Linux layout: the known slicers' commands on the given PATH folders.</summary>
    public static List<SlicerApp> FindOnPath(IEnumerable<string> pathDirs)
    {
        var dirs = pathDirs.ToList();
        var found = new List<SlicerApp>();
        foreach (var (name, _, commands, _) in Known)
        {
            var hit = commands.SelectMany(c => dirs.Select(d => System.IO.Path.Combine(d, c))).FirstOrDefault(File.Exists);
            if (hit != null) found.Add(new SlicerApp(name, hit));
        }
        return found;
    }

    /// <summary>
    /// The slicer to use: the preference when set (null with <paramref name="problem"/> when it does not exist),
    /// otherwise the first installed one (null with a problem when there is none).
    /// </summary>
    public static SlicerApp? Resolve(string preference, IReadOnlyList<SlicerApp> installed, out string? problem)
    {
        problem = null;
        var pref = preference.Trim().Trim('"');
        if (pref.Length > 0)
        {
            if (File.Exists(pref) || (pref.EndsWith(".app", StringComparison.OrdinalIgnoreCase) && Directory.Exists(pref)))
            {
                var known = installed.FirstOrDefault(a => string.Equals(System.IO.Path.GetFullPath(a.Path), System.IO.Path.GetFullPath(pref), StringComparison.OrdinalIgnoreCase));
                return known ?? new SlicerApp(System.IO.Path.GetFileNameWithoutExtension(pref), pref);
            }
            problem = $"The slicer set in Document Settings → 3D Print was not found: {pref}";
            return null;
        }
        if (installed.Count > 0) return installed[0];
        problem = "No slicer found. Install " + string.Join(", ", Known.Select(k => k.Name).SkipLast(1)) + " or " + Known[^1].Name +
                  ", or set the slicer under Document Settings → 3D Print.";
        return null;
    }

    /// <summary>Opens <paramref name="file"/> in the slicer (a running OrcaSlicer/Bambu Studio picks it up in its open window).</summary>
    public static void Launch(SlicerApp app, string file)
    {
        ProcessStartInfo psi;
        // macOS app bundles are folders, not executables: "open -a <bundle> <file>" asks the system to open the file
        // with that app. Elsewhere the executable is started with the file as its argument. ArgumentList quotes
        // each argument, so paths with spaces are safe.
        if (OperatingSystem.IsMacOS() && app.Path.EndsWith(".app", StringComparison.OrdinalIgnoreCase))
        {
            psi = new ProcessStartInfo("open");
            psi.ArgumentList.Add("-a"); psi.ArgumentList.Add(app.Path); psi.ArgumentList.Add(file);
        }
        else
        {
            psi = new ProcessStartInfo(app.Path) { WorkingDirectory = System.IO.Path.GetDirectoryName(app.Path) ?? "" };
            psi.ArgumentList.Add(file);
        }
        psi.UseShellExecute = false;
        using var _ = Process.Start(psi);
    }
}

/// <summary>
/// 3D Print (Fusion's Utilities → Make → 3D Print): the selected bodies, or every visible body, written as a 3MF file
/// and opened in the slicer. The file goes to a temporary folder unless a path is given; the slicer is the one set in
/// Document Settings → 3D Print or the first installed of OrcaSlicer, Bambu Studio, PrusaSlicer and UltiMaker Cura.
/// </summary>
[Operator("export.3d_print", "3D Print...", Description = "Send the selected bodies (or every visible body) to a slicer as a 3MF file: the slicer set in Document Settings → 3D Print, or the first installed of OrcaSlicer, Bambu Studio, PrusaSlicer and UltiMaker Cura.",
    Icon = "print3d", Flags = OpFlags.Register)]
public sealed class ThreeDPrintOp : Operator
{
    [Prop("File Path", Subtype = PropSubtype.FilePath, Description = "Where to save the 3MF file; empty = a temporary file named after the body (or design).")]
    public string FilePath { get; set; } = "";
    [Prop("Refinement", Description = "Largest distance of the triangles from the true surface, in mm.", Min = 0.001, Max = 1)]
    public double Deviation { get; set; } = 0.01;
    [Prop("Open in Slicer", Description = "Off: only write the 3MF file.")]
    public bool OpenInSlicer { get; set; } = true;

    /// <summary>The 3MF file written by the last run.</summary>
    public string? WrittenPath { get; private set; }

    public override OpStatus Execute(OpContext ctx)
    {
        var s = ctx.Session;
        var selected = ctx.Selection.OfKind(SelKind.Body).Select(x => x.Key).ToHashSet();
        var bodies = s.State.Bodies.Where(b => (selected.Count == 0 || selected.Contains(b.Key)) && ExportOp.BodyIsVisible(ctx.Doc, b)).ToList();
        if (bodies.Count == 0) return Fail(ctx, selected.Count > 0 ? "The selected bodies are hidden." : "Nothing to print: no visible bodies.");
        // Finer than the export default (0.1 rad ≈ 5.7° between neighbouring facets), so printed curves are smooth.
        var tess = new TessellationOptions { LinearDeflection = Deviation, AngularDeflection = 0.1 };
        var ev = new EvalContext(s.Kernel, ctx.Doc, s.State, new RemoveFeature(), s.Result!.Parameters, tess);
        var name = bodies.Count == 1 ? ev.BodyName(bodies[0]) : ctx.Doc.Name;
        var path = string.IsNullOrWhiteSpace(FilePath) ? TempPath(name) : FilePath;
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path))!);
            ExportOp.ReportLeaky(ctx, ThreeMf.Write(path, ExportOp.ThreeMfBodies(ctx.Doc, s, ev, bodies, tess), ctx.Doc.Name));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Fail(ctx, $"Could not write {path}: {e.Message}"); }
        WrittenPath = path;
        var what = bodies.Count == 1 ? name : $"{bodies.Count} bodies";
        if (!OpenInSlicer) { ctx.Report(ReportLevel.Info, $"Wrote {what} to {path}"); return OpStatus.Finished; }
        // A missing or failing slicer is only a warning: the 3MF file was written, so the command still succeeded.
        var slicer = Slicers.Resolve(Slicers.PreferencePath, Slicers.Installed(), out var problem);
        if (slicer == null) { ctx.Report(ReportLevel.Warning, $"{problem} The 3MF file is at {path}"); return OpStatus.Finished; }
        try { Slicers.Launch(slicer, path); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            ctx.Report(ReportLevel.Warning, $"Could not start {slicer.Name} ({e.Message}). The 3MF file is at {path}");
            return OpStatus.Finished;
        }
        ctx.Report(ReportLevel.Info, $"Sent {what} to {slicer.Name} ({System.IO.Path.GetFileName(path)})");
        return OpStatus.Finished;
    }

    /// <summary>A file in the temporary folder named after the design or body; a numbered name when that file is in use.</summary>
    private static string TempPath(string name)
    {
        var safe = string.Concat(name.Select(ch => System.IO.Path.GetInvalidFileNameChars().Contains(ch) || ch is '/' or '\\' or ':' ? '_' : ch)).Trim();
        if (safe.Length == 0) safe = "TarazedCad";
        var dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "TarazedCad", "3D Print");
        // A file still open in the slicer (locked on Windows) cannot be overwritten, so try "name (2).3mf" and so on;
        // after 50 tries the last name is returned regardless.
        for (int i = 1; ; i++)
        {
            var p = System.IO.Path.Combine(dir, i == 1 ? safe + ".3mf" : $"{safe} ({i}).3mf");
            if (!File.Exists(p) || CanWrite(p) || i > 50) return p;
        }
    }

    // Probe: opening for exclusive read/write fails while another process has the file open.
    private static bool CanWrite(string path)
    {
        try { using var _ = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None); return true; }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }
}
