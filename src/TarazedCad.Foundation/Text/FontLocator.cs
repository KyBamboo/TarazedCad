using System.Diagnostics;

namespace TarazedCad.Text;

/// <summary>
/// Finds system fonts for the UI: a proportional sans-serif face and a monospace face. Only TrueType-outline fonts
/// can be used (see <see cref="TrueTypeFont"/>), so CFF-flavoured .otf files are skipped.
/// Search order per platform: the <c>TARAZEDCAD_UI_FONT</c> / <c>TARAZEDCAD_MONO_FONT</c> environment variables,
/// Windows <c>segoeui.ttf</c>/<c>consola.ttf</c>, macOS system fonts, and on Linux fontconfig (<c>fc-match</c>) followed by
/// well-known install locations (Noto, Ubuntu, Roboto, Liberation, DejaVu...) and finally a scan of the font directories.
/// </summary>
public static class FontLocator
{
    /// <summary>Environment variable overriding the UI font file.</summary>
    public const string UiFontEnvironmentVariable = "TARAZEDCAD_UI_FONT";
    /// <summary>Environment variable overriding the monospace font file.</summary>
    public const string MonoFontEnvironmentVariable = "TARAZEDCAD_MONO_FONT";

    private static readonly object s_lock = new();
    private static (string? Path, TrueTypeFont? Font)? s_ui, s_mono;
    private static IReadOnlyList<TrueTypeFont>? s_fallbacks;

    /// <summary>Path of the font that <see cref="LoadUiFont"/> uses, or null when none was found.</summary>
    public static string? FindUiFontPath() => ResolveUi().Path;

    /// <summary>Path of the font that <see cref="LoadMonoFont"/> uses, or null when none was found.</summary>
    public static string? FindMonoFontPath() => ResolveMono().Path;

    /// <summary>The proportional UI font (cached), or null when the system has no usable TrueType sans-serif font.</summary>
    public static TrueTypeFont? LoadUiFont() => ResolveUi().Font;

    /// <summary>The monospace font (cached), or null when none was found.</summary>
    public static TrueTypeFont? LoadMonoFont() => ResolveMono().Font;

    /// <summary>
    /// Wide-coverage fonts used for glyphs the primary font lacks (arrows, math, dingbats): DejaVu Sans, Segoe UI Symbol,
    /// Arial Unicode MS, Noto Sans Symbols, whichever exist. May be empty.
    /// </summary>
    public static IReadOnlyList<TrueTypeFont> LoadFallbackFonts()
    {
        lock (s_lock)
        {
            if (s_fallbacks != null) return s_fallbacks;
            var list = new List<TrueTypeFont>();
            foreach (var p in FallbackCandidates())
            {
                var f = TryLoad(p, requireLatin: false);
                if (f != null) list.Add(f);
                if (list.Count >= 3) break;
            }
            return s_fallbacks = list;
        }
    }

    /// <summary>Human readable summary for logs.</summary>
    public static string Describe() =>
        $"UI font: {FindUiFontPath() ?? "<none>"}; mono font: {FindMonoFontPath() ?? "<none>"}";

    // Each search runs once per process; the result (even "none found") is cached under the lock.
    private static (string? Path, TrueTypeFont? Font) ResolveUi()
    {
        lock (s_lock) return s_ui ??= Resolve(UiFontEnvironmentVariable, UiCandidates(), requireLatin: true);
    }

    private static (string? Path, TrueTypeFont? Font) ResolveMono()
    {
        lock (s_lock) return s_mono ??= Resolve(MonoFontEnvironmentVariable, MonoCandidates(), requireLatin: true);
    }

    private static (string? Path, TrueTypeFont? Font) Resolve(string envVar, IEnumerable<string> candidates, bool requireLatin)
    {
        var env = Environment.GetEnvironmentVariable(envVar);
        if (!string.IsNullOrWhiteSpace(env))
        {
            var f = TryLoad(env.Trim(), requireLatin);
            if (f != null) return (env.Trim(), f);
        }
        foreach (var path in candidates)
        {
            var f = TryLoad(path, requireLatin);
            if (f != null) return (path, f);
        }
        return (null, null);
    }

    private static TrueTypeFont? TryLoad(string? path, bool requireLatin)
    {
        if (string.IsNullOrEmpty(path)) return null;
        try
        {
            if (!File.Exists(path)) return null;
            var f = TrueTypeFont.Load(path);
            // Rejects symbol and non-Latin fonts that happen to match a name: the UI needs letters, digits and space.
            if (requireLatin && !(f.HasGlyph('A') && f.HasGlyph('g') && f.HasGlyph('0') && f.HasGlyph(' '))) return null;
            return f;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or InvalidDataException
                                      or ArgumentException or IndexOutOfRangeException)
        {
            return null; // CFF .otf, damaged, collection index issues... try the next candidate
        }
    }

