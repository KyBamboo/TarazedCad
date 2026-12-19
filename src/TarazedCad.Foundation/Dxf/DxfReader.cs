using System.Globalization;
using System.Text;
using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace TarazedCad.Dxf;

/// <summary>
/// Reads ASCII DXF (R12 through R2018) model-space geometry into 2D curves in millimetres: LINE, ARC, CIRCLE, ELLIPSE,
/// LWPOLYLINE, 2D/3D POLYLINE (bulges, closed, curve/spline-fit vertices), SPLINE (control-point NURBS of any degree,
/// periodic, rational, or fit points only), POINT and INSERT (nested, scaled, rotated, mirrored, MINSERT arrays). Entity
/// coordinate systems (extrusion directions, e.g. arcs with a −Z normal in mirrored drawings) are applied exactly; tilted
/// entities are projected onto the XY plane. TEXT/MTEXT are collected into <see cref="DxfDrawing.Texts"/>; everything else
/// is counted in <see cref="DxfDrawing.Skipped"/>. Paper space is ignored. Binary DXF is rejected with a clear message.
/// </summary>
public static class DxfReader
{
    private const string BinarySentinel = "AutoCAD Binary DXF";

    public static DxfDrawing ReadFile(string path, DxfReadOptions? options = null) => Read(File.ReadAllBytes(path), options);

    public static DxfDrawing Read(byte[] bytes, DxfReadOptions? options = null)
    {
        if (bytes.Length >= BinarySentinel.Length && Encoding.ASCII.GetString(bytes, 0, BinarySentinel.Length) == BinarySentinel)
            throw new DxfFormatException("This is a binary DXF file, which is not supported. Save it as ASCII DXF (e.g. AutoCAD SAVEAS → DXF with the binary option off, or any DXF R12–R2018 ASCII export) and import again.");
        string text;
        int start = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
        try { text = new UTF8Encoding(false, true).GetString(bytes, start, bytes.Length - start); }
        catch (DecoderFallbackException) { text = Encoding.Latin1.GetString(bytes, start, bytes.Length - start); }
        return Parse(text, options);
    }

    public static DxfDrawing Parse(string text, DxfReadOptions? options = null)
    {
        var tags = Tokenize(text);
        var reader = new Parser(tags, options ?? new DxfReadOptions());
        return reader.Run();
    }

    // ------------------------------------------------------------------ tokens

