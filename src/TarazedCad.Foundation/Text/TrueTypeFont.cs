using System.Buffers.Binary;
using System.Text;

namespace TarazedCad.Text;

/// <summary>A path command of a glyph outline (font units, y up).</summary>
public enum OutlineVerb : byte
{
    /// <summary>Start a new contour at (X, Y).</summary>
    MoveTo,
    /// <summary>Straight segment to (X, Y).</summary>
    LineTo,
    /// <summary>Quadratic Bézier with control point (CX, CY) ending at (X, Y).</summary>
    QuadTo,
    /// <summary>Close the current contour back to its start.</summary>
    Close,
}

/// <summary>One outline command.</summary>
public readonly record struct OutlineCommand(OutlineVerb Verb, float X, float Y, float CX = 0, float CY = 0);

/// <summary>A glyph outline in font units (y up) with its bounding box.</summary>
public sealed class GlyphOutline
{
    /// <summary>The empty outline (space, missing glyphs).</summary>
    public static readonly GlyphOutline Empty = new(Array.Empty<OutlineCommand>(), 0, 0, 0, 0);

    /// <summary>Commands; every contour starts with MoveTo and ends with Close.</summary>
    public IReadOnlyList<OutlineCommand> Commands { get; }
    /// <summary>Bounding box in font units (from the control points).</summary>
    public float XMin { get; }
    /// <summary>Bounding box in font units.</summary>
    public float YMin { get; }
    /// <summary>Bounding box in font units.</summary>
    public float XMax { get; }
    /// <summary>Bounding box in font units.</summary>
    public float YMax { get; }
    /// <summary>True when there is nothing to draw.</summary>
    public bool IsEmpty => Commands.Count == 0;

    /// <summary>Creates an outline.</summary>
    public GlyphOutline(IReadOnlyList<OutlineCommand> commands, float xMin, float yMin, float xMax, float yMax)
    {
        Commands = commands;
        XMin = xMin; YMin = yMin; XMax = xMax; YMax = yMax;
    }
}

/// <summary>
/// Pure C# parser for TrueType-flavoured OpenType fonts (.ttf, .otf with a 'glyf' table, and .ttc collections).
/// Supports cmap formats 0/4/6/12, simple and composite glyphs, horizontal metrics, 'kern' format 0 (Microsoft and
/// Apple headers) and GPOS pair-adjustment kerning (formats 1 and 2, including extension lookups).
/// CFF-flavoured OpenType (.otf with 'CFF ') is rejected with <see cref="NotSupportedException"/>.
/// Instances are immutable after construction except for internal caches and are safe for use from one thread.
/// </summary>
public sealed class TrueTypeFont
{
    private readonly byte[] _data;
    private readonly int _glyf, _loca, _hmtx, _kern, _gpos;
    private readonly int _cmapSubtable;
    private readonly int _cmapFormat;
    private readonly bool _cmapSymbol;
    private readonly bool _longLoca;
    private readonly int _numHMetrics;
    private readonly Dictionary<int, int> _cmapCache = new();
    private readonly Dictionary<int, GlyphOutline> _outlineCache = new();
    private readonly Dictionary<uint, short> _kernPairs = new();
    private readonly Dictionary<uint, int> _gposCache = new();
    private readonly int[] _gposLookups = Array.Empty<int>();

    /// <summary>File the font was loaded from (null for in-memory fonts).</summary>
    public string? SourcePath { get; private init; }
    /// <summary>Family name from the 'name' table (e.g. "DejaVu Sans").</summary>
    public string FamilyName { get; }
    /// <summary>Subfamily name from the 'name' table (e.g. "Bold").</summary>
    public string SubfamilyName { get; }
    /// <summary>Design units per em (typically 1000 or 2048).</summary>
    public int UnitsPerEm { get; }
    /// <summary>Typographic ascender in font units (positive, above the baseline).</summary>
    public int Ascender { get; }
    /// <summary>Typographic descender in font units (negative, below the baseline).</summary>
    public int Descender { get; }
    /// <summary>Extra line gap in font units.</summary>
    public int LineGap { get; }
    /// <summary>Height of lowercase 'x' in font units (from OS/2 or measured from the glyph).</summary>
    public int XHeight { get; }
    /// <summary>Height of uppercase 'H' in font units (from OS/2 or measured from the glyph).</summary>
    public int CapHeight { get; }
    /// <summary>Number of glyphs in the font.</summary>
    public int GlyphCount { get; }
    /// <summary>True when the font has 'kern' or GPOS pair kerning.</summary>
    public bool HasKerning => _kernPairs.Count > 0 || _gposLookups.Length > 0;
    /// <summary>True when kerning comes from GPOS (otherwise from the legacy 'kern' table).</summary>
    public bool UsesGposKerning => _gposLookups.Length > 0;

    /// <summary>Loads font number <paramref name="fontIndex"/> from a .ttf/.otf/.ttc file.</summary>
    public static TrueTypeFont Load(string path, int fontIndex = 0) =>
        new(File.ReadAllBytes(path), fontIndex) { SourcePath = path };