    // ------------------------------------------------------------------ candidate lists

    private static IEnumerable<string> UiCandidates()
    {
        if (OperatingSystem.IsWindows())
        {
            var fonts = WindowsFontDir();
            foreach (var n in new[] { "segoeui.ttf", "tahoma.ttf", "arial.ttf", "verdana.ttf", "calibri.ttf" })
                yield return Path.Combine(fonts, n);
        }
        else if (OperatingSystem.IsMacOS())
        {
            foreach (var p in new[]
                     {
                         "/System/Library/Fonts/SFNS.ttf", "/System/Library/Fonts/Helvetica.ttc", "/System/Library/Fonts/HelveticaNeue.ttc",
                         "/System/Library/Fonts/Supplemental/Arial.ttf", "/Library/Fonts/Arial.ttf", "/System/Library/Fonts/Supplemental/Verdana.ttf",
                         "/System/Library/Fonts/Supplemental/Tahoma.ttf", "/Library/Fonts/Arial Unicode.ttf",
                     })
                yield return p;
        }
        else
        {
            var fc = FcMatch("sans-serif:regular:fontformat=TrueType") ?? FcMatch("sans-serif:fontformat=TrueType");
            // DejaVu is fontconfig's last-resort answer and is wide; prefer a nicer installed face first.
            bool fcIsDejaVu = fc != null && Path.GetFileName(fc).StartsWith("DejaVu", StringComparison.OrdinalIgnoreCase);
            if (fc != null && !fcIsDejaVu) yield return fc;
            foreach (var p in LinuxSansPaths()) yield return p;
            if (fc != null && fcIsDejaVu) yield return fc;
            foreach (var p in ScanLinux(preferMono: false)) yield return p;
        }
    }

    private static IEnumerable<string> MonoCandidates()
    {
        if (OperatingSystem.IsWindows())
        {
            var fonts = WindowsFontDir();
            foreach (var n in new[] { "consola.ttf", "lucon.ttf", "cour.ttf" }) yield return Path.Combine(fonts, n);
        }
        else if (OperatingSystem.IsMacOS())
        {
            foreach (var p in new[]
                     {
                         "/System/Library/Fonts/Menlo.ttc", "/System/Library/Fonts/Monaco.ttf", "/System/Library/Fonts/Supplemental/Courier New.ttf",
                         "/Library/Fonts/Courier New.ttf", "/System/Library/Fonts/Courier.ttc",
                     })
                yield return p;
        }
        else
        {
            var fc = FcMatch("monospace:regular:fontformat=TrueType") ?? FcMatch("monospace:fontformat=TrueType");
            if (fc != null) yield return fc;
            foreach (var p in LinuxMonoPaths()) yield return p;
            foreach (var p in ScanLinux(preferMono: true)) yield return p;
        }
    }

    private static IEnumerable<string> FallbackCandidates()
    {
        if (OperatingSystem.IsWindows())
        {
            var fonts = WindowsFontDir();
            foreach (var n in new[] { "seguisym.ttf", "segoeui.ttf", "arialuni.ttf", "arial.ttf" }) yield return Path.Combine(fonts, n);
        }
        else if (OperatingSystem.IsMacOS())
        {
            foreach (var p in new[] { "/Library/Fonts/Arial Unicode.ttf", "/System/Library/Fonts/Supplemental/Arial Unicode.ttf", "/System/Library/Fonts/Apple Symbols.ttf" })
                yield return p;
        }
        else
        {
            foreach (var dir in LinuxFontDirs())
                foreach (var n in new[] { "dejavu/DejaVuSans.ttf", "DejaVuSans.ttf", "TTF/DejaVuSans.ttf", "truetype/dejavu/DejaVuSans.ttf",
                                          "truetype/noto/NotoSansSymbols-Regular.ttf", "truetype/freefont/FreeSans.ttf" })
                    yield return Path.Combine(dir, n);
        }
    }

    private static string WindowsFontDir()
    {
        var win = Environment.GetEnvironmentVariable("WINDIR") ?? Environment.GetEnvironmentVariable("SystemRoot") ?? @"C:\Windows";
        return Path.Combine(win, "Fonts");
    }

    private static IEnumerable<string> LinuxFontDirs()
    {
        var home = Environment.GetEnvironmentVariable("HOME");
        yield return "/usr/share/fonts";
        yield return "/usr/local/share/fonts";
        yield return "/usr/share/fonts/truetype";
        if (!string.IsNullOrEmpty(home))
        {
            yield return Path.Combine(home, ".fonts");
            yield return Path.Combine(home, ".local/share/fonts");
        }
    }