    // ASCII DXF is a flat list of "group code / value" line pairs. The code says what the value is: 0 = start of a
    // record (SECTION, LINE, ...), 2 = name, 8 = layer, 10/20/30 = X/Y/Z of the main point (11/21/31 the second, and so
    // on), 40-48 = reals, 50-58 = angles in degrees, 62 = colour, 70-78 = integer flags, 210/220/230 = extrusion.
    internal readonly record struct Tag(int Code, string Value)
    {
        public double D => double.TryParse(Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;
        public int I => int.TryParse(Value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v
            : double.TryParse(Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? (int)d : 0;
        public string S => Value;
        public override string ToString() => $"{Code}:{Value}";
    }

    internal static List<Tag> Tokenize(string text)
    {
        var tags = new List<Tag>(Math.Max(16, text.Length / 12));
        int pos = 0, line = 0;
        ReadOnlySpan<char> NextLine()
        {
            if (pos >= text.Length) return ReadOnlySpan<char>.Empty;
            int nl = text.IndexOf('\n', pos);
            int end = nl < 0 ? text.Length : nl;
            var span = text.AsSpan(pos, end - pos);
            pos = nl < 0 ? text.Length : nl + 1;
            line++;
            if (span.Length > 0 && span[^1] == '\r') span = span[..^1];
            return span;
        }
        while (pos < text.Length)
        {
            var codeLine = NextLine().Trim();
            if (codeLine.IsEmpty && pos >= text.Length) break;
            if (codeLine.IsEmpty) continue; // tolerate blank lines between pairs
            if (!int.TryParse(codeLine, NumberStyles.Integer, CultureInfo.InvariantCulture, out var code))
                throw new DxfFormatException($"Not a DXF file: expected a group code on line {line}, found '{Truncate(codeLine.ToString())}'.");
            if (pos > text.Length) throw new DxfFormatException($"Unexpected end of file after group code {code} on line {line}.");
            var value = NextLine();
            // Strings keep inner spaces; numbers are trimmed when parsed.
            tags.Add(new Tag(code, value.ToString()));
            if (code == 0 && value.Trim().SequenceEqual("EOF")) break;
        }
        if (tags.Count == 0) throw new DxfFormatException("The file is empty.");
        return tags;
    }

    private static string Truncate(string s) => s.Length > 40 ? s[..40] + "…" : s;

    // \U+XXXX is a Unicode code point in hex; %%d = degree sign, %%c = diameter sign, %%p = plus/minus, %%% = '%'.
    /// <summary>Decodes AutoCAD escapes in strings: \U+XXXX and %%d/%%c/%%p.</summary>
    internal static string DecodeText(string s)
    {
        if (s.IndexOf('\\') < 0 && s.IndexOf("%%", StringComparison.Ordinal) < 0) return s;
        var sb = new StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] == '\\' && i + 6 < s.Length && (s[i + 1] == 'U' || s[i + 1] == 'u') && s[i + 2] == '+'
                && int.TryParse(s.AsSpan(i + 3, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var cp))
            { sb.Append((char)cp); i += 6; continue; }
            if (s[i] == '%' && i + 2 < s.Length && s[i + 1] == '%')
            {
                switch (char.ToLowerInvariant(s[i + 2]))
                {
                    case 'd': sb.Append('°'); i += 2; continue;
                    case 'c': sb.Append('Ø'); i += 2; continue;
                    case 'p': sb.Append('±'); i += 2; continue;
                    case '%': sb.Append('%'); i += 2; continue;
                    case 'u': case 'o': i += 2; continue; // underline / overline toggles
                }
            }
            sb.Append(s[i]);
        }
        return sb.ToString();
    }

    /// <summary>Removes MTEXT formatting codes (fonts, colours, stacking) and turns \P into new lines.</summary>
    internal static string PlainMText(string s)
    {
        var sb = new StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            char ch = s[i];
            if (ch == '{' || ch == '}') continue;
            if (ch == '\\' && i + 1 < s.Length)
            {
                char k = s[i + 1];
                // \P = paragraph break; \L \O \K \N toggle underline/overline/strike-through or start a new column;
                // \~ = non-breaking space; \S...; = stacked fraction (written out as a/b). Others take parameters up
                // to the next ';'.
                if (k is 'P' or 'p') { sb.Append('\n'); i++; continue; }
                if (k is '\\' or '{' or '}') { sb.Append(k); i++; continue; }
                if (k is 'U' or 'u') { sb.Append('\\'); continue; }
                if (k is 'L' or 'l' or 'O' or 'o' or 'K' or 'k' or 'N' or 'n') { i++; continue; }
                if (k is '~') { sb.Append(' '); i++; continue; }
                // \fArial|b0;  \H2.5;  \C1;  \S1^2;  \A1;  \Q15;  \W0.8;  \T1.2;
                int semi = s.IndexOf(';', i + 1);
                if (semi > 0) { if (k is 'S' or 's') sb.Append(s.AsSpan(i + 2, semi - i - 2).ToString().Replace('^', '/').Replace('#', '/')); i = semi; continue; }
            }
            sb.Append(ch);
        }
        return DecodeText(sb.ToString());
    }

    // ------------------------------------------------------------------ raw structure

    internal sealed class RawEntity
    {
        public string Type = "";
        public readonly List<Tag> Tags = new();
        public List<RawEntity>? Sub;

        public bool Has(int code) { foreach (var t in Tags) if (t.Code == code) return true; return false; }
        public Tag? First(int code) { foreach (var t in Tags) if (t.Code == code) return t; return null; }
        public double D(int code, double def = 0) => First(code) is { } t ? t.D : def;
        public int I(int code, int def = 0) => First(code) is { } t ? t.I : def;
        public string S(int code, string def = "") => First(code) is { } t ? t.S.Trim() : def;
        /// <summary>First point with x in <paramref name="code"/> (y, z in code + 10, code + 20 right after it).</summary>
        public Vec3d V(int code, Vec3d def = default)
        {
            for (int k = 0; k < Tags.Count; k++)
            {
                if (Tags[k].Code != code) continue;
                double x = Tags[k].D, y = def.Y, z = def.Z;
                if (k + 1 < Tags.Count && Tags[k + 1].Code == code + 10)
                {
                    y = Tags[k + 1].D;
                    if (k + 2 < Tags.Count && Tags[k + 2].Code == code + 20) z = Tags[k + 2].D;
                }
                return new Vec3d(x, y, z);
            }
            return def;
        }
        /// <summary>Repeated points (10/20/30 sequences) in file order.</summary>
        public List<Vec3d> Points(int code)
        {
            var list = new List<Vec3d>();
            double x = 0, y = 0, z = 0; bool open = false;
            foreach (var t in Tags)
            {
                if (t.Code == code) { if (open) list.Add(new Vec3d(x, y, z)); x = t.D; y = 0; z = 0; open = true; }
                else if (open && t.Code == code + 10) y = t.D;
                else if (open && t.Code == code + 20) z = t.D;
            }
            if (open) list.Add(new Vec3d(x, y, z));
            return list;
        }
        public List<double> All(int code) { var l = new List<double>(); foreach (var t in Tags) if (t.Code == code) l.Add(t.D); return l; }
        // Extrusion direction (210/220/230): the normal of the entity's own coordinate system (OCS); +Z by default.
        public Vec3d Extrusion()
        {
            var n = V(210, Vec3d.UnitZ);
            return n.LengthSquared > 1e-24 ? n.Normalized() : Vec3d.UnitZ;
        }
    }