    /// <summary>Parses font number <paramref name="fontIndex"/> from file bytes (the array is retained, not copied).</summary>
    public static TrueTypeFont FromBytes(byte[] data, int fontIndex = 0) => new(data, fontIndex);

    /// <summary>Number of fonts in a file: the TTC font count, or 1 for a plain font.</summary>
    public static int CountFonts(byte[] data)
    {
        if (data.Length >= 12 && Tag(data, 0) == "ttcf") return (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(8));
        return 1;
    }

    private TrueTypeFont(byte[] data, int fontIndex)
    {
        _data = data ?? throw new ArgumentNullException(nameof(data));
        if (data.Length < 12) throw new InvalidDataException("Font file too small.");
        // All font data is big-endian. A .ttc starts with "ttcf", version, font count (+8) and one 32-bit offset per
        // font (+12) to that font's offset table; a plain font's offset table is at byte 0.
        int offsetTable = 0;
        if (Tag(data, 0) == "ttcf")
        {
            int count = (int)U32(8);
            if (fontIndex < 0 || fontIndex >= count) throw new ArgumentOutOfRangeException(nameof(fontIndex), $"Collection has {count} fonts.");
            offsetTable = (int)U32(12 + 4 * fontIndex);
        }
        else if (fontIndex != 0) throw new ArgumentOutOfRangeException(nameof(fontIndex), "Not a font collection.");

        var version = U32(offsetTable);
        if (version == 0x4F54544F) // 'OTTO'
            throw new NotSupportedException("CFF-flavoured OpenType fonts are not supported (TrueType 'glyf' outlines required).");
        if (version != 0x00010000 && version != 0x74727565 /*'true'*/)
            throw new InvalidDataException($"Unknown sfnt version 0x{version:X8}.");

        // Offset table: sfnt version (4 bytes), table count (+4), then after a 12-byte header one 16-byte record per
        // table: 4-character tag, checksum, offset (+8) and length (+12), offsets counted from the start of the file.
        int numTables = U16(offsetTable + 4);
        int head = 0, hhea = 0, maxp = 0, cmap = 0, name = 0, os2 = 0;
        for (int i = 0; i < numTables; i++)
        {
            int rec = offsetTable + 12 + 16 * i;
            var tag = Tag(data, rec);
            int off = (int)U32(rec + 8);
            int len = (int)U32(rec + 12);
            if (off < 0 || (long)off + len > data.Length) continue; // ignore damaged table records
            switch (tag)
            {
                case "head": head = off; break;
                case "hhea": hhea = off; break;
                case "maxp": maxp = off; break;
                case "cmap": cmap = off; break;
                case "name": name = off; break;
                case "OS/2": os2 = off; break;
                case "glyf": _glyf = off; break;
                case "loca": _loca = off; break;
                case "hmtx": _hmtx = off; break;
                case "kern": _kern = off; break;
                case "GPOS": _gpos = off; break;
            }
        }
        if (head == 0 || hhea == 0 || maxp == 0 || cmap == 0 || _hmtx == 0)
            throw new InvalidDataException("Font is missing a required table (head/hhea/maxp/cmap/hmtx).");
        if (_glyf == 0 || _loca == 0)
            throw new NotSupportedException("Font has no 'glyf' outlines (only TrueType outlines are supported).");

        // Fixed field offsets from the OpenType spec: head +18 unitsPerEm, +50 indexToLocFormat (0 = 16-bit 'loca');
        // maxp +4 numGlyphs; hhea +4/+6/+8 ascender/descender/lineGap, +34 numberOfHMetrics.
        UnitsPerEm = U16(head + 18);
        if (UnitsPerEm < 16 || UnitsPerEm > 16384) UnitsPerEm = 1000;
        _longLoca = I16(head + 50) != 0;
        GlyphCount = U16(maxp + 4);
        _numHMetrics = Math.Max(1, U16(hhea + 34));

        Ascender = I16(hhea + 4);
        Descender = I16(hhea + 6);
        LineGap = I16(hhea + 8);
        int xh = 0, ch = 0;
        // OS/2: +62 fsSelection, +68/+70/+72 typographic ascender/descender/line gap (preferred over hhea when the
        // USE_TYPO_METRICS bit is set), and from version 2 on +86 sxHeight and +88 sCapHeight.
        if (os2 != 0)
        {
            int os2Version = U16(os2);
            int fsSelection = U16(os2 + 62);
            const int USE_TYPO_METRICS = 1 << 7;
            if ((fsSelection & USE_TYPO_METRICS) != 0 || (Ascender == 0 && Descender == 0))
            {
                Ascender = I16(os2 + 68);
                Descender = I16(os2 + 70);
                LineGap = I16(os2 + 72);
            }
            if (os2Version >= 2)
            {
                xh = I16(os2 + 86);
                ch = I16(os2 + 88);
            }
        }
        if (Descender > 0) Descender = -Descender;

        (_cmapSubtable, _cmapFormat, _cmapSymbol) = ChooseCmap(cmap);
        // Name IDs 16/17 are the typographic family/subfamily (e.g. "Arial" / "Narrow Bold"); 1/2 are the legacy
        // four-style names, used when 16/17 are absent.
        FamilyName = ReadName(name, 16) ?? ReadName(name, 1) ?? "Unknown";
        SubfamilyName = ReadName(name, 17) ?? ReadName(name, 2) ?? "Regular";

        if (xh <= 0) xh = (int)MathF.Round(GetGlyphOutline(GetGlyphIndex('x')).YMax);
        if (ch <= 0) ch = (int)MathF.Round(GetGlyphOutline(GetGlyphIndex('H')).YMax);
        XHeight = xh > 0 ? xh : (int)(UnitsPerEm * 0.5f);
        CapHeight = ch > 0 ? ch : (int)(UnitsPerEm * 0.7f);

        if (_gpos != 0)
        {
            try { _gposLookups = FindGposKernLookups(); }
            catch (Exception e) when (e is IndexOutOfRangeException or ArgumentOutOfRangeException) { _gposLookups = Array.Empty<int>(); }
        }
        if (_gposLookups.Length == 0 && _kern != 0)
        {
            try { ParseKernTable(); }
            catch (Exception e) when (e is IndexOutOfRangeException or ArgumentOutOfRangeException) { _kernPairs.Clear(); }
        }
    }