    private static IEnumerable<string> LinuxSansPaths()
    {
        string[] names =
        {
            "truetype/noto/NotoSans-Regular.ttf", "noto/NotoSans-Regular.ttf", "truetype/ubuntu/Ubuntu-R.ttf", "truetype/ubuntu-font-family/Ubuntu-R.ttf",
            "truetype/roboto/unhinted/RobotoTTF/Roboto-Regular.ttf", "truetype/roboto/Roboto-Regular.ttf", "roboto/Roboto-Regular.ttf",
            "truetype/cantarell/Cantarell-Regular.ttf", "truetype/open-sans/OpenSans-Regular.ttf", "opensans/OpenSans-Regular.ttf",
            "truetype/liberation/LiberationSans-Regular.ttf", "truetype/liberation2/LiberationSans-Regular.ttf", "liberation/LiberationSans-Regular.ttf",
            "liberation-sans/LiberationSans-Regular.ttf", "TTF/LiberationSans-Regular.ttf",
            "truetype/dejavu/DejaVuSans.ttf", "dejavu/DejaVuSans.ttf", "TTF/DejaVuSans.ttf", "dejavu-sans-fonts/DejaVuSans.ttf",
            "truetype/freefont/FreeSans.ttf",
        };
        foreach (var dir in LinuxFontDirs())
            foreach (var n in names)
                yield return Path.Combine(dir, n);
    }

    private static IEnumerable<string> LinuxMonoPaths()
    {
        string[] names =
        {
            "truetype/dejavu/DejaVuSansMono.ttf", "dejavu/DejaVuSansMono.ttf", "TTF/DejaVuSansMono.ttf", "dejavu-sans-mono-fonts/DejaVuSansMono.ttf",
            "truetype/liberation/LiberationMono-Regular.ttf", "truetype/liberation2/LiberationMono-Regular.ttf", "liberation/LiberationMono-Regular.ttf",
            "liberation-mono/LiberationMono-Regular.ttf", "TTF/LiberationMono-Regular.ttf",
            "truetype/noto/NotoSansMono-Regular.ttf", "truetype/ubuntu/UbuntuMono-R.ttf", "truetype/freefont/FreeMono.ttf",
        };
        foreach (var dir in LinuxFontDirs())
            foreach (var n in names)
                yield return Path.Combine(dir, n);
    }

    /// <summary>Last resort: walk the font directories for any regular-weight upright TrueType face of the wanted kind.</summary>
    private static IEnumerable<string> ScanLinux(bool preferMono)
    {
        int seen = 0;
        foreach (var dir in LinuxFontDirs())
        {
            if (!Directory.Exists(dir)) continue;
            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(dir, "*.ttf", SearchOption.AllDirectories); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
            foreach (var f in files)
            {
                if (++seen > 4000) yield break;
                // Skip non-regular styles by file name. The last test relies on && binding tighter than ||: it skips
                // serif faces, but not names like "SansSerif".
                var n = Path.GetFileNameWithoutExtension(f);
                if (n.Contains("Bold", StringComparison.OrdinalIgnoreCase) || n.Contains("Italic", StringComparison.OrdinalIgnoreCase) ||
                    n.Contains("Oblique", StringComparison.OrdinalIgnoreCase) || n.Contains("Light", StringComparison.OrdinalIgnoreCase) ||
                    n.Contains("Condensed", StringComparison.OrdinalIgnoreCase) || n.Contains("Emoji", StringComparison.OrdinalIgnoreCase) ||
                    n.Contains("Serif", StringComparison.OrdinalIgnoreCase) && !n.Contains("Sans", StringComparison.OrdinalIgnoreCase)) continue;
                bool mono = n.Contains("Mono", StringComparison.OrdinalIgnoreCase) || n.Contains("Courier", StringComparison.OrdinalIgnoreCase);
                if (mono != preferMono) continue;
                yield return f;
            }
        }
    }

    private static string? FcMatch(string pattern)
    {
        try
        {
            var psi = new ProcessStartInfo("fc-match")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            // "fc-match -f '%{file}\n' pattern" prints just the path of fontconfig's best match.
            psi.ArgumentList.Add("-f");
            psi.ArgumentList.Add("%{file}\n");
            psi.ArgumentList.Add(pattern);
            using var p = Process.Start(psi);
            if (p == null) return null;
            // Both pipes are drained asynchronously so a chatty process cannot block on a full buffer; give up after
            // 2.5 s rather than stall start-up.
            var outTask = p.StandardOutput.ReadToEndAsync();
            p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(2500)) { try { p.Kill(); } catch (InvalidOperationException) { } return null; }
            var line = outTask.GetAwaiter().GetResult().Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim();
            return string.IsNullOrEmpty(line) || !File.Exists(line) ? null : line;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or PlatformNotSupportedException)
        {
            return null; // fontconfig not installed (or no way to start a program at all: a browser)
        }
    }
}
