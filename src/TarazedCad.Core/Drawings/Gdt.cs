using System.Globalization;
using TarazedCad.Drafting;
using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace TarazedCad.Core.Drawings;

/// <summary>Where a dimension's parts are on the sheet (for feature control frames and datum symbols attached to it).</summary>
public sealed record DimAnchors(DimensionKind Kind, Box2d Label)
{
    /// <summary>Linear dimensions: ends of the dimension line (ordered along <see cref="E"/>) and its direction.</summary>
    public Vec2d LineA { get; init; }
    public Vec2d LineB { get; init; }
    public Vec2d E { get; init; } = new(1, 0);
    /// <summary>Leader dimensions (radius, diameter, hole callout): elbow and end of the horizontal shoulder.</summary>
    public Vec2d Elbow { get; init; }
    public Vec2d ShoulderEnd { get; init; }
    public bool IsLinear => Kind is DimensionKind.Horizontal or DimensionKind.Vertical or DimensionKind.Aligned;
    public bool IsLeader => Kind is DimensionKind.Radius or DimensionKind.Diameter or DimensionKind.HoleCallout;
}

/// <summary>Compartment layout of a feature control frame (sheet mm).</summary>
public sealed class FcfLayout
{
    public double H { get; init; }
    public double RowHeight => 2 * H;
    public int Rows { get; init; } = 1;
    public bool SharedSymbol { get; init; }
    public double SymbolWidth { get; init; }
    public double ToleranceWidth { get; init; }
    public List<double> DatumWidths { get; init; } = new();
    public double[] RowWidths { get; init; } = Array.Empty<double>();
    public double Width => RowWidths.Length == 0 ? 0 : RowWidths.Max();
    public double Height => Rows * RowHeight;
}

/// <summary>
/// Feature control frames and datum feature symbols drawn as vector geometry (ASME Y14.5-2018 proportions: compartments
/// 2h high, the symbol compartment square, symbols 1.5h, datum frame 2h square on a filled triangle). Everything is lines,
/// circles, arcs, fills and plain text on the DIM class, so the editor, PDF and DXF show the same frames.
/// </summary>
public static class GdtGraphics
{
    private abstract record Item(double Width);
    private sealed record TextItem(string Text, double Width) : Item(Width);
    private sealed record GlyphItem(char Glyph, double Width) : Item(Width);
    private sealed record DiameterItem(double Width) : Item(Width);

    private static double Gap(double h) => 0.3 * h;
    private static double Pad(double h) => 0.45 * h;
    private static double ModifierSize(double h) => 1.25 * h;

    /// <summary>A tolerance or zone height as written in a frame (drawing units, no needless trailing zeros).</summary>
    public static string Value(double v, DrawingSettings s) => DimFormat.Tol(v, s.Units == DrawingUnits.Inches ? 3 : 1, s);

    private static List<Item> ToleranceItems(bool dia, double tol, MaterialCondition mod, double proj, bool free, bool tangent, DrawingSettings s, double h)
    {
        var items = new List<Item>();
        if (dia) items.Add(new DiameterItem(0.95 * h));
        var t = Value(tol, s);
        items.Add(new TextItem(t, DraftFont.Width(t, h)));
        if (mod != MaterialCondition.None) items.Add(new GlyphItem(GdtGlyphs.Char(mod), ModifierSize(h)));
        if (proj > 0)
        {
            items.Add(new GlyphItem(GdtGlyphs.Projected, ModifierSize(h)));
            var ph = Value(proj, s);
            items.Add(new TextItem(ph, DraftFont.Width(ph, h)));
        }
        if (free) items.Add(new GlyphItem(GdtGlyphs.FreeState, ModifierSize(h)));
        if (tangent) items.Add(new GlyphItem(GdtGlyphs.TangentPlane, ModifierSize(h)));
        return items;
    }

    private static List<Item> DatumItems(string letter, MaterialCondition mod, double h)
    {
        var items = new List<Item> { new TextItem(letter, DraftFont.Width(letter, h)) };
        if (mod != MaterialCondition.None) items.Add(new GlyphItem(GdtGlyphs.Char(mod), ModifierSize(h)));
        return items;
    }

    private static double Width(List<Item> items, double h) => items.Sum(i => i.Width) + Gap(h) * Math.Max(0, items.Count - 1);