    // ------------------------------------------------------------------ binary helpers

    private int U16(int o) => BinaryPrimitives.ReadUInt16BigEndian(_data.AsSpan(o, 2));
    private short I16(int o) => BinaryPrimitives.ReadInt16BigEndian(_data.AsSpan(o, 2));
    private uint U32(int o) => BinaryPrimitives.ReadUInt32BigEndian(_data.AsSpan(o, 4));
    private static string Tag(byte[] d, int o) => Encoding.ASCII.GetString(d, o, 4);

    // ------------------------------------------------------------------ name

    private string? ReadName(int table, int nameId)
    {
        if (table == 0) return null;
        // 'name' header: format, record count (+2), string storage offset (+4); then 12-byte records of platform,
        // encoding, language, name ID, length and offset. Preference: Windows Unicode (UTF-16BE) in US English
        // (0x0409), then any Windows or Unicode-platform string, then Mac Roman (read as Latin-1, fine for names).
        int count = U16(table + 2);
        int strings = table + U16(table + 4);
        string? fallback = null;
        for (int i = 0; i < count; i++)
        {
            int r = table + 6 + 12 * i;
            int platform = U16(r), encoding = U16(r + 2), language = U16(r + 4), id = U16(r + 6), len = U16(r + 8), off = U16(r + 10);
            if (id != nameId || strings + off + len > _data.Length) continue;
            if (platform == 3 && (encoding == 1 || encoding == 10))
            {
                var s = Encoding.BigEndianUnicode.GetString(_data, strings + off, len);
                if (language == 0x0409) return s;
                fallback ??= s;
            }
            else if (platform == 0)
                fallback ??= Encoding.BigEndianUnicode.GetString(_data, strings + off, len);
            else if (platform == 1 && encoding == 0)
                fallback ??= Encoding.Latin1.GetString(_data, strings + off, len);
        }
        return fallback;
    }

    // ------------------------------------------------------------------ cmap

    private (int Offset, int Format, bool Symbol) ChooseCmap(int cmap)
    {
        int n = U16(cmap + 2);
        int best = -1, bestScore = -1, bestFormat = 0;
        bool symbol = false;
        for (int i = 0; i < n; i++)
        {
            int rec = cmap + 4 + 8 * i;
            int platform = U16(rec), encoding = U16(rec + 2);
            int sub = cmap + (int)U32(rec + 4);
            if (sub + 2 > _data.Length) continue;
            int format = U16(sub);
            if (format is not (0 or 4 or 6 or 12)) continue;
            // Prefer full-Unicode tables (Windows 3/10 or Unicode platform, format 12) so characters above U+FFFF
            // work, then the common Windows BMP table (3/1), then symbol (3/0) and old Mac Roman (1/0) tables.
            int score = (platform, encoding, format) switch
            {
                (3, 10, 12) => 100,
                (0, _, 12) => 95,
                (3, 1, _) => 80,
                (0, 3, _) or (0, 4, _) => 78,
                (0, _, _) => 70,
                (3, 0, _) => 40, // symbol
                (1, 0, _) => 10,
                _ => -1,
            };
            if (score > bestScore)
            {
                bestScore = score;
                best = sub;
                bestFormat = format;
                symbol = platform == 3 && encoding == 0;
            }
        }
        if (best < 0) throw new NotSupportedException("Font has no usable Unicode cmap subtable.");
        return (best, bestFormat, symbol);
    }

    /// <summary>Maps a Unicode code point to a glyph index (0 = .notdef / missing).</summary>
    public int GetGlyphIndex(int codepoint)
    {
        if (_cmapCache.TryGetValue(codepoint, out var g)) return g;
        g = LookupCmap(codepoint);
        // Symbol-encoded fonts (Wingdings, Symbol) put their 8-bit codes in the private-use range U+F000..U+F0FF.
        if (g == 0 && _cmapSymbol && codepoint < 0x100) g = LookupCmap(0xF000 + codepoint);
        if (g >= GlyphCount) g = 0;
        _cmapCache[codepoint] = g;
        return g;
    }