    internal sealed class RawBlock
    {
        public string Name = "";
        public int Flags;
        public Vec3d Base;
        public readonly List<RawEntity> Entities = new();
    }

    // ------------------------------------------------------------------ parser

    private sealed class Parser
    {
        private readonly List<Tag> _t;
        private readonly DxfReadOptions _o;
        private int _i;
        private readonly DxfDrawing _d = new();
        private readonly Dictionary<string, List<Tag>> _header = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, DxfLayer> _layers = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, RawBlock> _blocks = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<RawEntity> _entities = new();
        private readonly List<(string Pattern, bool Exclude)> _filter = new();
        private readonly HashSet<string> _warned = new();
        private int _source, _items;
        private bool _limitHit;
        private int _splineType = 6;

        public Parser(List<Tag> tags, DxfReadOptions o)
        {
            _t = tags; _o = o;
            if (o.Layers != null)
                foreach (var raw in o.Layers)
                {
                    var p = raw.Trim();
                    if (p.Length == 0) continue;
                    bool ex = p[0] is '-' or '!';
                    _filter.Add((ex ? p[1..].Trim() : p, ex));
                }
        }

        private bool AtEnd => _i >= _t.Count;
        private Tag Cur => _t[_i];
        private bool Is0(string name) => !AtEnd && Cur.Code == 0 && Cur.Value.Trim().Equals(name, StringComparison.OrdinalIgnoreCase);

        private void Warn(string key, string message) { if (_warned.Add(key)) _d.Warnings.Add(message); }

        // File layout: a series of "0 SECTION / 2 name ... 0 ENDSEC" blocks (HEADER, CLASSES, TABLES, BLOCKS, ENTITIES,
        // OBJECTS), ended by "0 EOF". Only the four sections handled below matter for geometry.
        public DxfDrawing Run()
        {
            bool sawSection = false;
            while (!AtEnd)
            {
                if (Is0("EOF")) break;
                if (Is0("SECTION"))
                {
                    sawSection = true;
                    _i++;
                    string name = !AtEnd && Cur.Code == 2 ? Cur.Value.Trim().ToUpperInvariant() : "";
                    if (!AtEnd && Cur.Code == 2) _i++;
                    switch (name)
                    {
                        case "HEADER": ReadHeader(); break;
                        case "TABLES": ReadTables(); break;
                        case "BLOCKS": ReadBlocks(); break;
                        case "ENTITIES": ReadEntityList(_entities, "ENDSEC"); break;
                        default: SkipTo("ENDSEC"); break;
                    }
                    if (Is0("ENDSEC")) _i++;
                    continue;
                }
                _i++;
            }
            if (!sawSection) throw new DxfFormatException("Not a DXF file: no SECTION found.");
            ApplyHeader();
            Convert();
            return _d;
        }

        private void SkipTo(string end) { while (!AtEnd && !Is0(end) && !Is0("EOF")) _i++; }

        // HEADER: each variable is a "9 $NAME" tag followed by its value tag(s), e.g. "9 $INSUNITS / 70 4".
        private void ReadHeader()
        {
            string? var = null;
            while (!AtEnd && !Is0("ENDSEC") && !Is0("EOF"))
            {
                var t = Cur; _i++;
                if (t.Code == 9) { var = t.Value.Trim(); _header[var] = new List<Tag>(); }
                else if (var != null) _header[var].Add(t);
            }
        }

        private Tag? H(string name, int code) => _header.TryGetValue(name, out var l) ? l.FirstOrDefault(x => x.Code == code) is var t && t.Value != null ? t : null : null;

        private void ApplyHeader()
        {
            _d.Version = H("$ACADVER", 1)?.Value.Trim() ?? "";
            if (H("$SPLINETYPE", 70) is { } st) _splineType = st.I;
            var ins = H("$INSUNITS", 70);
            _d.FileUnits = ins is { } iu && Enum.IsDefined(typeof(DxfUnit), iu.I) ? (DxfUnit)iu.I : DxfUnit.Unitless;
            if (_o.Units is { } ov) { _d.Units = ov; _d.UnitsSource = "override"; }
            else if (_d.FileUnits != DxfUnit.Unitless) { _d.Units = _d.FileUnits; _d.UnitsSource = "$INSUNITS"; }
            else if (H("$MEASUREMENT", 70) is { } me) { _d.Units = me.I == 0 ? DxfUnit.Inches : DxfUnit.Millimeters; _d.UnitsSource = "$MEASUREMENT"; }
            else { _d.Units = DxfUnit.Millimeters; _d.UnitsSource = "default"; }
            // ($MEASUREMENT 0 = imperial, 1 = metric; it only says which defaults the drawing was made with.)
            _d.ScaleToMm = DxfUnits.ToMillimeters(_d.Units);
            if (_d.Units == DxfUnit.Unitless) _d.ScaleToMm = 1;
        }

