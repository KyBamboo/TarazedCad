using TarazedCad.Geometry;
using TarazedCad.Mathematics;
using TarazedCad.Text;

namespace TarazedCad.Sketching;

/// <summary>Generated geometry of a <see cref="SkText"/> in sketch coordinates.</summary>
public sealed class TextGeometry
{
    public static readonly TextGeometry Empty = new(Array.Empty<Loop2d>(), Array.Empty<IReadOnlyList<Vec2d>>(), false, "", null, 0, 0);

    public TextGeometry(IReadOnlyList<Loop2d> contours, IReadOnlyList<IReadOnlyList<Vec2d>> strokes, bool isStroke, string fontName, string? note,
        double blockWidth, double blockHeight)
    {
        Contours = contours; Strokes = strokes; IsStroke = isStroke; FontName = fontName; Note = note; BlockWidth = blockWidth; BlockHeight = blockHeight;
    }

    /// <summary>
    /// Closed glyph contours (outline fonts), exactly as the font draws them: lines and quadratic B-splines, each G1 run
    /// of the TrueType contour one C1 spline, split at corners. Orientation is the font's (fill with the non-zero rule).
    /// </summary>
    public IReadOnlyList<Loop2d> Contours { get; }
    /// <summary>Open pen strokes (single-line font).</summary>
    public IReadOnlyList<IReadOnlyList<Vec2d>> Strokes { get; }
    public bool IsStroke { get; }
    /// <summary>Family and style actually used, e.g. "Liberation Sans Bold".</summary>
    public string FontName { get; }
    /// <summary>Why the result differs from the request (missing font/style/characters), or null.</summary>
    public string? Note { get; }
    /// <summary>Ink width of the widest line (mm).</summary>
    public double BlockWidth { get; }
    /// <summary>First cap line to last baseline (mm): the height the frame is fitted to.</summary>
    public double BlockHeight { get; }
    public int CurveCount => Contours.Sum(c => c.Segments.Count);

    /// <summary>Strokes for engraving: the pen strokes, or for outline fonts each contour as a closed polyline.</summary>
    public IEnumerable<IReadOnlyList<Vec2d>> EngravingPaths(double chordTol)
    {
        if (IsStroke) { foreach (var s in Strokes) yield return s; yield break; }
        foreach (var c in Contours)
        {
            var poly = c.ToPolygon(chordTol);
            if (poly.Count < 2) continue;
            poly.Add(poly[0]);
            yield return poly;
        }
    }
}

/// <summary>
/// Lays out sketch text: font resolution (<see cref="FontCatalog"/>), kerning, letter and line spacing, alignment in
/// the frame and conversion of glyph outlines into sketch curves.
/// <para>
/// Curve representation: TrueType glyphs are chains of quadratic Béziers. Each run of the contour between corners is
/// turned into ONE quadratic B-spline whose knot spacing reproduces every Bézier piece exactly (the B-spline's
/// junction point between two control points divides them in the ratio of the adjacent knot intervals, so the
/// intervals are chosen from the on-curve points). The result is exact (no fitting tolerance) and C1 inside a run,
/// so Extrude produces one smooth side face per run instead of one face per Bézier; both kernels take B-splines
/// natively (OpenCascade as Geom_BSplineCurve, the mesh kernel by flattening with its chord tolerance).
/// A junction counts as smooth when the tangents agree within <see cref="SmoothAngleDegrees"/> and the on-curve point
/// lies within <see cref="SmoothSnapUnits"/> font units of the line through its neighbouring control points (font
/// coordinates are integers, so smooth points are collinear only to rounding); such points move by at most that much
/// (≈0.002 mm at 5 mm cap height for a 2048-unit font). Every other junction stays an exact corner.
/// </para>
/// </summary>
public static class TextLayout
{
    /// <summary>Maximum tangent kink of a junction merged into one C1 run.</summary>
    public const double SmoothAngleDegrees = 3.0;
    /// <summary>Maximum distance (font units) an on-curve point moves when it is merged into a C1 run.</summary>
    public const double SmoothSnapUnits = 0.5;