    /// <summary>True when the font has a glyph for the code point.</summary>
    public bool HasGlyph(int codepoint) => GetGlyphIndex(codepoint) != 0;

    private int LookupCmap(int cp)
    {
        int t = _cmapSubtable;
        switch (_cmapFormat)
        {
            // Format 0: a plain 256-byte array of glyph ids. Format 6: one dense run of 16-bit ids from firstCode.
            case 0:
                return cp is >= 0 and < 256 ? _data[t + 6 + cp] : 0;
            case 6:
            {
                int first = U16(t + 6), count = U16(t + 8);
                return cp >= first && cp < first + count ? U16(t + 10 + 2 * (cp - first)) : 0;
            }
            case 4:
            {
                if (cp > 0xFFFF) return 0;
                // Format 4 (BMP only): segCount×2 at +6, then four parallel arrays: endCode (at +14), a 2-byte pad,
                // startCode, idDelta and idRangeOffset. A segment maps [start, end] either by adding idDelta (mod
                // 65536) or, when idRangeOffset ≠ 0, through a glyph-id array that offset points to, measured in bytes
                // from the idRangeOffset entry itself.
                int segX2 = U16(t + 6);
                int ends = t + 14, starts = ends + segX2 + 2, deltas = starts + segX2, rangeOffs = deltas + segX2;
                // Binary search the end-code array.
                int lo = 0, hi = segX2 / 2 - 1;
                while (lo <= hi)
                {
                    int mid = (lo + hi) >> 1;
                    int end = U16(ends + 2 * mid);
                    if (end < cp) lo = mid + 1;
                    else hi = mid - 1;
                }
                int seg = lo;
                if (seg >= segX2 / 2) return 0;
                int start = U16(starts + 2 * seg);
                if (cp < start) return 0;
                int delta = U16(deltas + 2 * seg);
                int ro = U16(rangeOffs + 2 * seg);
                if (ro == 0) return (cp + delta) & 0xFFFF;
                int addr = rangeOffs + 2 * seg + ro + 2 * (cp - start);
                if (addr + 2 > _data.Length) return 0;
                int gi = U16(addr);
                return gi == 0 ? 0 : (gi + delta) & 0xFFFF;
            }
            case 12:
            {
                // Format 12: sorted 12-byte groups (startCharCode, endCharCode, startGlyphID) from +16; binary search.
                int groups = (int)U32(t + 12);
                int lo = 0, hi = groups - 1;
                while (lo <= hi)
                {
                    int mid = (lo + hi) >> 1;
                    int g = t + 16 + 12 * mid;
                    uint startCode = U32(g), endCode = U32(g + 4);
                    if ((uint)cp < startCode) hi = mid - 1;
                    else if ((uint)cp > endCode) lo = mid + 1;
                    else return (int)(U32(g + 8) + ((uint)cp - startCode));
                }
                return 0;
            }
        }
        return 0;
    }

    // ------------------------------------------------------------------ metrics

    /// <summary>Advance width in font units.</summary>
    public int GetAdvanceWidth(int glyph)
    {
        if (glyph < 0 || glyph >= GlyphCount) glyph = 0;
        // 'hmtx' has numberOfHMetrics (advance, lsb) pairs of 4 bytes; glyphs after that share the last advance and
        // store only their 2-byte left side bearing.
        int i = Math.Min(glyph, _numHMetrics - 1);
        return U16(_hmtx + 4 * i);
    }

    /// <summary>Left side bearing in font units.</summary>
    public int GetLeftSideBearing(int glyph)
    {
        if (glyph < 0 || glyph >= GlyphCount) glyph = 0;
        if (glyph < _numHMetrics) return I16(_hmtx + 4 * glyph + 2);
        return I16(_hmtx + 4 * _numHMetrics + 2 * (glyph - _numHMetrics));
    }

    /// <summary>Scale factor from font units to pixels for a font size given in pixels per em.</summary>
    public float ScaleForPixelSize(float pixelsPerEm) => pixelsPerEm / UnitsPerEm;

    // ------------------------------------------------------------------ outlines

    private (int Start, int End) GlyphRange(int glyph)
    {
        if (glyph < 0 || glyph >= GlyphCount) return (0, 0);
        // 'loca' holds GlyphCount + 1 offsets into 'glyf' (32-bit, or 16-bit halved values in the short format);
        // glyph i spans [loca[i], loca[i + 1]), and an empty span means no outline (e.g. space).
        int a, b;
        if (_longLoca) { a = (int)U32(_loca + 4 * glyph); b = (int)U32(_loca + 4 * glyph + 4); }
        else { a = U16(_loca + 2 * glyph) * 2; b = U16(_loca + 2 * glyph + 2) * 2; }
        if (b <= a) return (0, 0);
        return (_glyf + a, _glyf + b);
    }