        private void ReadTables()
        {
            while (!AtEnd && !Is0("ENDSEC") && !Is0("EOF"))
            {
                if (Is0("TABLE"))
                {
                    _i++;
                    var tname = !AtEnd && Cur.Code == 2 ? Cur.Value.Trim().ToUpperInvariant() : "";
                    // Skip the table header up to the first record or ENDTAB.
                    while (!AtEnd && Cur.Code != 0) _i++;
                    while (!AtEnd && !Is0("ENDTAB") && !Is0("ENDSEC") && !Is0("EOF"))
                    {
                        var e = ReadEntity();
                        if (tname == "LAYER" && e.Type == "LAYER") AddLayerRecord(e);
                    }
                    if (Is0("ENDTAB")) _i++;
                    continue;
                }
                _i++;
            }
        }

        private void AddLayerRecord(RawEntity e)
        {
            // LAYER record: 2 name, 62 colour (negative = off), 70 flags (bit 1 frozen, bit 4 locked), 6 linetype,
            // 370 lineweight.
            var name = DecodeText(e.S(2, "0"));
            int color = e.I(62, 7), flags = e.I(70);
            var layer = new DxfLayer
            {
                Name = name, Color = Math.Abs(color) is var c && c is >= 1 and <= 255 ? c : 7, Off = color < 0, Frozen = (flags & 1) != 0, Locked = (flags & 4) != 0,
                Linetype = e.S(6, "CONTINUOUS").ToUpperInvariant(), Lineweight = e.I(370, -3),
            };
            if (_layers.TryAdd(name, layer)) _d.Layers.Add(layer);
        }

        private DxfLayer LayerOf(string name)
        {
            if (_layers.TryGetValue(name, out var l)) return l;
            l = new DxfLayer { Name = name };
            _layers[name] = l; _d.Layers.Add(l);
            return l;
        }

        private void ReadBlocks()
        {
            while (!AtEnd && !Is0("ENDSEC") && !Is0("EOF"))
            {
                if (Is0("BLOCK"))
                {
                    var head = ReadEntity();
                    var b = new RawBlock { Name = DecodeText(head.S(2)), Flags = head.I(70), Base = head.V(10) };
                    ReadEntityList(b.Entities, "ENDBLK");
                    if (Is0("ENDBLK")) ReadEntity();
                    if (b.Name.Length > 0) _blocks[b.Name] = b;
                    continue;
                }
                _i++;
            }
        }

        /// <summary>Reads one "0/TYPE" record with its tags (the cursor is on the 0 tag).</summary>
        private RawEntity ReadEntity()
        {
            var e = new RawEntity { Type = Cur.Value.Trim().ToUpperInvariant() };
            _i++;
            while (!AtEnd && Cur.Code != 0) { e.Tags.Add(Cur); _i++; }
            return e;
        }

        private void ReadEntityList(List<RawEntity> list, string end)
        {
            while (!AtEnd && !Is0(end) && !Is0("ENDSEC") && !Is0("EOF"))
            {
                if (Cur.Code != 0) { _i++; continue; }
                var e = ReadEntity();
                // Old-style POLYLINE is followed by its VERTEX records and a SEQEND; an INSERT with 66 = 1 likewise by
                // its ATTRIBs. Gather them under the parent so they are not read as separate entities.
                if (e.Type == "POLYLINE" || (e.Type == "INSERT" && e.I(66) == 1))
                {
                    e.Sub = new List<RawEntity>();
                    while (!AtEnd && Cur.Code == 0 && (Is0("VERTEX") || Is0("ATTRIB"))) e.Sub.Add(ReadEntity());
                    if (Is0("SEQEND")) ReadEntity();
                }
                list.Add(e);
            }
        }

        // ------------------------------------------------------------------ conversion

        private sealed record Ctx(Affine2 M, int Depth, string? InsertLayer, int InsertColor, string InsertLinetype);