    private static (List<Item> Tol, List<List<Item>> Datums) Row(DrawingFeatureControl f, int row, DrawingSettings s, double h)
    {
        var tol = row == 1
            ? ToleranceItems(f.Diameter, f.Tolerance, f.Modifier, f.ProjectedHeight, f.FreeState, f.TangentPlane, s, h)
            : ToleranceItems(f.Diameter2, f.Tolerance2, f.Modifier2, 0, false, false, s, h);
        var datums = f.DatumsOf(row).Select(d => DatumItems(d.Letter, d.Modifier, h)).ToList();
        return (tol, datums);
    }

    public static FcfLayout Measure(DrawingFeatureControl f, DrawingSettings s, double h)
    {
        int rows = f.Rows == FcfRows.Single ? 1 : 2;
        var r = Enumerable.Range(1, rows).Select(i => Row(f, i, s, h)).ToList();
        // Compartments: the square symbol cell (2h), the tolerance cell and one cell per datum
        // column; a column is as wide as the wider of the two rows' contents, and at least 2h.
        double sym = 2 * h;
        double tol = Math.Max(2 * h, r.Max(x => Width(x.Tol, h)) + 2 * Pad(h));
        int cols = r.Max(x => x.Datums.Count);
        var dw = new List<double>();
        for (int c = 0; c < cols; c++)
            dw.Add(Math.Max(2 * h, r.Where(x => x.Datums.Count > c).Max(x => Width(x.Datums[c], h)) + 2 * Pad(h)));
        var widths = r.Select(x => sym + tol + dw.Take(x.Datums.Count).Sum()).ToArray();
        return new FcfLayout { H = h, Rows = rows, SharedSymbol = f.Rows == FcfRows.Composite, SymbolWidth = sym, ToleranceWidth = tol, DatumWidths = dw, RowWidths = widths };
    }

    /// <summary>Draws the frame with its upper left corner at <paramref name="tl"/>; returns the extent of everything drawn.</summary>
    public static Box2d DrawFrame(SheetGraphics g, DrawingFeatureControl f, DrawingSettings s, Vec2d tl, double h, string tag)
    {
        var L = Measure(f, s, h);
        double rh = L.RowHeight;
        int before = g.Items.Count;
        void Line(double x0, double y0, double x1, double y1) => g.Line(new Vec2d(tl.X + x0, tl.Y + y0), new Vec2d(tl.X + x1, tl.Y + y1), LineClass.Dimension, tag);
        // Outline and dividers.
        Line(0, 0, L.RowWidths[0], 0);
        Line(0, 0, 0, -L.Height);
        for (int r = 0; r < L.Rows; r++)
        {
            double top = -r * rh, bottom = top - rh, w = L.RowWidths[r];
            Line(w, top, w, bottom);
            // The line under a row spans this row and the next one's width (the bottom line of the last row).
            double under = r + 1 < L.Rows ? Math.Max(w, L.RowWidths[r + 1]) : w;
            double start = r + 1 < L.Rows && L.SharedSymbol ? L.SymbolWidth : 0;
            Line(start, bottom, under, bottom);
            // Compartment dividers of this row: after the symbol and in front of each datum compartment.
            double x = L.SymbolWidth;
            Line(x, top, x, bottom);
            x += L.ToleranceWidth;
            var (tol, datums) = Row(f, r + 1, s, h);
            for (int c = 0; c < datums.Count; c++) { Line(x, top, x, bottom); x += L.DatumWidths[c]; }
            // Contents.
            double cy = top - rh / 2;
            bool symbolHere = !(L.SharedSymbol && r > 0);
            if (symbolHere)
            {
                var ch = GdtGlyphs.Char(r == 1 && f.Rows == FcfRows.TwoSegment ? f.Characteristic2 : f.Characteristic);
                double symCy = L.SharedSymbol ? -L.Height / 2 : cy;
                Emit(g, GdtGlyphs.Shapes(ch, 1.5 * h), new Vec2d(tl.X + L.SymbolWidth / 2, tl.Y + symCy), tag);
            }
            Place(g, tol, new Vec2d(tl.X + L.SymbolWidth + L.ToleranceWidth / 2, tl.Y + cy), h, tag);
            x = L.SymbolWidth + L.ToleranceWidth;
            for (int c = 0; c < datums.Count; c++)
            {
                Place(g, datums[c], new Vec2d(tl.X + x + L.DatumWidths[c] / 2, tl.Y + cy), h, tag);
                x += L.DatumWidths[c];
            }
        }
        if (!string.IsNullOrWhiteSpace(f.Above)) g.Text(new Vec2d(tl.X, tl.Y + 0.6 * h), f.Above.Trim(), h, TextH.Left, TextV.Bottom, 0, tag, LineClass.Dimension);
        if (!string.IsNullOrWhiteSpace(f.Below)) g.Text(new Vec2d(tl.X, tl.Y - L.Height - 0.6 * h), f.Below.Trim(), h, TextH.Left, TextV.Top, 0, tag, LineClass.Dimension);
        var b = Box2d.Empty;
        for (int i = before; i < g.Items.Count; i++) b.Add(SheetGraphics.ItemBounds(g.Items[i]));
        return b;
    }