    /// <summary>Returns the glyph outline (cached). Missing/empty glyphs give <see cref="GlyphOutline.Empty"/>.</summary>
    public GlyphOutline GetGlyphOutline(int glyph)
    {
        if (_outlineCache.TryGetValue(glyph, out var o)) return o;
        try
        {
            var pts = new List<OutlinePoint>();
            var ends = new List<int>();
            CollectPoints(glyph, pts, ends, 0);
            o = BuildOutline(pts, ends);
        }
        catch (Exception e) when (e is IndexOutOfRangeException or ArgumentOutOfRangeException or InvalidDataException)
        {
            o = GlyphOutline.Empty; // damaged glyph: draw nothing rather than crash the UI
        }
        _outlineCache[glyph] = o;
        return o;
    }

    private struct OutlinePoint
    {
        public float X, Y;
        public bool OnCurve;
    }

    private void CollectPoints(int glyph, List<OutlinePoint> pts, List<int> ends, int depth)
    {
        if (depth > 8) throw new InvalidDataException("Composite glyph nesting too deep.");
        var (start, end) = GlyphRange(glyph);
        if (start == end) return;
        int numContours = I16(start);
        if (numContours >= 0) ReadSimpleGlyph(start, numContours, pts, ends);
        else ReadCompositeGlyph(start, pts, ends, depth);
    }

    private void ReadSimpleGlyph(int g, int numContours, List<OutlinePoint> pts, List<int> ends)
    {
        if (numContours == 0) return;
        // Simple glyph: 10-byte header (contour count, bounding box), endPtsOfContours[], hinting instructions
        // (skipped), then flags, x deltas and y deltas. Flag bits: 1 on-curve, 2/4 x/y is one byte, 8 repeat the flag
        // (next byte = count), 16/32 = for a one-byte delta its sign is +; for a non-short one, set means "same as
        // previous" (delta 0) and clear means a signed 16-bit delta follows.
        int endPts = g + 10;
        int numPoints = U16(endPts + 2 * (numContours - 1)) + 1;
        int instrLen = U16(endPts + 2 * numContours);
        int p = endPts + 2 * numContours + 2 + instrLen;

        var flags = new byte[numPoints];
        for (int i = 0; i < numPoints;)
        {
            byte f = _data[p++];
            flags[i++] = f;
            if ((f & 8) != 0)
            {
                int repeat = _data[p++];
                for (int r = 0; r < repeat && i < numPoints; r++) flags[i++] = f;
            }
        }
        var xs = new int[numPoints];
        int x = 0;
        for (int i = 0; i < numPoints; i++)
        {
            byte f = flags[i];
            if ((f & 2) != 0) { int dx = _data[p++]; x += (f & 16) != 0 ? dx : -dx; }
            else if ((f & 16) == 0) { x += I16(p); p += 2; }
            xs[i] = x;
        }
        int y = 0;
        int baseIndex = pts.Count;
        for (int i = 0; i < numPoints; i++)
        {
            byte f = flags[i];
            if ((f & 4) != 0) { int dy = _data[p++]; y += (f & 32) != 0 ? dy : -dy; }
            else if ((f & 32) == 0) { y += I16(p); p += 2; }
            pts.Add(new OutlinePoint { X = xs[i], Y = y, OnCurve = (f & 1) != 0 });
        }
        for (int c = 0; c < numContours; c++) ends.Add(baseIndex + U16(endPts + 2 * c));
    }

    private void ReadCompositeGlyph(int g, List<OutlinePoint> pts, List<int> ends, int depth)
    {
        const int ARG_1_AND_2_ARE_WORDS = 0x1, ARGS_ARE_XY_VALUES = 0x2, WE_HAVE_A_SCALE = 0x8, MORE_COMPONENTS = 0x20;
        const int WE_HAVE_AN_X_AND_Y_SCALE = 0x40, WE_HAVE_A_TWO_BY_TWO = 0x80, SCALED_COMPONENT_OFFSET = 0x800;
        // Composite glyph (e.g. 'é' = 'e' + accent): after the header, records of flags, component glyph id, two
        // offset/anchor arguments (bytes or words) and an optional scale or 2x2 matrix in F2Dot14 fixed point.
        int p = g + 10;
        int flags;
        do
        {
            flags = U16(p);
            int glyphIndex = U16(p + 2);
            p += 4;
            int arg1, arg2;
            if ((flags & ARG_1_AND_2_ARE_WORDS) != 0)
            {
                if ((flags & ARGS_ARE_XY_VALUES) != 0) { arg1 = I16(p); arg2 = I16(p + 2); }
                else { arg1 = U16(p); arg2 = U16(p + 2); }
                p += 4;
            }
            else
            {
                if ((flags & ARGS_ARE_XY_VALUES) != 0) { arg1 = (sbyte)_data[p]; arg2 = (sbyte)_data[p + 1]; }
                else { arg1 = _data[p]; arg2 = _data[p + 1]; }
                p += 2;
            }
            float a = 1, b = 0, c = 0, d = 1;
            if ((flags & WE_HAVE_A_SCALE) != 0) { a = d = F2Dot14(p); p += 2; }
            else if ((flags & WE_HAVE_AN_X_AND_Y_SCALE) != 0) { a = F2Dot14(p); d = F2Dot14(p + 2); p += 4; }
            else if ((flags & WE_HAVE_A_TWO_BY_TWO) != 0) { a = F2Dot14(p); b = F2Dot14(p + 2); c = F2Dot14(p + 4); d = F2Dot14(p + 6); p += 8; }

            var sub = new List<OutlinePoint>();
            var subEnds = new List<int>();
            CollectPoints(glyphIndex, sub, subEnds, depth + 1);

            // Transform: x' = a*x + c*y + dx, y' = b*x + d*y + dy (OpenType 'glyf' composite convention).
            float dx, dy;
            if ((flags & ARGS_ARE_XY_VALUES) != 0)
            {
                dx = arg1; dy = arg2;
                if ((flags & SCALED_COMPONENT_OFFSET) != 0)
                {
                    float ox = dx, oy = dy;
                    dx = a * ox + c * oy;
                    dy = b * ox + d * oy;
                }
            }
            else
            {
                // Point matching: align parent point arg1 with (transformed) component point arg2.
                if (arg1 >= pts.Count || arg2 >= sub.Count) throw new InvalidDataException("Bad composite anchor point.");
                var pp = pts[arg1];
                var cp = sub[arg2];
                dx = pp.X - (a * cp.X + c * cp.Y);
                dy = pp.Y - (b * cp.X + d * cp.Y);
            }
            int baseIndex = pts.Count;
            foreach (var sp in sub)
                pts.Add(new OutlinePoint { X = a * sp.X + c * sp.Y + dx, Y = b * sp.X + d * sp.Y + dy, OnCurve = sp.OnCurve });
            foreach (var e in subEnds) ends.Add(baseIndex + e);
        } while ((flags & MORE_COMPONENTS) != 0);
    }