        private void Convert()
        {
            var top = new Ctx(Affine2.Scale(_d.ScaleToMm), 0, null, 7, "CONTINUOUS");
            var model = _entities;
            // Group 67 = 1 marks paper space. Some writers put model space only in the *Model_Space block; use it when
            // the ENTITIES section has nothing in model space.
            if (!_entities.Any(e => e.I(67) != 1) && _blocks.TryGetValue("*Model_Space", out var ms) && ms.Entities.Count > 0) model = ms.Entities;
            foreach (var e in model)
            {
                if (_limitHit) break;
                if (e.I(67) == 1) { Count("(paper space)"); continue; }
                Process(e, top);
            }
        }

        private void Count(string key) { _d.Skipped.TryGetValue(key, out var n); _d.Skipped[key] = n + 1; }

        private bool LayerIncluded(DxfLayer layer)
        {
            if (!_o.IncludeHiddenLayers && !layer.Visible) return false;
            if (_filter.Count == 0) return true;
            bool anyInclude = _filter.Any(f => !f.Exclude);
            bool inc = !anyInclude;
            foreach (var (p, ex) in _filter)
                if (Glob(p, layer.Name)) { if (ex) return false; inc = true; }
            return inc;
        }

        // Case-insensitive wildcard match ('*' any run, '?' one character). On a mismatch after a '*', retry with the
        // star swallowing one more character (classic single-star backtracking, no recursion).
        internal static bool Glob(string pattern, string text)
        {
            int p = 0, t = 0, star = -1, mark = 0;
            while (t < text.Length)
            {
                if (p < pattern.Length && (pattern[p] == '?' || char.ToUpperInvariant(pattern[p]) == char.ToUpperInvariant(text[t]))) { p++; t++; }
                else if (p < pattern.Length && pattern[p] == '*') { star = p++; mark = t; }
                else if (star >= 0) { p = star + 1; t = ++mark; }
                else return false;
            }
            while (p < pattern.Length && pattern[p] == '*') p++;
            return p == pattern.Length;
        }

        // The DXF "arbitrary axis algorithm": an entity's OCS X axis is Wy × N when N is within 1/64 of the world Z
        // axis (both |Nx| and |Ny| below 1/64), else Wz × N; Y = N × X. Every DXF reader must use exactly this rule.
        private static (Vec3d Ax, Vec3d Ay) OcsAxes(Vec3d n)
        {
            Vec3d ax = Math.Abs(n.X) < 1.0 / 64 && Math.Abs(n.Y) < 1.0 / 64 ? Vec3d.Cross(Vec3d.UnitY, n) : Vec3d.Cross(Vec3d.UnitZ, n);
            ax = ax.Normalized();
            return (ax, Vec3d.Cross(n, ax).Normalized());
        }

        /// <summary>OCS (x, y) at elevation z → WCS XY.</summary>
        private Affine2 Ocs(Vec3d n, double elevation, string type)
        {
            if (n.X == 0 && n.Y == 0 && n.Z > 0) return new Affine2(1, 0, 0, 1, 0, 0);
            var (ax, ay) = OcsAxes(n);
            if (Math.Abs(Math.Abs(n.Z) - 1) > 1e-9) Warn("tilt", "Some entities do not lie in the XY plane; they were projected onto it.");
            // WCS = x·Ax + y·Ay + elevation·N; keeping only world X and Y gives this 2D map (the projection onto XY).
            return new Affine2(ax.X, ay.X, ax.Y, ay.Y, n.X * elevation, n.Y * elevation);
        }

        private (string Layer, DxfLayer L, int Color, string Linetype) Style(RawEntity e, Ctx ctx)
        {
            var name = DecodeText(e.S(8, "0"));
            if (name.Length == 0) name = "0";
            if (ctx.InsertLayer != null && name == "0") name = ctx.InsertLayer;
            var layer = LayerOf(name);
            // Colour 256 = BYLAYER, 0 = BYBLOCK (take the inserting INSERT's colour). Likewise entities on layer "0"
            // inside a block take the INSERT's layer, as AutoCAD displays them.
            int c = e.I(62, 256);
            int color = c == 256 ? layer.Color : c == 0 ? ctx.InsertColor : Math.Abs(c);
            var lt = e.S(6, "BYLAYER").ToUpperInvariant();
            lt = lt == "BYLAYER" ? layer.Linetype : lt == "BYBLOCK" ? ctx.InsertLinetype : lt;
            return (layer.Name, layer, color, lt);
        }