    private sealed class PlacedGlyph
    {
        public int Glyph;          // TrueType glyph index, or the character for the stroke font
        public double PenX;        // font units from the line start
        public GlyphOutline? Outline;
        public HersheyFont.Glyph? Stroke;
    }

    private sealed class ShapedLine
    {
        public readonly List<PlacedGlyph> Glyphs = new();
        public double InkMin = double.MaxValue, InkMax = double.MinValue; // font units
        public bool HasInk => InkMax >= InkMin;
    }

    private sealed class Shaped
    {
        public readonly List<ShapedLine> Lines = new();
        public double Scale;           // mm per font unit
        public double CapHeight;       // font units
        public double Pitch;           // mm between baselines
        public bool IsStroke;
        public string FontName = "";
        public string? Note;
        public double BlockWidth => Lines.Where(l => l.HasInk).Select(l => (l.InkMax - l.InkMin) * Scale).DefaultIfEmpty(0).Max();
        public double BlockHeight(double height) => height + Math.Max(0, Lines.Count - 1) * Pitch;
    }

    /// <summary>Block size (ink width of the widest line, cap line to last baseline) for frame fitting.</summary>
    public static (double Width, double Height, string? Note) Measure(SkText t)
    {
        var s = Shape(t);
        return (s.BlockWidth, s.BlockHeight(t.Height), s.Note);
    }

    /// <summary>
    /// Builds the glyph geometry in sketch coordinates. <paramref name="origin"/> is the frame's bottom-left corner,
    /// <paramref name="xDir"/> the unit text direction; the frame is <paramref name="frameW"/> × <paramref name="frameH"/> mm.
    /// </summary>
    public static TextGeometry Build(SkText t, Vec2d origin, Vec2d xDir, double frameW, double frameH)
    {
        if (!(t.Height > 0) || double.IsInfinity(t.Height)) return new TextGeometry(Array.Empty<Loop2d>(), Array.Empty<IReadOnlyList<Vec2d>>(), t.IsStrokeFont, t.Font, "Text height must be positive.", 0, 0);
        var s = Shape(t);
        var yDir = xDir.Perp();
        double blockH = s.BlockHeight(t.Height);
        double firstBaseline = t.VAlign switch
        {
            SkTextVAlign.Top => frameH - t.Height,
            SkTextVAlign.Middle => frameH / 2 + blockH / 2 - t.Height,
            _ => (s.Lines.Count - 1) * s.Pitch,
        };
        var contours = new List<Loop2d>();
        var strokes = new List<IReadOnlyList<Vec2d>>();
        for (int li = 0; li < s.Lines.Count; li++)
        {
            var line = s.Lines[li];
            if (!line.HasInk) continue;
            double inkW = (line.InkMax - line.InkMin) * s.Scale;
            double x0 = t.HAlign switch
            {
                SkTextHAlign.Center => (frameW - inkW) / 2,
                SkTextHAlign.Right => frameW - inkW,
                _ => 0,
            } - line.InkMin * s.Scale;
            double baseY = firstBaseline - li * s.Pitch;
            foreach (var g in line.Glyphs)
            {
                double gx = x0 + g.PenX * s.Scale;
                double sc = s.Scale;
                Vec2d Map(double fx, double fy)
                {
                    var lx = gx + fx * sc; var ly = baseY + fy * sc;
                    return origin + xDir * lx + yDir * ly;
                }
                if (g.Outline != null) contours.AddRange(ConvertOutline(g.Outline, Map));
                else if (g.Stroke != null)
                    foreach (var st in g.Stroke.Strokes)
                        strokes.Add(st.Select(p => Map(p.X, p.Y)).ToList());
            }
        }
        return new TextGeometry(contours, strokes, s.IsStroke, s.FontName, s.Note, s.BlockWidth, blockH);
    }