    /// <summary>Lays a row of items out centred on <paramref name="c"/> (cap height h, vertically centred).</summary>
    private static void Place(SheetGraphics g, List<Item> items, Vec2d c, double h, string tag)
    {
        double x = c.X - Width(items, h) / 2;
        foreach (var it in items)
        {
            var mid = new Vec2d(x + it.Width / 2, c.Y);
            switch (it)
            {
                case TextItem t: g.Text(new Vec2d(x, c.Y), t.Text, h, TextH.Left, TextV.Middle, 0, tag, LineClass.Dimension); break;
                case GlyphItem gl: Emit(g, GdtGlyphs.Shapes(gl.Glyph, ModifierSize(h)), mid, tag); break;
                case DiameterItem: Emit(g, GdtGlyphs.Diameter(h), mid, tag); break;
            }
            x += it.Width + Gap(h);
        }
    }

    /// <summary>Glyph shapes as exact sheet curves and fills on the DIM class.</summary>
    public static void Emit(SheetGraphics g, IEnumerable<GlyphShape> shapes, Vec2d at, string tag)
    {
        foreach (var sh in shapes)
            switch (sh)
            {
                case GlyphPolyline p:
                    {
                        var pts = p.Points.Select(q => q + at).ToList();
                        if (pts.Count == 2 && !p.Closed) g.Line(pts[0], pts[1], LineClass.Dimension, tag);
                        else if (pts.Count >= 2) g.Curve(new PolylineSeg2d(pts, p.Closed), LineClass.Dimension, tag);
                        break;
                    }
                case GlyphCircle c: g.Curve(new CircleSeg2d(at + c.Center, c.Radius), LineClass.Dimension, tag); break;
                case GlyphArc a: g.Curve(new ArcSeg2d(at + a.Center, a.Radius, a.Start, a.Sweep), LineClass.Dimension, tag); break;
                case GlyphFill f: g.Fill(f.Polygon.Select(q => q + at).ToList(), LineClass.Dimension, tag); break;
            }
    }

    /// <summary>Datum feature symbol: letter box centred at <paramref name="box"/>, leader to the triangle whose base is centred at <paramref name="foot"/>.</summary>
    public static Box2d DrawDatum(SheetGraphics g, string letter, Vec2d box, Vec2d foot, Vec2d along, double h, string tag)
    {
        int before = g.Items.Count;
        double half = h;
        var dir = box - foot;
        dir = dir.Length > 1e-9 ? dir.Normalized() : new Vec2d(0, 1);
        along = along.Length > 1e-9 ? along.Normalized() : dir.Perp();
        double th = 1.2 * h, tw = 0.7 * h;
        var apex = foot + dir * th;
        g.Fill(new List<Vec2d> { foot + along * tw, apex, foot - along * tw }, LineClass.Dimension, tag);
        // Leader from the apex to where the line toward the box centre enters the box.
        double tExit = half / Math.Max(Math.Abs(dir.X), Math.Abs(dir.Y));
        var entry = box - dir * tExit;
        if (Vec2d.Dot(entry - apex, dir) > 1e-6) g.Line(apex, entry, LineClass.Dimension, tag);
        g.Rect(box - new Vec2d(half, half), box + new Vec2d(half, half), LineClass.Dimension, tag);
        g.Text(box, letter, h, TextH.Center, TextV.Middle, 0, tag, LineClass.Dimension);
        var b = Box2d.Empty;
        for (int i = before; i < g.Items.Count; i++) b.Add(SheetGraphics.ItemBounds(g.Items[i]));
        return b;
    }