        private void Process(RawEntity e, Ctx ctx)
        {
            // Group 60 = 1: entity marked invisible.
            if (e.I(60) == 1) { Count("(invisible)"); return; }
            if (e.Type == "INSERT") { Insert(e, ctx); return; }
            var (layerName, layer, color, lt) = Style(e, ctx);
            if (e.Type is "ATTDEF" or "SEQEND" or "VERTEX" or "ENDBLK") return;
            layer.EntityCount++;
            if (!LayerIncluded(layer)) { Count("(filtered layers)"); return; }
            int src = ++_source;
            int before = _d.Curves.Count + _d.Points.Count + _d.Texts.Count;
            void AddCurve(Curve2d? c, List<Vec2d>? fit = null)
            {
                if (c == null) return;
                _d.Curves.Add(new DxfCurve { Curve = c, Layer = layerName, Color = color, Linetype = lt, EntityType = e.Type, SourceId = src, FitPoints = fit });
            }
            try
            {
                switch (e.Type)
                {
                    case "LINE":
                        {
                            var a = ctx.M.Apply(e.V(10).XY); var b = ctx.M.Apply(e.V(11).XY);
                            if (Vec2d.Distance(a, b) > 0) AddCurve(new LineSeg2d(a, b));
                            break;
                        }
                    case "POINT":
                        _d.Points.Add(new DxfPoint(ctx.M.Apply(e.V(10).XY), layerName, src));
                        break;
                    case "CIRCLE":
                        {
                            var n = e.Extrusion(); var c = e.V(10); var r = e.D(40);
                            if (!(r > 0)) break;
                            AddCurve(DxfGeometry.Transform(new CircleSeg2d(c.XY, r), ctx.M * Ocs(n, c.Z, e.Type)));
                            break;
                        }
                    case "ARC":
                        {
                            var n = e.Extrusion(); var c = e.V(10); var r = e.D(40);
                            if (!(r > 0)) break;
                            // ARC: 50/51 = start/end angle in degrees, always counter-clockwise in the OCS; an end
                            // equal to the start means a full turn.
                            double a0 = e.D(50), a1 = e.D(51);
                            double sw = (a1 - a0) % 360; if (sw < 0) sw += 360; if (sw < 1e-12) sw = 360;
                            AddCurve(DxfGeometry.Transform(new ArcSeg2d(c.XY, r, MathX.Rad(a0), MathX.Rad(sw)), ctx.M * Ocs(n, c.Z, e.Type)));
                            break;
                        }
                    case "ELLIPSE":
                        {
                            // ELLIPSE is in world coordinates (no OCS): 10 centre, 11 major-axis end point relative to
                            // the centre, 40 minor/major ratio, 41/42 start/end parameter (radians); minor = N × major.
                            var n = e.Extrusion(); var c = e.V(10); var maj = e.V(11); var ratio = e.D(40, 1);
                            double t0 = e.D(41, 0), t1 = e.D(42, MathX.TwoPi);
                            double sw = t1 - t0;
                            while (sw <= 1e-12) sw += MathX.TwoPi;
                            if (sw > MathX.TwoPi + 1e-9) sw %= MathX.TwoPi;
                            var minor = Vec3d.Cross(n, maj) * ratio;
                            AddCurve(DxfGeometry.Transform(DxfGeometry.Conic(c.XY, maj.XY, minor.XY, t0, sw) ?? throw new FormatException("degenerate ellipse"), ctx.M));
                            break;
                        }
                    case "LWPOLYLINE":
                        {
                            // LWPOLYLINE: OCS vertices as repeated 10/20 pairs, each optionally followed by a 42 bulge
                            // for the segment to the next vertex; 38 = elevation, 70 bit 1 = closed.
                            var n = e.Extrusion();
                            var verts = LwVertices(e);
                            bool closed = (e.I(70) & 1) != 0;
                            var m = ctx.M * Ocs(n, e.D(38), e.Type);
                            for (int i = 0; i < verts.Count - (closed ? 0 : 1); i++)
                            {
                                var (p, b) = verts[i]; var q = verts[(i + 1) % verts.Count].P;
                                var seg = DxfGeometry.BulgeSegment(p, q, b);
                                if (seg != null) AddCurve(DxfGeometry.Transform(seg, m));
                            }
                            if (verts.Count == 1) _d.Points.Add(new DxfPoint(m.Apply(verts[0].P), layerName, src));
                            break;
                        }
                    case "POLYLINE":
                        Polyline(e, ctx, AddCurve);
                        break;
                    case "SPLINE":
                        Spline(e, ctx, AddCurve);
                        break;
                    case "TEXT":
                        {
                            // TEXT: 72/73 = horizontal/vertical justification; for anything but baseline-left the
                            // alignment point 11 is the anchor and 10 is only a computed position.
                            var n = e.Extrusion(); var p10 = e.V(10); int h = e.I(72), v = e.I(73);
                            var p = (h != 0 || v != 0) && e.Has(11) ? e.V(11) : p10;
                            var m = ctx.M * Ocs(n, p10.Z, e.Type);
                            var rot = MathX.Rad(e.D(50));
                            var dir = m.ApplyVector(Vec2d.FromAngle(rot));
                            _d.Texts.Add(new DxfText(m.Apply(p.XY), DecodeText(e.S(1)), e.D(40) * Math.Sqrt(Math.Abs(m.Determinant)), dir.Angle, layerName, e.Type, h, v));
                            break;
                        }
                    case "MTEXT":
                        {
                            // Long MTEXT is split into 250-character chunks: 3 tags first, then the final 1 tag. 71 =
                            // attachment point 1..9 (top-left .. bottom-right), mapped to H 0..2 and TEXT-style V 3..1.
                            var sb = new StringBuilder();
                            foreach (var t in e.Tags) if (t.Code is 3) sb.Append(t.Value);
                            foreach (var t in e.Tags) if (t.Code is 1) sb.Append(t.Value);
                            var dirv = e.Has(11) ? e.V(11).XY : Vec2d.FromAngle(MathX.Rad(e.D(50)));
                            var dir = ctx.M.ApplyVector(dirv);
                            int att = e.I(71, 1);
                            _d.Texts.Add(new DxfText(ctx.M.Apply(e.V(10).XY), PlainMText(sb.ToString()), e.D(40) * Math.Sqrt(Math.Abs(ctx.M.Determinant)), dir.Angle, layerName, e.Type, (att - 1) % 3, 3 - (att - 1) / 3));
                            break;
                        }
                    default:
                        Count(e.Type);
                        break;
                }
            }
            catch (Exception ex) when (ex is ArgumentException or FormatException or InvalidOperationException or IndexOutOfRangeException or ArgumentOutOfRangeException)
            {
                Count(e.Type + " (invalid)");
                Warn("bad:" + e.Type, $"Skipped invalid {e.Type} entities ({ex.Message}).");
            }
            int produced = _d.Curves.Count + _d.Points.Count + _d.Texts.Count - before;
            if (produced > 0) layer.ReadCount++;
            _items += produced;
            if (_items > _o.MaxItems && !_limitHit) { _limitHit = true; Warn("limit", $"Stopped after {_o.MaxItems} items (MaxItems)."); }
        }