    private static Shaped Shape(SkText t)
    {
        var s = new Shaped();
        var text = (t.Text ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Replace("\t", "    ");
        var lines = text.Split('\n');
        double extra = t.LetterSpacing / 100.0 * t.Height; // mm
        var missing = new SortedSet<char>();
        if (t.IsStrokeFont)
        {
            s.IsStroke = true;
            s.FontName = FontCatalog.HersheySimplex;
            s.CapHeight = HersheyFont.CapHeight;
            s.Scale = t.Height / HersheyFont.CapHeight;
            s.Pitch = HersheyFont.LineHeight * s.Scale * (t.LineSpacing / 100.0);
            var notes = new List<string>();
            if (t.Bold || t.Italic) notes.Add("Hershey Simplex has a single stroke weight and no italic.");
            foreach (var ln in lines)
            {
                var sl = new ShapedLine();
                double pen = 0;
                for (int i = 0; i < ln.Length; i++)
                {
                    int cp = char.IsSurrogatePair(ln, i) ? char.ConvertToUtf32(ln, i++) : ln[i];
                    if (!HersheyFont.Has(cp)) { missing.Add(cp <= 0xFFFF ? (char)cp : '?'); }
                    var g = HersheyFont.Get(cp);
                    if (g.Strokes.Count > 0)
                    {
                        sl.Glyphs.Add(new PlacedGlyph { Glyph = cp, PenX = pen, Stroke = g });
                        foreach (var st in g.Strokes)
                            foreach (var p in st) { sl.InkMin = Math.Min(sl.InkMin, pen + p.X); sl.InkMax = Math.Max(sl.InkMax, pen + p.X); }
                    }
                    pen += g.Advance + extra / s.Scale;
                }
                s.Lines.Add(sl);
            }
            if (missing.Count > 0) notes.Add($"Not in Hershey Simplex (shown as '?'): {Describe(missing)}.");
            s.Note = notes.Count > 0 ? string.Join(" ", notes) : null;
            return s;
        }

        var res = FontCatalog.Resolve(t.Font, t.Bold, t.Italic);
        var font = res.Font;
        if (font == null)
        {
            s.Note = res.Note ?? "No usable font.";
            s.Scale = 1; s.Pitch = t.Height * 1.2;
            foreach (var _ in lines) s.Lines.Add(new ShapedLine());
            return s;
        }
        s.FontName = res.Face != null ? $"{res.Face.Family} {res.Face.Style}" : $"{font.FamilyName} {font.SubfamilyName}";
        s.CapHeight = font.CapHeight > 0 ? font.CapHeight : font.UnitsPerEm * 0.7;
        s.Scale = t.Height / s.CapHeight;
        double natural = font.Ascender - font.Descender + font.LineGap;
        if (!(natural > 0)) natural = font.UnitsPerEm * 1.2;
        s.Pitch = natural * s.Scale * (t.LineSpacing / 100.0);
        foreach (var ln in lines)
        {
            var sl = new ShapedLine();
            double pen = 0;
            int prev = -1;
            for (int i = 0; i < ln.Length; i++)
            {
                int cp = char.IsSurrogatePair(ln, i) ? char.ConvertToUtf32(ln, i++) : ln[i];
                int gi = font.GetGlyphIndex(cp);
                if (gi == 0 && cp != ' ')
                {
                    missing.Add(cp <= 0xFFFF ? (char)cp : '?');
                    prev = -1;
                    pen += font.GetAdvanceWidth(font.GetGlyphIndex(' ')) + extra / s.Scale;
                    continue;
                }
                if (prev > 0) pen += font.GetKerning(prev, gi);
                var o = font.GetGlyphOutline(gi);
                if (!o.IsEmpty)
                {
                    sl.Glyphs.Add(new PlacedGlyph { Glyph = gi, PenX = pen, Outline = o });
                    sl.InkMin = Math.Min(sl.InkMin, pen + o.XMin);
                    sl.InkMax = Math.Max(sl.InkMax, pen + o.XMax);
                }
                pen += font.GetAdvanceWidth(gi) + extra / s.Scale;
                prev = gi;
            }
            s.Lines.Add(sl);
        }
        var n = new List<string>();
        if (res.Note != null) n.Add(res.Note);
        if (missing.Count > 0) n.Add($"Not in {font.FamilyName} (left blank): {Describe(missing)}.");
        s.Note = n.Count > 0 ? string.Join(" ", n) : null;
        return s;
    }

    private static string Describe(IEnumerable<char> chars) =>
        string.Join(" ", chars.Take(12).Select(c => char.IsControl(c) || char.IsWhiteSpace(c) ? $"U+{(int)c:X4}" : c.ToString()));

    // ------------------------------------------------------------------ outline conversion

    private readonly record struct QSeg(Vec2d P0, Vec2d C, Vec2d P1, bool IsLine);

    /// <summary>
    /// Converts a TrueType outline (font units) into closed sketch loops through <paramref name="map"/> (a similarity
    /// transform: control points map exactly).
    /// </summary>
    internal static List<Loop2d> ConvertOutline(GlyphOutline o, Func<double, double, Vec2d> map)
    {
        var loops = new List<Loop2d>();
        var cmds = o.Commands;
        double size = Math.Max(1, Math.Max(o.XMax - o.XMin, o.YMax - o.YMin));
        double eps = size * 1e-9;
        int i = 0;
        while (i < cmds.Count)
        {
            if (cmds[i].Verb != OutlineVerb.MoveTo) { i++; continue; }
            var start = new Vec2d(cmds[i].X, cmds[i].Y);
            var cur = start;
            var segs = new List<QSeg>();
            i++;
            while (i < cmds.Count && cmds[i].Verb != OutlineVerb.MoveTo)
            {
                var c = cmds[i++];
                if (c.Verb == OutlineVerb.Close) { if (Vec2d.Distance(cur, start) > eps) AddLine(segs, cur, start, eps); cur = start; break; }
                var p = new Vec2d(c.X, c.Y);
                if (c.Verb == OutlineVerb.LineTo) AddLine(segs, cur, p, eps);
                else if (c.Verb == OutlineVerb.QuadTo) AddQuad(segs, cur, new Vec2d(c.CX, c.CY), p, eps);
                cur = p;
            }
            if (Vec2d.Distance(cur, start) > eps) AddLine(segs, cur, start, eps);
            var loop = BuildLoop(segs, map);
            if (loop != null) loops.Add(loop);
        }
        return loops;
    }

    private static void AddLine(List<QSeg> segs, Vec2d a, Vec2d b, double eps)
    {
        if (Vec2d.Distance(a, b) <= eps) return;
        segs.Add(new QSeg(a, (a + b) * 0.5, b, true));
    }

    private static void AddQuad(List<QSeg> segs, Vec2d a, Vec2d c, Vec2d b, double eps)
    {
        double chord = Vec2d.Distance(a, b);
        if (chord <= eps && Vec2d.Distance(a, c) <= eps) return;
        // Control point on the chord between the ends: a straight segment.
        double cross = Vec2d.Cross(b - a, c - a);
        if (chord > eps && Math.Abs(cross) <= 1e-9 * chord * chord)
        {
            double tt = Vec2d.Dot(c - a, b - a) / (chord * chord);
            if (tt > 0 && tt < 1) { segs.Add(new QSeg(a, (a + b) * 0.5, b, true)); return; }
        }
        segs.Add(new QSeg(a, c, b, false));
    }

    private static Vec2d TangentIn(QSeg s) => s.IsLine ? s.P1 - s.P0 : s.P1 - s.C;
    private static Vec2d TangentOut(QSeg s) => s.IsLine ? s.P1 - s.P0 : s.C - s.P0;

    /// <summary>
    /// Junction k (end of seg k-1, start of seg k) is smooth when the tangents agree and the on-curve point lies on
    /// (or within <see cref="SmoothSnapUnits"/> of) the segment joining the neighbouring control points.
    /// </summary>
    private static bool Smooth(QSeg a, QSeg b)
    {
        var tin = TangentIn(a); var tout = TangentOut(b);
        double li = tin.Length, lo = tout.Length;
        if (li < 1e-9 || lo < 1e-9) return false;
        double cos = Vec2d.Dot(tin, tout) / (li * lo);
        if (cos < Math.Cos(SmoothAngleDegrees * Math.PI / 180)) return false;
        var c0 = a.C; var c1 = b.C; var p = a.P1;
        var d = c1 - c0; double len = d.Length;
        if (len < 1e-9) return false;
        double dev = Math.Abs(Vec2d.Cross(d, p - c0)) / len;
        if (dev > SmoothSnapUnits) return false;
        double tt = Vec2d.Dot(p - c0, d) / (len * len);
        return tt > 0.005 && tt < 0.995;
    }

    private static Loop2d? BuildLoop(List<QSeg> segs, Func<double, double, Vec2d> map)
    {
        int n = segs.Count;
        if (n < 2) return null;
        var corner = new bool[n]; // corner[k]: junction at the start of seg k
        int corners = 0;
        for (int k = 0; k < n; k++)
        {
            corner[k] = !Smooth(segs[(k - 1 + n) % n], segs[k]);
            if (corner[k]) corners++;
        }
        if (corners == 0) { corner[0] = true; corner[n / 2] = true; } // closed smooth contour: two open runs
        else if (corners == 1)
        {
            // One corner (teardrop): split the run in the middle so no curve is closed on itself.
            int c0 = Array.IndexOf(corner, true);
            corner[(c0 + n / 2) % n] = true;
        }
        int first = Array.IndexOf(corner, true);
        var curves = new List<Curve2d>();
        int k0 = first;
        do
        {
            var run = new List<QSeg>();
            int k = k0;
            do { run.Add(segs[k]); k = (k + 1) % n; } while (!corner[k]);
            AddRun(curves, run, map);
            k0 = k;
        } while (k0 != first);
        return new Loop2d(curves);
    }

    private static Vec2d M(Func<double, double, Vec2d> map, Vec2d p) => map(p.X, p.Y);

    /// <summary>Adds the curve(s) of one smooth run; runs whose knot intervals would span more than 1e6 are split.</summary>
    private static void AddRun(List<Curve2d> curves, List<QSeg> run, Func<double, double, Vec2d> map)
    {
        if (run.All(s => s.IsLine)) { curves.Add(new LineSeg2d(M(map, run[0].P0), M(map, run[^1].P1))); return; }
        if (run.Count == 1)
        {
            var s = run[0];
            curves.Add(new SplineSeg2d(new List<Vec2d> { M(map, s.P0), M(map, s.C), M(map, s.P1) }, 2, new List<double> { 0, 0, 0, 1, 1, 1 }));
            return;
        }
        // Span lengths h_j: the junction between spans j-1 and j is (h_j C_{j-1} + h_{j-1} C_j) / (h_{j-1} + h_j), i.e. it
        // lies at the fraction h_{j-1} / (h_{j-1} + h_j) of the way from C_{j-1} to C_j.
        var h = new double[run.Count];
        h[0] = 1;
        double hMin = 1, hMax = 1;
        for (int j = 1; j < run.Count; j++)
        {
            var c0 = run[j - 1].C; var c1 = run[j].C; var p = run[j - 1].P1;
            var d = c1 - c0;
            double tt = MathX.Clamp(Vec2d.Dot(p - c0, d) / d.LengthSquared, 0.005, 0.995);
            h[j] = h[j - 1] * (1 - tt) / tt;
            hMin = Math.Min(hMin, h[j]); hMax = Math.Max(hMax, h[j]);
            if (hMax / hMin > 1e6)
            {
                // Degenerate knot spacing: break the run here (an exact G1 junction between two splines).
                AddRun(curves, run.GetRange(0, j), map);
                AddRun(curves, run.GetRange(j, run.Count - j), map);
                return;
            }
        }
        double total = h.Sum();
        var knots = new List<double>(run.Count + 5) { 0, 0, 0 };
        double acc = 0;
        for (int j = 0; j < run.Count - 1; j++) { acc += h[j]; knots.Add(acc / total); }
        knots.Add(1); knots.Add(1); knots.Add(1);
        var cps = new List<Vec2d>(run.Count + 2) { M(map, run[0].P0) };
        foreach (var s in run) cps.Add(M(map, s.C));
        cps.Add(M(map, run[^1].P1));
        curves.Add(new SplineSeg2d(cps, 2, knots));
    }
}
