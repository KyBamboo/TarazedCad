using System.Buffers.Binary;
using System.Text;

namespace TarazedCad.Text;

/// <summary>One installed font face found by <see cref="FontCatalog"/>.</summary>
/// <param name="Family">Typographic family (name ID 16, else 1), e.g. "Liberation Sans".</param>
/// <param name="Style">Subfamily (name ID 17, else 2), e.g. "Bold Italic".</param>
/// <param name="Path">Font file.</param>
/// <param name="Index">Face index inside a .ttc collection (0 for plain fonts).</param>
/// <param name="Weight">OS/2 usWeightClass (400 regular, 700 bold).</param>
/// <param name="Width">OS/2 usWidthClass (5 = normal; smaller is condensed).</param>
/// <param name="IsCff">PostScript (CFF) outlines: listed but not usable by <see cref="TrueTypeFont"/>.</param>
public sealed record FontFaceInfo(string Family, string Style, string Path, int Index, bool Bold, bool Italic, int Weight, int Width, bool IsCff)
{
    public override string ToString() => $"{Family} {Style}{(IsCff ? " (CFF)" : "")} [{System.IO.Path.GetFileName(Path)}#{Index}]";
}

/// <summary>Result of <see cref="FontCatalog.Resolve"/>.</summary>
/// <param name="Font">The loaded face, or null when no usable font exists at all.</param>
/// <param name="Face">Catalog entry of <paramref name="Font"/> (null for the UI fallback font).</param>
/// <param name="Note">Human readable explanation when the request could not be met exactly (missing family or style,
/// CFF outlines, alias used), else null.</param>
public sealed record FontResolution(TrueTypeFont? Font, FontFaceInfo? Face, string? Note);

/// <summary>
/// Installed fonts by family and style, for sketch text. Scans the system font folders once (only the table directory,
/// 'name', 'head' and 'OS/2' are read, so the scan is cheap) and loads faces on demand (cached).
/// Folders: Windows <c>%WINDIR%\Fonts</c> and the per-user font folder; macOS <c>/System/Library/Fonts</c>,
/// <c>/Library/Fonts</c>, <c>~/Library/Fonts</c>; Linux <c>/usr/share/fonts</c>, <c>/usr/local/share/fonts</c>,
/// <c>~/.fonts</c>, <c>~/.local/share/fonts</c>; plus every folder in <c>TARAZEDCAD_FONT_DIRS</c> (path-separator list).
/// Families missing on this machine fall back through metric-compatible aliases (Arial → Liberation Sans / Arimo,
/// Times New Roman → Liberation Serif, Courier New → Liberation Mono, Calibri → Carlito...), so a document written
/// on Windows lays out with the same advance widths on Linux.
/// </summary>
public static class FontCatalog
{
    /// <summary>Built-in single-stroke engraving font (<see cref="HersheyFont"/>); never a file on disk.</summary>
    public const string HersheySimplex = "Hershey Simplex";

    /// <summary>Default sketch text family: Arial on Windows/macOS, its metric clone on Linux through the alias table.</summary>
    public const string DefaultFamily = "Arial";

    /// <summary>Environment variable with extra font folders.</summary>
    public const string FontDirsEnvironmentVariable = "TARAZEDCAD_FONT_DIRS";

    private static readonly object Gate = new();
    private static List<FontFaceInfo>? s_faces;
    private static readonly List<string> s_extraDirs = new();
    private static readonly Dictionary<(string, int), TrueTypeFont?> s_loaded = new();