    /// <summary>The datum letter box size (mm, square) for text height h.</summary>
    public static double DatumBox(double h) => 2 * h;

    /// <summary>
    /// Text of a frame for reports and tests: "⌖ | Ø0.1 Ⓜ | A | B | C"; with <paramref name="plain"/> the symbols are
    /// spelled out ("Position | Ø0.1 MMC | A | B | C") for fonts that lack them.
    /// </summary>
    public static string Describe(DrawingFeatureControl f, DrawingSettings s, bool plain = false)
    {
        string M(MaterialCondition m) => plain ? m.ToString() : GdtGlyphs.Char(m).ToString();
        string RowText(int row)
        {
            var c = row == 2 && f.Rows == FcfRows.TwoSegment ? f.Characteristic2 : f.Characteristic;
            var parts = new List<string>();
            var tol = (row == 1 ? f.Diameter : f.Diameter2) ? "Ø" : "";
            tol += Value(row == 1 ? f.Tolerance : f.Tolerance2, s);
            var m = row == 1 ? f.Modifier : f.Modifier2;
            if (m != MaterialCondition.None) tol += " " + M(m);
            if (row == 1 && f.ProjectedHeight > 0) tol += " " + (plain ? "PROJ" : GdtGlyphs.Projected.ToString()) + " " + Value(f.ProjectedHeight, s);
            if (row == 1 && f.FreeState) tol += " " + (plain ? "FREE" : GdtGlyphs.FreeState.ToString());
            if (row == 1 && f.TangentPlane) tol += " " + (plain ? "TAN" : GdtGlyphs.TangentPlane.ToString());
            parts.Add(plain ? GdtGlyphs.Name(c) : GdtGlyphs.Char(c).ToString()); parts.Add(tol);
            foreach (var (l, dm) in f.DatumsOf(row)) parts.Add(dm == MaterialCondition.None ? l : $"{l} {M(dm)}");
            return string.Join(" | ", parts);
        }
        return f.Rows == FcfRows.Single ? RowText(1) : RowText(1) + " / " + RowText(2);
    }