    // 2.14 signed fixed point: 2 integer bits, 14 fraction bits, so 0x4000 = 1.0.
    private float F2Dot14(int o) => I16(o) / 16384f;

    private static GlyphOutline BuildOutline(List<OutlinePoint> pts, List<int> ends)
    {
        if (pts.Count == 0) return GlyphOutline.Empty;
        var cmds = new List<OutlineCommand>(pts.Count + ends.Count * 2);
        float xMin = float.MaxValue, yMin = float.MaxValue, xMax = float.MinValue, yMax = float.MinValue;
        foreach (var p in pts)
        {
            xMin = MathF.Min(xMin, p.X); xMax = MathF.Max(xMax, p.X);
            yMin = MathF.Min(yMin, p.Y); yMax = MathF.Max(yMax, p.Y);
        }
        int start = 0;
        foreach (var end in ends)
        {
            int n = end - start + 1;
            if (n < 2 || end >= pts.Count) { start = end + 1; continue; }
            // Begin at the first on-curve point; if the contour has none, begin at the implied midpoint between
            // the last and first points. The start point is re-appended as the final on-curve point to close.
            int first = -1;
            for (int i = 0; i < n; i++) if (pts[start + i].OnCurve) { first = i; break; }
            float sx, sy;
            int count;
            if (first >= 0) { sx = pts[start + first].X; sy = pts[start + first].Y; count = n - 1; }
            else
            {
                sx = (pts[start + n - 1].X + pts[start].X) * 0.5f;
                sy = (pts[start + n - 1].Y + pts[start].Y) * 0.5f;
                first = -1;
                count = n;
            }
            cmds.Add(new OutlineCommand(OutlineVerb.MoveTo, sx, sy));
            // TrueType contours are quadratic B-splines: an off-curve point is a Bézier control point, and two
            // off-curve points in a row imply an on-curve point midway between them.
            bool haveCtrl = false;
            float cx = 0, cy = 0;
            for (int k = 1; k <= count + 1; k++)
            {
                float px, py;
                bool on;
                if (k == count + 1) { px = sx; py = sy; on = true; }
                else
                {
                    var p = pts[start + ((first + k) % n + n) % n];
                    px = p.X; py = p.Y; on = p.OnCurve;
                }
                if (on)
                {
                    cmds.Add(haveCtrl
                        ? new OutlineCommand(OutlineVerb.QuadTo, px, py, cx, cy)
                        : new OutlineCommand(OutlineVerb.LineTo, px, py));
                    haveCtrl = false;
                }
                else
                {
                    if (haveCtrl) cmds.Add(new OutlineCommand(OutlineVerb.QuadTo, (cx + px) * 0.5f, (cy + py) * 0.5f, cx, cy));
                    cx = px; cy = py;
                    haveCtrl = true;
                }
            }
            cmds.Add(new OutlineCommand(OutlineVerb.Close, sx, sy));
            start = end + 1;
        }
        return cmds.Count == 0 ? GlyphOutline.Empty : new GlyphOutline(cmds.ToArray(), xMin, yMin, xMax, yMax);
    }

    // ------------------------------------------------------------------ kerning

    /// <summary>Horizontal kerning adjustment between two glyphs, in font units (usually negative).</summary>
    public int GetKerning(int leftGlyph, int rightGlyph)
    {
        if (leftGlyph <= 0 || rightGlyph <= 0) return 0;
        // Glyph ids are 16-bit, so the pair packs into one 32-bit key.
        uint key = ((uint)leftGlyph << 16) | (uint)(rightGlyph & 0xFFFF);
        if (_gposLookups.Length > 0)
        {
            if (_gposCache.TryGetValue(key, out var v)) return v;
            try { v = GposKerning(leftGlyph, rightGlyph); }
            catch (Exception e) when (e is IndexOutOfRangeException or ArgumentOutOfRangeException) { v = 0; }
            _gposCache[key] = v;
            return v;
        }
        return _kernPairs.TryGetValue(key, out var k) ? k : 0;
    }