    // Substitutes in order of preference. The first entries are metric-compatible clones (identical advance widths:
    // Liberation Sans and Arimo for Arial, Carlito for Calibri, Caladea for Cambria); later ones only look alike.
    private static readonly Dictionary<string, string[]> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Arial"] = new[] { "Liberation Sans", "Arimo", "Helvetica", "Nimbus Sans", "Nimbus Sans L", "FreeSans", "DejaVu Sans" },
        ["Helvetica"] = new[] { "Arial", "Liberation Sans", "Arimo", "Nimbus Sans", "FreeSans", "DejaVu Sans" },
        ["Times New Roman"] = new[] { "Liberation Serif", "Tinos", "Times", "Nimbus Roman", "FreeSerif", "DejaVu Serif" },
        ["Times"] = new[] { "Times New Roman", "Liberation Serif", "Tinos", "Nimbus Roman", "DejaVu Serif" },
        ["Courier New"] = new[] { "Liberation Mono", "Cousine", "Courier", "Nimbus Mono PS", "FreeMono", "DejaVu Sans Mono" },
        ["Courier"] = new[] { "Courier New", "Liberation Mono", "Cousine", "FreeMono", "DejaVu Sans Mono" },
        ["Calibri"] = new[] { "Carlito", "Liberation Sans", "DejaVu Sans" },
        ["Cambria"] = new[] { "Caladea", "Liberation Serif", "DejaVu Serif" },
        ["Consolas"] = new[] { "Liberation Mono", "DejaVu Sans Mono", "Cousine" },
        ["Segoe UI"] = new[] { "Noto Sans", "Open Sans", "Liberation Sans", "DejaVu Sans" },
        ["Verdana"] = new[] { "DejaVu Sans", "Liberation Sans" },
        ["Liberation Sans"] = new[] { "Arial", "Arimo", "Helvetica" },
        ["Liberation Serif"] = new[] { "Times New Roman", "Tinos" },
        ["Liberation Mono"] = new[] { "Courier New", "Cousine" },
        ["DejaVu Sans"] = new[] { "Verdana", "Liberation Sans", "Arial" },
        ["DejaVu Sans Mono"] = new[] { "Consolas", "Liberation Mono", "Courier New" },
        ["sans-serif"] = new[] { "Arial", "Liberation Sans", "Helvetica", "DejaVu Sans", "Noto Sans" },
        ["serif"] = new[] { "Times New Roman", "Liberation Serif", "DejaVu Serif" },
        ["monospace"] = new[] { "Consolas", "Courier New", "Liberation Mono", "DejaVu Sans Mono" },
    };

    /// <summary>Adds a folder to scan (tests, portable installs). Clears the catalog so the next query rescans.</summary>
    public static void AddSearchDirectory(string dir)
    {
        lock (Gate)
        {
            if (!s_extraDirs.Contains(dir)) s_extraDirs.Add(dir);
            s_faces = null;
        }
    }

    /// <summary>Every face found (sorted by family, then style).</summary>
    public static IReadOnlyList<FontFaceInfo> Faces
    {
        get { lock (Gate) return s_faces ??= Scan(); }
    }

    /// <summary>
    /// Family names for a font picker: the built-in Hershey Simplex first, then installed families with TrueType
    /// outlines. Families that only have CFF faces are left out (they cannot be used).
    /// </summary>
    public static IReadOnlyList<string> Families()
    {
        var names = Faces.Where(f => !f.IsCff).Select(f => f.Family).Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
        names.Insert(0, HersheySimplex);
        return names;
    }

    /// <summary>True for the built-in stroke font name (case-insensitive, "Hershey" alone accepted).</summary>
    public static bool IsHershey(string? family) =>
        family != null && (family.Equals(HersheySimplex, StringComparison.OrdinalIgnoreCase) || family.Equals("Hershey", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The installed family a request resolves to: the family itself, else its first installed metric-compatible alias,
    /// else null (the request falls back to the default family).
    /// </summary>
    public static string? InstalledFamily(string family)
    {
        foreach (var name in Candidates(family))
            if (FacesOf(name).Any(f => !f.IsCff)) return FacesOf(name)[0].Family;
        return null;
    }

    private static IEnumerable<string> Candidates(string family)
    {
        yield return family;
        if (Aliases.TryGetValue(family, out var al)) foreach (var a in al) yield return a;
    }

    /// <summary>Styles available for a family (through its alias when not installed): (bold, italic, bold italic).</summary>
    public static (bool Bold, bool Italic, bool BoldItalic) StylesOf(string family)
    {
        var faces = FacesOf(InstalledFamily(family) ?? family).Where(f => !f.IsCff).ToList();
        return (faces.Any(f => f.Bold && !f.Italic), faces.Any(f => f.Italic && !f.Bold), faces.Any(f => f.Bold && f.Italic));
    }

    private static List<FontFaceInfo> FacesOf(string family) =>
        Faces.Where(f => f.Family.Equals(family, StringComparison.OrdinalIgnoreCase)).ToList();

    /// <summary>
    /// Finds and loads the best face for a family and style. Order: the family itself, its aliases, then the default
    /// family and the UI font. Style: exact bold/italic match preferred, regular width, weight closest to 400/700.
    /// A missing style falls back to the closest available face of the family (with a note), never to a synthetic one.
    /// </summary>
    public static FontResolution Resolve(string? family, bool bold, bool italic)
    {
        family = string.IsNullOrWhiteSpace(family) ? DefaultFamily : family.Trim();
        var notes = new List<string>();
        var tried = new List<string> { family };
        if (Aliases.TryGetValue(family, out var al)) tried.AddRange(al);
        if (!tried.Contains(DefaultFamily, StringComparer.OrdinalIgnoreCase)) { tried.Add(DefaultFamily); if (Aliases.TryGetValue(DefaultFamily, out var d)) tried.AddRange(d); }
        bool cffSeen = false;
        foreach (var name in tried.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var faces = FacesOf(name);
            if (faces.Count == 0) continue;
            var usable = faces.Where(f => !f.IsCff).ToList();
            if (usable.Count == 0)
            {
                if (name.Equals(family, StringComparison.OrdinalIgnoreCase)) cffSeen = true;
                continue;
            }
            var face = BestStyle(usable, bold, italic);
            var font = Load(face);
            if (font == null) continue;
            // A metric-compatible alias (Arial → Liberation Sans) lays out identically: not worth a warning.
            bool alias = Candidates(family).Skip(1).Contains(name, StringComparer.OrdinalIgnoreCase);
            if (!name.Equals(family, StringComparison.OrdinalIgnoreCase) && (!alias || cffSeen))
                notes.Add(cffSeen
                    ? $"'{family}' has no TrueType outlines (PostScript/CFF or bitmap glyphs), which sketch text cannot use yet; using {face.Family}."
                    : $"Font '{family}' is not installed; using {face.Family}.");
            if (face.Bold != bold || face.Italic != italic)
                notes.Add($"{face.Family} has no {StyleName(bold, italic)} style; using {face.Style}.");
            return new FontResolution(font, face, notes.Count > 0 ? string.Join(" ", notes) : null);
        }
        var ui = FontLocator.LoadUiFont();
        var why = cffSeen ? $"'{family}' has no TrueType outlines (PostScript/CFF or bitmap glyphs), which sketch text cannot use yet" : $"Font '{family}' is not installed";
        return ui != null
            ? new FontResolution(ui, null, $"{why}; using the UI font {ui.FamilyName}.")
            : new FontResolution(null, null, $"{why} and no TrueType font was found on this system.");
    }

    private static string StyleName(bool bold, bool italic) => (bold, italic) switch
    {
        (true, true) => "Bold Italic",
        (true, false) => "Bold",
        (false, true) => "Italic",
        _ => "Regular",
    };

    private static FontFaceInfo BestStyle(List<FontFaceInfo> faces, bool bold, bool italic)
    {
        // Weighted so the criteria rank strictly: italic match, then bold match, then normal width (5), then weight
        // nearest 400 or 700 (at most 90 points apart, so it never outweighs one width step of 100).
        int Score(FontFaceInfo f)
        {
            int s = 0;
            if (f.Bold == bold) s += 1000;
            if (f.Italic == italic) s += 2000;
            s -= Math.Abs(f.Width - 5) * 100;
            s -= Math.Abs(f.Weight - (bold ? 700 : 400)) / 10;
            // Variable fonts and odd names last.
            var n = System.IO.Path.GetFileNameWithoutExtension(f.Path);
            if (n.Contains("Variable", StringComparison.OrdinalIgnoreCase) || n.Contains('[')) s -= 50;
            return s;
        }
        return faces.OrderByDescending(Score).ThenBy(f => f.Path, StringComparer.Ordinal).ThenBy(f => f.Index).First();
    }

    /// <summary>Loads a catalog face (cached; null when the file cannot be parsed).</summary>
    public static TrueTypeFont? Load(FontFaceInfo face)
    {
        lock (Gate)
        {
            var key = (face.Path, face.Index);
            if (s_loaded.TryGetValue(key, out var f)) return f;
            try { f = TrueTypeFont.Load(face.Path, face.Index); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or InvalidDataException
                                          or ArgumentException or IndexOutOfRangeException) { f = null; }
            s_loaded[key] = f;
            return f;
        }
    }

    // ------------------------------------------------------------------ scanning

    private static IEnumerable<string> Directories()
    {
        var home = Environment.GetEnvironmentVariable("HOME") ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (OperatingSystem.IsWindows())
        {
            var win = Environment.GetEnvironmentVariable("WINDIR") ?? Environment.GetEnvironmentVariable("SystemRoot") ?? @"C:\Windows";
            yield return System.IO.Path.Combine(win, "Fonts");
            var local = Environment.GetEnvironmentVariable("LOCALAPPDATA");
            if (!string.IsNullOrEmpty(local)) yield return System.IO.Path.Combine(local, "Microsoft", "Windows", "Fonts");
        }
        else if (OperatingSystem.IsMacOS())
        {
            yield return "/System/Library/Fonts";
            yield return "/Library/Fonts";
            if (!string.IsNullOrEmpty(home)) yield return System.IO.Path.Combine(home, "Library", "Fonts");
        }
        else
        {
            yield return "/usr/share/fonts";
            yield return "/usr/local/share/fonts";
            if (!string.IsNullOrEmpty(home))
            {
                yield return System.IO.Path.Combine(home, ".fonts");
                yield return System.IO.Path.Combine(home, ".local", "share", "fonts");
            }
        }
        var env = Environment.GetEnvironmentVariable(FontDirsEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(env))
            foreach (var d in env.Split(System.IO.Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                yield return d;
        foreach (var d in s_extraDirs) yield return d;
    }

    private static List<FontFaceInfo> Scan()
    {
        var result = new List<FontFaceInfo>();
        var seen = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        int files = 0;
        foreach (var dir in Directories())
        {
            if (!Directory.Exists(dir)) continue;
            IEnumerable<string> entries;
            try { entries = Directory.EnumerateFiles(dir, "*.*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 8 }); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
            foreach (var path in entries)
            {
                var ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
                if (ext is not (".ttf" or ".otf" or ".ttc" or ".otc")) continue;
                string full;
                try { full = System.IO.Path.GetFullPath(path); } catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { continue; }
                if (!seen.Add(full)) continue;
                if (++files > 20000) break;
                try { ReadFaces(full, result); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException
                                              or IndexOutOfRangeException or EndOfStreamException) { /* damaged file: skip */ }
            }
        }
        return result.OrderBy(f => f.Family, StringComparer.OrdinalIgnoreCase).ThenBy(f => f.Bold).ThenBy(f => f.Italic).ThenBy(f => f.Style, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Reads the naming and style tables of every face in a font file without loading the outlines.</summary>
    internal static void ReadFaces(string path, List<FontFaceInfo> into)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.RandomAccess);
        var head = ReadAt(fs, 0, 12);
        if (head.Length < 12) return;
        var tag = Encoding.ASCII.GetString(head, 0, 4);
        if (tag == "ttcf")
        {
            int count = (int)BinaryPrimitives.ReadUInt32BigEndian(head.AsSpan(8));
            if (count <= 0 || count > 256) return;
            var offs = ReadAt(fs, 12, 4 * count);
            for (int i = 0; i < count && 4 * i + 4 <= offs.Length; i++)
            {
                var info = ReadFace(fs, (long)BinaryPrimitives.ReadUInt32BigEndian(offs.AsSpan(4 * i)), path, i);
                if (info != null) into.Add(info);
            }
        }
        else
        {
            var info = ReadFace(fs, 0, path, 0);
            if (info != null) into.Add(info);
        }
    }

    private static FontFaceInfo? ReadFace(FileStream fs, long offset, string path, int index)
    {
        var dir = ReadAt(fs, offset, 12);
        if (dir.Length < 12) return null;
        // Accepted sfnt versions: 0x00010000 (TrueType), 'true' (old Apple TrueType), 'OTTO' (CFF outlines). A face is
        // marked unusable when it has CFF outlines or no 'glyf' table at all (e.g. bitmap-only fonts).
        uint version = BinaryPrimitives.ReadUInt32BigEndian(dir);
        bool cff = version == 0x4F54544F; // 'OTTO'
        if (!cff && version != 0x00010000 && version != 0x74727565) return null;
        int numTables = BinaryPrimitives.ReadUInt16BigEndian(dir.AsSpan(4));
        if (numTables <= 0 || numTables > 512) return null;
        var recs = ReadAt(fs, offset + 12, 16 * numTables);
        long nameOff = 0, os2Off = 0, headOff = 0; int nameLen = 0, os2Len = 0;
        bool hasGlyf = false;
        for (int i = 0; i < numTables && 16 * i + 16 <= recs.Length; i++)
        {
            var t = Encoding.ASCII.GetString(recs, 16 * i, 4);
            long off = BinaryPrimitives.ReadUInt32BigEndian(recs.AsSpan(16 * i + 8));
            int len = (int)Math.Min(int.MaxValue, BinaryPrimitives.ReadUInt32BigEndian(recs.AsSpan(16 * i + 12)));
            switch (t)
            {
                case "name": nameOff = off; nameLen = len; break;
                case "OS/2": os2Off = off; os2Len = len; break;
                case "head": headOff = off; break;
                case "glyf": hasGlyf = true; break;
                case "CFF ": case "CFF2": cff = true; break;
            }
        }
        if (nameOff == 0 || nameLen < 6) return null;
        var name = ReadAt(fs, nameOff, Math.Min(nameLen, 1 << 20));
        var family = NameString(name, 16) ?? NameString(name, 1);
        var style = NameString(name, 17) ?? NameString(name, 2) ?? "Regular";
        if (string.IsNullOrWhiteSpace(family)) return null;
        // OS/2: +4 usWeightClass (100..900), +6 usWidthClass (1..9, 5 = normal), +62 fsSelection (bit 0 italic,
        // bit 5 bold, bit 9 oblique). head +44 macStyle (bit 0 bold, bit 1 italic). Style names are a last resort.
        int weight = 400, width = 5, fsSel = 0, macStyle = 0;
        if (os2Off != 0 && os2Len >= 64)
        {
            var os2 = ReadAt(fs, os2Off, 64);
            if (os2.Length >= 64)
            {
                weight = BinaryPrimitives.ReadUInt16BigEndian(os2.AsSpan(4));
                width = BinaryPrimitives.ReadUInt16BigEndian(os2.AsSpan(6));
                fsSel = BinaryPrimitives.ReadUInt16BigEndian(os2.AsSpan(62));
            }
        }
        if (headOff != 0)
        {
            var h = ReadAt(fs, headOff, 54);
            if (h.Length >= 46) macStyle = BinaryPrimitives.ReadUInt16BigEndian(h.AsSpan(44));
        }
        bool italic = (fsSel & 1) != 0 || (fsSel & 0x200) != 0 || (macStyle & 2) != 0 ||
                      style.Contains("Italic", StringComparison.OrdinalIgnoreCase) || style.Contains("Oblique", StringComparison.OrdinalIgnoreCase);
        // A weight of 650 or more (semibold-plus) also counts as bold for picking a "Bold" face.
        bool bold = (fsSel & 0x20) != 0 || (macStyle & 1) != 0 || weight >= 650;
        if (weight <= 0 || weight > 1000) weight = bold ? 700 : 400;
        if (width <= 0 || width > 9) width = 5;
        return new FontFaceInfo(family.Trim(), style.Trim(), path, index, bold, italic, weight, width, cff || !hasGlyf);
    }

    // Same 'name' table lookup as TrueTypeFont.ReadName, on a byte array holding just that table.
    private static string? NameString(byte[] t, int nameId)
    {
        if (t.Length < 6) return null;
        int count = BinaryPrimitives.ReadUInt16BigEndian(t.AsSpan(2));
        int strings = BinaryPrimitives.ReadUInt16BigEndian(t.AsSpan(4));
        string? fallback = null;
        for (int i = 0; i < count; i++)
        {
            int r = 6 + 12 * i;
            if (r + 12 > t.Length) break;
            int platform = BinaryPrimitives.ReadUInt16BigEndian(t.AsSpan(r)), encoding = BinaryPrimitives.ReadUInt16BigEndian(t.AsSpan(r + 2));
            int language = BinaryPrimitives.ReadUInt16BigEndian(t.AsSpan(r + 4)), id = BinaryPrimitives.ReadUInt16BigEndian(t.AsSpan(r + 6));
            int len = BinaryPrimitives.ReadUInt16BigEndian(t.AsSpan(r + 8)), off = BinaryPrimitives.ReadUInt16BigEndian(t.AsSpan(r + 10));
            if (id != nameId || strings + off + len > t.Length) continue;
            if (platform == 3 && (encoding == 1 || encoding == 10))
            {
                var s = Encoding.BigEndianUnicode.GetString(t, strings + off, len);
                if (language == 0x0409) return s;
                fallback ??= s;
            }
            else if (platform == 0) fallback ??= Encoding.BigEndianUnicode.GetString(t, strings + off, len);
            else if (platform == 1 && encoding == 0) fallback ??= Encoding.Latin1.GetString(t, strings + off, len);
        }
        return fallback;
    }

    private static byte[] ReadAt(FileStream fs, long offset, int count)
    {
        if (offset < 0 || offset >= fs.Length || count <= 0) return Array.Empty<byte>();
        count = (int)Math.Min(count, fs.Length - offset);
        var b = new byte[count];
        fs.Seek(offset, SeekOrigin.Begin);
        int read = 0;
        while (read < count)
        {
            int n = fs.Read(b, read, count - read);
            if (n <= 0) break;
            read += n;
        }
        return read == count ? b : b[..read];
    }
}