    /// <summary>Parses "A, B(M), C(L)" / "A B Ⓜ C" style datum lists into letters and modifiers.</summary>
    public static List<(string Letter, MaterialCondition Modifier)> ParseDatums(string text)
    {
        var r = new List<(string, MaterialCondition)>();
        if (string.IsNullOrWhiteSpace(text)) return r;
        foreach (var raw in text.Split(new[] { ',', '|', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var t = raw.Replace("(", " ").Replace(")", " ").Replace("Ⓜ", " M ").Replace("Ⓛ", " L ").Trim();
            var bits = t.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (bits.Length == 0) continue;
            var mod = MaterialCondition.None;
            if (bits.Length > 1) mod = ParseModifier(bits[^1]);
            r.Add((bits[0].ToUpperInvariant(), mod));
        }
        return r;
    }

    public static MaterialCondition ParseModifier(string s) => s.Trim().ToUpperInvariant() switch
    {
        "M" or "MMC" or "Ⓜ" => MaterialCondition.MMC,
        "L" or "LMC" or "Ⓛ" => MaterialCondition.LMC,
        "" or "RFS" or "NONE" or "S" => MaterialCondition.None,
        var x => throw new ArgumentException($"Unknown material condition '{x}' (use MMC, LMC or none)."),
    };

    /// <summary>Characteristic from a name ("position", "true position", "profile of a surface", "perp") or its symbol.</summary>
    public static GdtCharacteristic ParseCharacteristic(string s)
    {
        var t = s.Trim();
        foreach (GdtCharacteristic c in Enum.GetValues<GdtCharacteristic>())
            if (t.Length == 1 && t[0] == GdtGlyphs.Char(c)) return c;
        var k = t.ToLowerInvariant().Replace(" ", "").Replace("_", "").Replace("-", "");
        return k switch
        {
            "straightness" or "straight" => GdtCharacteristic.Straightness,
            "flatness" or "flat" => GdtCharacteristic.Flatness,
            "circularity" or "roundness" or "circular" => GdtCharacteristic.Circularity,
            "cylindricity" or "cyl" => GdtCharacteristic.Cylindricity,
            "profileofaline" or "profileline" or "lineprofile" => GdtCharacteristic.ProfileOfALine,
            "profileofasurface" or "profilesurface" or "surfaceprofile" or "profile" => GdtCharacteristic.ProfileOfASurface,
            "angularity" or "angle" => GdtCharacteristic.Angularity,
            "perpendicularity" or "perp" or "squareness" => GdtCharacteristic.Perpendicularity,
            "parallelism" or "parallel" => GdtCharacteristic.Parallelism,
            "position" or "trueposition" or "pos" => GdtCharacteristic.Position,
            "concentricity" => GdtCharacteristic.Concentricity,
            "symmetry" => GdtCharacteristic.Symmetry,
            "circularrunout" or "runout" => GdtCharacteristic.CircularRunout,
            "totalrunout" => GdtCharacteristic.TotalRunout,
            _ => Enum.TryParse<GdtCharacteristic>(t, true, out var e) ? e : throw new ArgumentException($"Unknown geometric characteristic '{s}'."),
        };
    }
}

/// <summary>Where feature control frames and datum symbols go: their attachment point (the base of their offset) and leader geometry.</summary>
public static class GdtPlacement
{
    /// <summary>Gap between a dimension's text and a frame placed under it (mm).</summary>
    public const double UnderGap = 1.2;

    /// <summary>Point on a view reference: along a straight edge at t, a vertex or point; circles give their centre. False when lost.</summary>
    public static bool TargetPoint(PlacedView pv, DimRef r, double t, out Vec2d sheet, out (Vec2d A, Vec2d B)? line, out (Vec2d C, double R)? circle)
    {
        line = null; circle = null;
        if (r.Kind is DimRefKind.Edge or DimRefKind.Silhouette)
        {
            bool ok = RefResolver.TryLine(pv, r, out var a, out var b);
            var sa = pv.ToSheet(a); var sb = pv.ToSheet(b);
            line = (sa, sb);
            sheet = Vec2d.Lerp(sa, sb, t);
            return ok;
        }
        if (r.Kind == DimRefKind.Center && RefResolver.TryCircle(pv, r, out var ci))
        {
            var c = pv.ToSheet(ci.Center);
            circle = (c, ci.Radius * pv.Scale);
            sheet = c;
            return true;
        }
        bool found = RefResolver.TryPoint(pv, r, out var q);
        sheet = pv.ToSheet(q);
        return found;
    }

    /// <summary>
    /// Upper left corner of a frame, its attachment base and the leader (start, elbow, arrow tip) when attached to view
    /// geometry. <paramref name="dangling"/> reports a lost reference.
    /// </summary>
    public static Vec2d Frame(DrawingFeatureControl f, FcfLayout L, Dictionary<string, PlacedView> placed, IReadOnlyDictionary<string, DimAnchors> dims,
        out Vec2d basePoint, out (Vec2d Start, Vec2d Elbow, Vec2d Tip)? leader, out bool dangling)
    {
        leader = null; dangling = false; basePoint = Vec2d.Zero;
        if (f.DimensionId != null)
        {
            if (!dims.TryGetValue(f.DimensionId, out var da)) { dangling = true; return f.Offset; }
            var lb = da.Label;
            if (lb.IsEmpty) basePoint = new Vec2d(da.ShoulderEnd.X, da.ShoulderEnd.Y - UnderGap);
            else if (da.IsLeader)
            {
                // Aligned with the callout text on the side away from the leader, so the frame never crosses it.
                bool textLeft = da.ShoulderEnd.X < da.Elbow.X;
                basePoint = new Vec2d(textLeft ? lb.Max.X - L.Width : lb.Min.X, lb.Min.Y - UnderGap);
            }
            else basePoint = new Vec2d(lb.Center.X - L.Width / 2, lb.Min.Y - UnderGap);
            return basePoint + f.Offset;
        }
        if (f.ViewId != null && f.Target != null && placed.TryGetValue(f.ViewId, out var pv) && pv.Geometry != null)
        {
            dangling = !TargetPoint(pv, f.Target, f.TargetT, out var tp, out _, out var circle);
            basePoint = tp;
            var tl = tp + f.Offset;
            double cx = tl.X + L.RowWidths[0] / 2, my = tl.Y - L.RowHeight / 2;
            var tip = tp;
            bool left = tp.X < cx;
            var start = new Vec2d(left ? tl.X : tl.X + L.RowWidths[0], my);
            var elbow = start + new Vec2d(left ? -2.5 : 2.5, 0);
            if (circle is { } c)
            {
                var d = elbow - c.C;
                tip = d.Length > 1e-9 ? c.C + d.Normalized() * c.R : c.C;
            }
            leader = (start, elbow, tip);
            return tl;
        }
        if (f.ViewId != null && f.Target != null) dangling = true;
        return f.Offset;
    }

    /// <summary>Datum symbol: box centre, triangle foot and base direction, attachment base, optional extension line.</summary>
    public static (Vec2d Box, Vec2d Foot, Vec2d Along) Datum(DrawingDatum dt, double h, Dictionary<string, PlacedView> placed, IReadOnlyDictionary<string, DimAnchors> dims,
        out Vec2d basePoint, out (Vec2d A, Vec2d B)? extension, out bool dangling)
    {
        extension = null; dangling = false;
        double reach = 1.2 * h + 1.5 + h; // triangle + shortest leader + half the box
        if (dt.DimensionId != null)
        {
            if (!dims.TryGetValue(dt.DimensionId, out var da)) { dangling = true; basePoint = Vec2d.Zero; return Free(dt.Offset); }
            if (da.IsLinear)
            {
                double side = Vec2d.Dot(dt.Offset, da.E) >= 0 ? 1 : -1;
                var foot = side > 0 ? da.LineB : da.LineA;
                basePoint = foot;
                double dist = Math.Max(Math.Abs(Vec2d.Dot(dt.Offset, da.E)), reach);
                return (foot + da.E * (side * dist), foot, da.E.Perp());
            }
            if (da.IsLeader)
            {
                var foot = (da.Elbow + da.ShoulderEnd) * 0.5;
                basePoint = foot;
                double side = dt.Offset.Y > 0 ? 1 : -1;
                double dist = Math.Max(Math.Abs(dt.Offset.Y), reach);
                return (foot + new Vec2d(0, side * dist), foot, new Vec2d(1, 0));
            }
            // Other dimensions: under the text.
            basePoint = new Vec2d(da.Label.Center.X, da.Label.Min.Y);
            var b0 = basePoint + new Vec2d(0, -reach);
            return (b0 + dt.Offset, basePoint, new Vec2d(1, 0));
        }
        if (dt.ViewId != null && dt.Target != null && placed.TryGetValue(dt.ViewId, out var pv) && pv.Geometry != null)
        {
            dangling = !GdtPlacement.TargetPoint(pv, dt.Target, dt.TargetT, out var tp, out var line, out var circle);
            basePoint = tp;
            var box = tp + dt.Offset;
            if (line is { } ln && Vec2d.Distance(ln.A, ln.B) > 1e-9)
            {
                var u = (ln.B - ln.A).Normalized();
                double t = Vec2d.Dot(box - ln.A, u), len = Vec2d.Distance(ln.A, ln.B);
                var foot = ln.A + u * t;
                // Beyond the edge: the triangle sits on an extension line of the surface.
                if (t < -0.5) extension = (ln.A - u * 1.5, foot - u * 2);
                else if (t > len + 0.5) extension = (ln.B + u * 1.5, foot + u * 2);
                return (box, foot, u);
            }
            if (circle is { } c)
            {
                var d = box - c.C;
                var foot = d.Length > 1e-9 ? c.C + d.Normalized() * c.R : c.C;
                return (box, foot, d.Length > 1e-9 ? d.Normalized().Perp() : new Vec2d(1, 0));
            }
            var dd = box - tp;
            return (box, tp, dd.Length > 1e-9 ? dd.Normalized().Perp() : new Vec2d(1, 0));
        }
        if (dt.ViewId != null && dt.Target != null) dangling = true;
        basePoint = Vec2d.Zero;
        return Free(dt.Offset);

        (Vec2d, Vec2d, Vec2d) Free(Vec2d at) => (at, at - new Vec2d(0, reach), new Vec2d(1, 0));
    }

    public static string Format(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
}