        private static List<(Vec2d P, double Bulge)> LwVertices(RawEntity e)
        {
            var list = new List<(Vec2d, double)>();
            double x = 0, y = 0, b = 0; bool open = false;
            foreach (var t in e.Tags)
            {
                switch (t.Code)
                {
                    case 10: if (open) list.Add((new Vec2d(x, y), b)); x = t.D; y = 0; b = 0; open = true; break;
                    case 20: if (open) y = t.D; break;
                    case 42: if (open) b = t.D; break;
                }
            }
            if (open) list.Add((new Vec2d(x, y), b));
            return list;
        }

        private void Polyline(RawEntity e, Ctx ctx, Action<Curve2d?, List<Vec2d>?> add)
        {
            // POLYLINE flags (70): 1 closed, 4 spline-fit, 8 3D polyline, 16 polygon mesh, 64 polyface mesh.
            // VERTEX flags: 8 = vertex added by spline fitting, 16 = spline frame control point.
            int flags = e.I(70);
            if ((flags & (16 | 64)) != 0) { Count("POLYLINE (mesh)"); return; }
            var verts = (e.Sub ?? new()).Where(v => v.Type == "VERTEX").ToList();
            bool closed = (flags & 1) != 0, is3d = (flags & 8) != 0;
            if ((flags & 4) != 0)
            {
                var fitted = verts.Where(v => (v.I(70) & 8) != 0).ToList();
                if (fitted.Count >= 2) verts = fitted;
                else
                {
                    // Only the frame: build the uniform B-spline AutoCAD would display ($SPLINETYPE 5 = quadratic, 6 = cubic).
                    var frame = verts.Where(v => (v.I(70) & 16) != 0).Select(v => v.V(10).XY).ToList();
                    if (frame.Count < 2) frame = verts.Select(v => v.V(10).XY).ToList();
                    if (closed && frame.Count > 2) frame.Add(frame[0]);
                    int deg = Math.Min(_splineType == 5 ? 2 : 3, frame.Count - 1);
                    var m0 = is3d ? ctx.M : ctx.M * Ocs(e.Extrusion(), e.V(10).Z, e.Type);
                    if (frame.Count >= 2) add(DxfGeometry.Transform(new SplineSeg2d(frame, deg), m0), null);
                    return;
                }
            }
            else verts = verts.Where(v => (v.I(70) & 16) == 0).ToList();
            var m = is3d ? ctx.M : ctx.M * Ocs(e.Extrusion(), e.V(10).Z, e.Type);
            var pts = verts.Select(v => (P: v.V(10).XY, B: is3d ? 0 : v.D(42))).ToList();
            for (int i = 0; i < pts.Count - (closed ? 0 : 1); i++)
            {
                var seg = DxfGeometry.BulgeSegment(pts[i].P, pts[(i + 1) % pts.Count].P, pts[i].B);
                if (seg != null) add(DxfGeometry.Transform(seg, m), null);
            }
        }