    private void ParseKernTable()
    {
        int t = _kern;
        int version = U16(t);
        // Microsoft 'kern' (version 0): table count at +2; each subtable has version, length (+2) and coverage (+4):
        // format in the high byte, bits 1 horizontal, 2 minimum, 4 cross-stream, 8 override. Only plain horizontal
        // format-0 pair lists are used.
        if (version == 0)
        {
            int nTables = U16(t + 2);
            int p = t + 4;
            for (int i = 0; i < nTables; i++)
            {
                int length = U16(p + 2);
                int coverage = U16(p + 4);
                int format = coverage >> 8;
                bool horizontal = (coverage & 1) != 0, minimum = (coverage & 2) != 0, cross = (coverage & 4) != 0;
                if (format == 0 && horizontal && !minimum && !cross) ReadKernFormat0(p + 6, (coverage & 8) != 0);
                p += length;
            }
        }
        else if (U32(t) == 0x00010000)
        {
            // Apple 'kern' (version 1.0): 32-bit header and subtable lengths, format in the low byte of coverage.
            int nTables = (int)U32(t + 4);
            int p = t + 8;
            for (int i = 0; i < nTables; i++)
            {
                int length = (int)U32(p);
                int coverage = U16(p + 4);
                bool vertical = (coverage & 0x8000) != 0, cross = (coverage & 0x4000) != 0, variation = (coverage & 0x2000) != 0;
                if ((coverage & 0xFF) == 0 && !vertical && !cross && !variation) ReadKernFormat0(p + 8, true);
                p += length;
            }
        }
    }

    private void ReadKernFormat0(int p, bool overrideValues)
    {
        // nPairs, then searchRange/entrySelector/rangeShift (6 bytes, unused), then 6-byte records (left, right,
        // value). Without the override bit, values of several subtables add up.
        int nPairs = U16(p);
        int pairs = p + 8;
        for (int i = 0; i < nPairs; i++)
        {
            int r = pairs + 6 * i;
            uint key = ((uint)U16(r) << 16) | (uint)U16(r + 2);
            short v = I16(r + 4);
            if (overrideValues || !_kernPairs.TryGetValue(key, out var old)) _kernPairs[key] = v;
            else _kernPairs[key] = (short)(old + v);
        }
    }

    private int[] FindGposKernLookups()
    {
        int g = _gpos;
        // GPOS header: version, then offsets to ScriptList (+4), FeatureList (+6) and LookupList (+8). The chain is
        // script → language system → feature indices → features tagged 'kern' → lookup indices.
        int scriptList = g + U16(g + 4), featureList = g + U16(g + 6);
        // Prefer the Latin script's default language system, then DFLT, then the first script.
        int langSys = 0;
        int nScripts = U16(scriptList);
        foreach (var wanted in new[] { "latn", "DFLT", null })
        {
            for (int i = 0; i < nScripts && langSys == 0; i++)
            {
                int rec = scriptList + 2 + 6 * i;
                if (wanted != null && Tag(_data, rec) != wanted) continue;
                int script = scriptList + U16(rec + 4);
                int defLang = U16(script);
                if (defLang != 0) langSys = script + defLang;
            }
            if (langSys != 0) break;
        }
        var lookups = new SortedSet<int>();
        int nFeatures = U16(featureList);
        void AddFeature(int fi)
        {
            if (fi < 0 || fi >= nFeatures) return;
            int rec = featureList + 2 + 6 * fi;
            if (Tag(_data, rec) != "kern") return;
            int feature = featureList + U16(rec + 4);
            int n = U16(feature + 2);
            for (int j = 0; j < n; j++) lookups.Add(U16(feature + 4 + 2 * j));
        }
        if (langSys != 0)
        {
            int n = U16(langSys + 4);
            for (int i = 0; i < n; i++) AddFeature(U16(langSys + 6 + 2 * i));
        }
        else
        {
            for (int i = 0; i < nFeatures; i++) AddFeature(i);
        }
        // Keep only pair-adjustment lookups (type 2, or extension type 9 wrapping type 2).
        int lookupList = g + U16(g + 8);
        int nLookups = U16(lookupList);
        var result = new List<int>();
        foreach (var li in lookups)
        {
            if (li >= nLookups) continue;
            int lookup = lookupList + U16(lookupList + 2 + 2 * li);
            int type = U16(lookup);
            if (type == 2) result.Add(lookup);
            else if (type == 9)
            {
                int nSub = U16(lookup + 4);
                if (nSub > 0)
                {
                    int sub = lookup + U16(lookup + 6);
                    if (U16(sub + 2) == 2) result.Add(lookup);
                }
            }
        }
        return result.ToArray();
    }