        // SPLINE: 71 degree, 70 flags (bit 2 periodic), 10 control points, 40 knots, 41 weights (only when rational),
        // 11 fit points, 12/13 start/end tangents. Unlike most 2D entities its coordinates are in world space.
        private void Spline(RawEntity e, Ctx ctx, Action<Curve2d?, List<Vec2d>?> add)
        {
            int deg = e.I(71, 3);
            var ctrl = e.Points(10).Select(p => p.XY).ToList();
            var fit = e.Points(11).Select(p => p.XY).ToList();
            var knots = e.All(40);
            var weights = e.All(41);
            SplineSeg2d? s = null;
            if (ctrl.Count >= 2)
            {
                deg = Math.Clamp(deg, 1, ctrl.Count - 1);
                var w = weights.Count == ctrl.Count ? weights : null;
                if (knots.Count == ctrl.Count + deg + 1)
                    s = DxfGeometry.Clamp(ctrl, deg, knots, w);
                else if ((e.I(70) & 2) != 0 && knots.Count == ctrl.Count + 1 && ctrl.Count > deg)
                    s = DxfGeometry.Periodic(ctrl, deg, knots, w); // AcGe periodic form: n + 1 knots
                else
                {
                    Warn("knots", "Some SPLINE entities had an inconsistent knot vector; a clamped uniform one was used.");
                    s = new SplineSeg2d(ctrl, deg, null, w);
                }
            }
            else if (fit.Count >= 2)
            {
                // Fit points only: build the curve the way AutoCAD/BricsCAD do (always cubic).
                Vec2d? t0 = e.Has(12) ? e.V(12).XY : null, t1 = e.Has(13) ? e.V(13).XY : null;
                s = DxfGeometry.CadFitSpline(fit, t0, t1);
            }
            if (s == null) { Count("SPLINE (empty)"); return; }
            var fitMm = fit.Count >= 2 ? fit.Select(ctx.M.Apply).ToList() : null;
            add(DxfGeometry.Transform(s, ctx.M), fitMm);
        }

        private void Insert(RawEntity e, Ctx ctx)
        {
            var (layerName, layer, color, lt) = Style(e, ctx);
            if (!_o.IncludeHiddenLayers && layer.Frozen) { Count("(hidden layers)"); return; }
            var name = DecodeText(e.S(2));
            if (!_blocks.TryGetValue(name, out var block)) { Warn("noblock:" + name, $"Block '{name}' is referenced but not defined."); Count("INSERT (missing block)"); return; }
            if ((block.Flags & 4) != 0) { Count("INSERT (external reference)"); Warn("xref", "External references (XREF) are not loaded."); return; }
            if (ctx.Depth >= _o.MaxBlockDepth) { Count("INSERT (too deep)"); Warn("depth", $"Block nesting deeper than {_o.MaxBlockDepth} was skipped (recursive block?)."); return; }
            // INSERT: 10 insertion point (OCS), 41/42 X/Y scale, 50 rotation (degrees), 70/71 column/row counts and
            // 44/45 column/row spacing for MINSERT arrays. Block coordinates map to the parent by: subtract the
            // block's base point, scale, rotate, move to the insertion point (plus array offset), then apply the OCS.
            var n = e.Extrusion(); var ins = e.V(10);
            double sx = e.D(41, 1), sy = e.D(42, 1);
            if (sx == 0) sx = 1; if (sy == 0) sy = 1;
            double rot = MathX.Rad(e.D(50));
            int cols = Math.Max(1, e.I(70, 1)), rows = Math.Max(1, e.I(71, 1));
            double cs = e.D(44), rs = e.D(45);
            if ((long)cols * rows > 100000) { Warn("array", "A block array with more than 100000 instances was truncated."); cols = Math.Min(cols, 1000); rows = Math.Min(rows, 100); }
            var ocs = Ocs(n, ins.Z, "INSERT");
            var basis = Affine2.Rotation(rot) * Affine2.Scale(sx, sy) * Affine2.Translation(-block.Base.XY);
            var child = new Ctx(ctx.M, ctx.Depth + 1, layerName, color, lt);
            for (int r = 0; r < rows; r++)
                for (int c = 0; c < cols; c++)
                {
                    var off = ins.XY + new Vec2d(c * cs, r * rs).Rotate(rot);
                    var m = ctx.M * ocs * Affine2.Translation(off) * basis;
                    var cc = child with { M = m };
                    foreach (var be in block.Entities)
                    {
                        if (_limitHit) return;
                        Process(be, cc);
                    }
                }
        }
    }
}