    private int GposKerning(int left, int right)
    {
        int total = 0;
        foreach (var lookup in _gposLookups)
        {
            int type = U16(lookup);
            int nSub = U16(lookup + 4);
            for (int s = 0; s < nSub; s++)
            {
                int sub = lookup + U16(lookup + 6 + 2 * s);
                if (type == 9)
                {
                    if (U16(sub + 2) != 2) continue;
                    sub += (int)U32(sub + 4);
                }
                if (TryPairPos(sub, left, right, out var v))
                {
                    total += v;
                    break; // first applicable subtable of a lookup wins
                }
            }
        }
        return total;
    }

    private bool TryPairPos(int sub, int left, int right, out int value)
    {
        value = 0;
        // PairPos subtable: format, coverage offset (+2, which left glyphs it applies to), valueFormat1/2 (+4/+6: bit
        // masks of the fields present in the ValueRecords for the first and second glyph, 2 bytes per field).
        // Format 1 lists explicit glyph pairs; format 2 uses glyph classes and a class1 × class2 matrix of records.
        int format = U16(sub);
        int coverage = sub + U16(sub + 2);
        int vf1 = U16(sub + 4), vf2 = U16(sub + 6);
        int size1 = 2 * PopCount(vf1), size2 = 2 * PopCount(vf2);
        int covIndex = CoverageIndex(coverage, left);
        if (covIndex < 0) return false;
        if (format == 1)
        {
            int nSets = U16(sub + 8);
            if (covIndex >= nSets) return false;
            int set = sub + U16(sub + 10 + 2 * covIndex);
            int n = U16(set);
            int recSize = 2 + size1 + size2;
            int lo = 0, hi = n - 1;
            while (lo <= hi)
            {
                int mid = (lo + hi) >> 1;
                int rec = set + 2 + recSize * mid;
                int g2 = U16(rec);
                if (g2 < right) lo = mid + 1;
                else if (g2 > right) hi = mid - 1;
                else
                {
                    value = XAdvance(rec + 2, vf1);
                    return true;
                }
            }
            return false;
        }
        if (format == 2)
        {
            int classDef1 = sub + U16(sub + 8), classDef2 = sub + U16(sub + 10);
            int class1Count = U16(sub + 12), class2Count = U16(sub + 14);
            int c1 = ClassOf(classDef1, left), c2 = ClassOf(classDef2, right);
            if (c1 >= class1Count || c2 >= class2Count) return false;
            int rec = sub + 16 + (c1 * class2Count + c2) * (size1 + size2);
            value = XAdvance(rec, vf1);
            return true;
        }
        return false;
    }

    private static int PopCount(int v) => System.Numerics.BitOperations.PopCount((uint)v);

    /// <summary>Reads XAdvance (bit 2) from a ValueRecord, skipping XPlacement/YPlacement when present.</summary>
    private int XAdvance(int record, int valueFormat)
    {
        if ((valueFormat & 4) == 0) return 0;
        int skip = ((valueFormat & 1) != 0 ? 2 : 0) + ((valueFormat & 2) != 0 ? 2 : 0);
        return I16(record + skip);
    }

    // Coverage table: format 1 = sorted glyph list (index = position), format 2 = sorted ranges (start, end,
    // startCoverageIndex). Returns −1 when the glyph is not covered.
    private int CoverageIndex(int coverage, int glyph)
    {
        int format = U16(coverage);
        if (format == 1)
        {
            int n = U16(coverage + 2);
            int lo = 0, hi = n - 1;
            while (lo <= hi)
            {
                int mid = (lo + hi) >> 1;
                int g = U16(coverage + 4 + 2 * mid);
                if (g < glyph) lo = mid + 1;
                else if (g > glyph) hi = mid - 1;
                else return mid;
            }
        }
        else if (format == 2)
        {
            int n = U16(coverage + 2);
            int lo = 0, hi = n - 1;
            while (lo <= hi)
            {
                int mid = (lo + hi) >> 1;
                int r = coverage + 4 + 6 * mid;
                int start = U16(r), end = U16(r + 2);
                if (glyph < start) hi = mid - 1;
                else if (glyph > end) lo = mid + 1;
                else return U16(r + 4) + glyph - start;
            }
        }
        return -1;
    }

    // Class definition table: format 1 = class array from a start glyph, format 2 = ranges (start, end, class).
    // Glyphs not listed are class 0.
    private int ClassOf(int classDef, int glyph)
    {
        int format = U16(classDef);
        if (format == 1)
        {
            int start = U16(classDef + 2), n = U16(classDef + 4);
            return glyph >= start && glyph < start + n ? U16(classDef + 6 + 2 * (glyph - start)) : 0;
        }
        if (format == 2)
        {
            int n = U16(classDef + 2);
            int lo = 0, hi = n - 1;
            while (lo <= hi)
            {
                int mid = (lo + hi) >> 1;
                int r = classDef + 4 + 6 * mid;
                int start = U16(r), end = U16(r + 2);
                if (glyph < start) hi = mid - 1;
                else if (glyph > end) lo = mid + 1;
                else return U16(r + 4);
            }
        }
        return 0;
    }

    /// <inheritdoc/>
    public override string ToString() => $"{FamilyName} {SubfamilyName} ({GlyphCount} glyphs, {UnitsPerEm} upem)";
}
