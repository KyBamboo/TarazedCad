using System.Globalization;
using TarazedCad.Drafting;
using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace TarazedCad.Core.Drawings;

/// <summary>Number formatting of dimension values in the drawing's units.</summary>
public static class DimFormat
{
    public static int Decimals(DrawingSettings s, int precision) => precision >= 0 ? precision : s.Precision;

    public static string Number(double v, int decimals, bool trailingZeros, bool inch)
    {
        // Values that round to zero print as 0, never -0.
        if (Math.Abs(v) < 0.5 * Math.Pow(10, -decimals)) v = 0;
        var s = v.ToString(trailingZeros ? "F" + decimals.ToString(CultureInfo.InvariantCulture) : "0." + new string('#', Math.Max(decimals, 0)), CultureInfo.InvariantCulture);
        if (s.EndsWith('.')) s = s.TrimEnd('.');
        // ASME inch style: no leading zero (.250); metric keeps it (0.5).
        if (inch && s.StartsWith("0.", StringComparison.Ordinal)) s = s[1..];
        if (inch && s.StartsWith("-0.", StringComparison.Ordinal)) s = "-" + s[2..];
        return s;
    }

    /// <summary>A length in mm, shown in the drawing's units.</summary>
    public static string Length(double mm, DrawingSettings s, int precision = -1)
    {
        bool inch = s.Units == DrawingUnits.Inches;
        return Number(inch ? mm / 25.4 : mm, Decimals(s, precision), s.TrailingZeros, inch);
    }

    /// <summary>A tolerance value (already in drawing units) with as many decimals as it needs and at least the dimension's.</summary>
    public static string Tol(double v, int decimals, DrawingSettings s)
    {
        int need = decimals;
        while (need < 6 && Math.Abs(Math.Round(v, need) - v) > 1e-9) need++;
        return Number(v, need, true, s.Units == DrawingUnits.Inches);
    }

    public static string Angle(double rad, DrawingSettings s, int precision = -1)
    {
        int dec = precision >= 0 ? precision : 0;
        var deg = MathX.Deg(rad);
        // Default precision: whole degrees, or one decimal place when the angle is not whole.
        if (Math.Abs(deg - Math.Round(deg)) > 1e-6 && precision < 0) dec = 1;
        return Number(deg, dec, false, false) + "°";
    }
}

/// <summary>A dimension or callout text block: stacked tolerances, boxes for basic dimensions, several lines.</summary>
public sealed class DimLabel
{
    public readonly List<(string Text, double X, double Y, double H)> Parts = new();
    public double Width, Height;
    public bool Box;

    /// <summary>Label of a measured value with its tolerance (value already formatted, tolerances in drawing units).</summary>
    public static DimLabel Value(string prefix, string main, string suffix, ToleranceKind tol, double nominal, double upper, double lower, int decimals, DrawingSettings s, double h)
    {
        var l = new DimLabel();
        double small = h * 0.72;
        bool inch = s.Units == DrawingUnits.Inches;
        string Fmt(double v) => DimFormat.Number(v, decimals, s.TrailingZeros, inch);
        switch (tol)
        {
            case ToleranceKind.Symmetric:
                l.Line(prefix + main + " ±" + DimFormat.Tol(upper, decimals, s) + suffix, h);
                break;
            case ToleranceKind.Deviation:
                {
                    // Nominal at full height, deviations stacked to its right (upper over lower).
                    var head = prefix + main;
                    double w = DraftFont.Width(head, h) + h * 0.25;
                    var up = (upper >= 0 ? "+" : "") + DimFormat.Tol(upper, decimals, s);
                    var lo = (lower > 0 ? "-" : lower < 0 ? "+" : " ") + DimFormat.Tol(Math.Abs(lower), decimals, s);
                    double tw = Math.Max(DraftFont.Width(up, small), DraftFont.Width(lo, small));
                    l.Parts.Add((head, 0, -h / 2, h));
                    l.Parts.Add((up, w, h * 0.06, small));
                    l.Parts.Add((lo, w, -h * 0.06 - small, small));
                    if (suffix.Length > 0) l.Parts.Add((suffix, w + tw + h * 0.25, -h / 2, h));
                    l.Width = w + tw + (suffix.Length > 0 ? DraftFont.Width(suffix, h) + h * 0.25 : 0);
                    l.Height = 2 * (small + h * 0.06);
                    l.Center();
                    break;
                }
            case ToleranceKind.Limits:
                {
                    var hi = prefix + Fmt(nominal + upper) + suffix; var lo = prefix + Fmt(nominal - lower) + suffix;
                    double w = Math.Max(DraftFont.Width(hi, h), DraftFont.Width(lo, h));
                    l.Parts.Add((hi, (w - DraftFont.Width(hi, h)) / 2, h * 0.15, h));
                    l.Parts.Add((lo, (w - DraftFont.Width(lo, h)) / 2, -h * 1.15, h));
                    l.Width = w; l.Height = h * 2.3;
                    l.Center();
                    break;
                }
            case ToleranceKind.Basic:
                l.Line(prefix + main + suffix, h); l.Box = true;
                break;
            case ToleranceKind.Reference:
                l.Line("(" + prefix + main + suffix + ")", h);
                break;
            default:
                l.Line(prefix + main + suffix, h);
                break;
        }
        return l;
    }

    /// <summary>Multi-line text (hole callouts, notes): lines stacked downward, left-aligned.</summary>
    public static DimLabel Lines(IReadOnlyList<string> lines, double h)
    {
        var l = new DimLabel();
        double pitch = h * 1.6;
        for (int i = 0; i < lines.Count; i++) l.Parts.Add((lines[i], 0, -i * pitch, h));
        l.Width = lines.Count == 0 ? 0 : lines.Max(x => DraftFont.Width(x, h));
        l.Height = h;
        // Anchor: middle of the first line; following lines hang below it.
        for (int i = 0; i < l.Parts.Count; i++) { var p = l.Parts[i]; l.Parts[i] = (p.Text, p.X, p.Y - h / 2, p.H); }
        l.Center();
        return l;
    }

    private void Line(string text, double h)
    {
        Parts.Add((text, 0, -h / 2, h));
        Width = DraftFont.Width(text, h);
        Height = h;
        Center();
    }

    /// <summary>Shifts parts horizontally so the block is centred on x = 0 (baselines are relative to the middle).</summary>
    private void Center()
    {
        for (int i = 0; i < Parts.Count; i++) { var p = Parts[i]; Parts[i] = (p.Text, p.X - Width / 2, p.Y, p.H); }
    }

    /// <summary>Emits the label with its centre (or, for left/right, its left/right edge's middle) at <paramref name="at"/>.</summary>
    public void Emit(SheetGraphics g, Vec2d at, string tag, TextH align = TextH.Center, double rotation = 0)
    {
        double dx = align switch { TextH.Left => Width / 2, TextH.Right => -Width / 2, _ => 0 };
        foreach (var (t, x, y, h) in Parts)
        {
            var p = at + new Vec2d(x + dx, y).Rotate(rotation);
            g.Text(p, t, h, TextH.Left, TextV.Baseline, rotation, tag, LineClass.Dimension);
        }
        if (Box)
        {
            double pad = Parts.Count > 0 ? Parts[0].H * 0.35 : 1;
            var c = at + new Vec2d(dx, 0);
            var min = new Vec2d(-Width / 2 - pad, -Height / 2 - pad); var max = new Vec2d(Width / 2 + pad, Height / 2 + pad);
            var corners = new[] { min, new Vec2d(max.X, min.Y), max, new Vec2d(min.X, max.Y) }.Select(q => c + q.Rotate(rotation)).ToArray();
            for (int i = 0; i < 4; i++) g.Line(corners[i], corners[(i + 1) % 4], LineClass.Dimension, tag);
        }
    }
}

/// <summary>ASME-style (unidirectional) dimension graphics.</summary>
public static class DimGraphics
{
    public const double Gap = 1.5, Extension = 2.0, TextGap = 1.0;

    /// <summary>
    /// Linear dimension between sheet points p1, p2 measured along unit <paramref name="e"/>; the dimension line sits
    /// <paramref name="offset"/> from their midpoint along e's left normal.
    /// </summary>
    public static void Linear(SheetGraphics g, Vec2d p1, Vec2d p2, Vec2d e, double offset, double textShift, DimLabel label, double arrow, string tag)
    {
        var n = e.Perp();
        double L = Vec2d.Dot((p1 + p2) * 0.5, n) + offset;
        var d1 = p1 + n * (L - Vec2d.Dot(p1, n)); var d2 = p2 + n * (L - Vec2d.Dot(p2, n));
        // L: position of the dimension line along n; d1, d2 are the measured points projected onto it.
        // Extension lines start a 1.5 mm gap off the feature and run 2 mm past the dimension line.
        foreach (var p in new[] { p1, p2 })
        {
            double dist = L - Vec2d.Dot(p, n);
            if (Math.Abs(dist) <= Gap) continue;
            double s = Math.Sign(dist);
            g.Line(p + n * (s * Gap), p + n * (dist + s * Extension), LineClass.Dimension, tag);
        }
        if (Vec2d.Dot(d2 - d1, e) < 0) (d1, d2) = (d2, d1);
        double dist12 = Vec2d.Distance(d1, d2);
        double along = Math.Abs(label.Width * e.X) + Math.Abs(label.Height * e.Y) + 2 * TextGap;
        var mid = (d1 + d2) * 0.5;
        var m = mid + e * textShift;
        // Text and arrows stay between the extension lines when they fit; otherwise
        // the arrows point in from outside and the text moves beside the second arrow.
        bool textInside = Math.Abs(textShift) + along / 2 <= dist12 / 2;
        bool arrowsInside = dist12 >= (textInside ? along : 0) + 2 * arrow + 1;
        if (!textInside && Math.Abs(textShift) < 1e-9)
        {
            // Too narrow for the text: put it beside the second arrow.
            m = d2 + e * (arrow + 2 + along / 2);
        }
        double ms = Vec2d.Dot(m - d1, e);
        // Dimension line, broken around the text where it crosses it.
        var segments = new List<(double A, double B)>();
        double lo = Math.Min(0, ms - along / 2), hi = Math.Max(dist12, ms + along / 2);
        if (!arrowsInside) { lo = Math.Min(lo, -arrow - 3); hi = Math.Max(hi, dist12 + arrow + 3); }
        double t0 = ms - along / 2, t1 = ms + along / 2;
        if (t0 > lo) segments.Add((lo, Math.Min(t0, hi)));
        if (t1 < hi) segments.Add((Math.Max(t1, lo), hi));
        foreach (var (a, b) in segments) if (b - a > 1e-6) g.Line(d1 + e * a, d1 + e * b, LineClass.Dimension, tag);
        if (arrowsInside) { g.Arrow(d1, -e, arrow, tag); g.Arrow(d2, e, arrow, tag); }
        else { g.Arrow(d1, e, arrow, tag); g.Arrow(d2, -e, arrow, tag); }
        label.Emit(g, m, tag);
    }

    /// <summary>Radius/diameter/callout leader: arrow on the circle pointing at the centre, elbow, shoulder, text.</summary>
    public static void Radial(SheetGraphics g, Vec2d center, double radius, double angle, double length, DimLabel label, double arrow, string tag, bool multiline = false, double shoulderLength = 3)
    {
        var u = Vec2d.FromAngle(angle);
        var tip = center + u * radius;
        var elbow = center + u * (radius + Math.Max(length, arrow + 1));
        double side = Math.Abs(u.X) < 0.05 ? 1 : Math.Sign(u.X);
        var shoulder = elbow + new Vec2d(side * shoulderLength, 0);
        g.Line(tip, elbow, LineClass.Dimension, tag);
        g.Line(elbow, shoulder, LineClass.Dimension, tag);
        g.Arrow(tip, -u, arrow, tag);
        label.Emit(g, shoulder + new Vec2d(side * TextGap, 0), tag, side > 0 ? TextH.Left : TextH.Right);
    }

    /// <summary>Angle between two lines (sheet coordinates) as an arc of <paramref name="radius"/> about their intersection.</summary>
    public static bool Angle(SheetGraphics g, (Vec2d A, Vec2d B) l1, (Vec2d A, Vec2d B) l2, double radius, DimLabel label, double arrow, string tag, out double value)
    {
        value = 0;
        var d1 = (l1.B - l1.A).Normalized(); var d2 = (l2.B - l2.A).Normalized();
        double cr = Vec2d.Cross(d1, d2);
        if (Math.Abs(cr) < 1e-9) return false;
        // The vertex is where the two lines meet; each arm points from it toward its edge's midpoint.
        double t = Vec2d.Cross(l2.A - l1.A, d2) / cr;
        var v = l1.A + d1 * t;
        Vec2d Away((Vec2d A, Vec2d B) l, Vec2d d)
        {
            var mid = (l.A + l.B) * 0.5;
            var w = mid - v;
            return w.Length > 1e-9 ? w.Normalized() : d;
        }
        var u1 = Away(l1, d1); var u2 = Away(l2, d2);
        double a1 = u1.Angle, sweep = MathX.WrapAngleSigned(u2.Angle - a1);
        value = Math.Abs(sweep);
        radius = Math.Max(radius, arrow * 3);
        g.Curve(new ArcSeg2d(v, radius, a1, sweep), LineClass.Dimension, tag);
        var e1 = v + u1 * radius; var e2 = v + u2 * radius;
        double s = Math.Sign(sweep);
        g.Arrow(e1, -Vec2d.FromAngle(a1).Perp() * s, arrow, tag);
        g.Arrow(e2, Vec2d.FromAngle(a1 + sweep).Perp() * s, arrow, tag);
        // Extension lines where the arc lies beyond the edges.
        foreach (var (l, u, e) in new[] { (l1, u1, e1), (l2, u2, e2) })
        {
            double far = Math.Max(Vec2d.Dot(l.A - v, u), Vec2d.Dot(l.B - v, u));
            if (radius > far + Gap) g.Line(v + u * (far + Gap), v + u * (radius + Extension), LineClass.Dimension, tag);
        }
        var bis = Vec2d.FromAngle(a1 + sweep / 2);
        label.Emit(g, v + bis * (radius + label.Height * 0.5 + TextGap + Math.Abs(bis.X) * label.Width * 0.5), tag);
        return true;
    }

    /// <summary>Ordinate dimension: extension line from the feature to the baseline, text at its end.</summary>
    public static void Ordinate(SheetGraphics g, Vec2d feature, Vec2d dir, double baseline, DimLabel label, string tag)
    {
        // dir: unit direction of the extension line (0,±1 for X ordinates, ±1,0 for Y ordinates); baseline: coordinate along dir.
        double at = Vec2d.Dot(feature, dir);
        double s = baseline >= at ? 1 : -1;
        var end = feature + dir * (baseline - at);
        if (Math.Abs(baseline - at) > Gap) g.Line(feature + dir * (s * Gap), end, LineClass.Dimension, tag);
        bool vertical = Math.Abs(dir.Y) > 0.5;
        if (vertical) label.Emit(g, end + dir * (s * TextGap), tag, s * dir.Y > 0 ? TextH.Left : TextH.Right, MathX.HalfPi);
        else label.Emit(g, end + dir * (s * TextGap), tag, s * dir.X > 0 ? TextH.Left : TextH.Right);
    }

    /// <summary>Centre mark: a short cross at the centre and dashes reaching past the circle (explicit segments).</summary>
    public static void CenterMark(SheetGraphics g, Vec2d c, double r, string tag)
    {
        const double cross = 1.5, gap = 1.5, beyond = 3;
        foreach (var d in new[] { new Vec2d(1, 0), new Vec2d(0, 1) })
        {
            g.Line(c - d * cross, c + d * cross, LineClass.CenterMark, tag);
            double start = cross + gap, end = r + beyond;
            if (end > start + 0.5)
            {
                g.Line(c + d * start, c + d * end, LineClass.CenterMark, tag);
                g.Line(c - d * start, c - d * end, LineClass.CenterMark, tag);
            }
        }
    }

    /// <summary>Centre line from a to b drawn as explicit long–short dashes symmetric about the midpoint.</summary>
    public static void CenterLine(SheetGraphics g, Vec2d a, Vec2d b, string tag)
    {
        const double longDash = 12, shortDash = 3, gap = 1.5;
        var len = Vec2d.Distance(a, b);
        if (len < 1e-6) return;
        var e = (b - a) / len; var mid = (a + b) * 0.5;
        double half = len / 2;
        // Middle short dash, then (gap, long, gap, short) outward.
        var pieces = new List<(double, double)> { (-Math.Min(shortDash / 2, half), Math.Min(shortDash / 2, half)) };
        double pos = shortDash / 2;
        bool longNext = true;
        while (pos + gap < half)
        {
            double s0 = pos + gap, s1 = Math.Min(half, s0 + (longNext ? longDash : shortDash));
            pieces.Add((s0, s1)); pieces.Add((-s1, -s0));
            pos = s1; longNext = !longNext;
        }
        foreach (var (s0, s1) in pieces) if (s1 - s0 > 0.05) g.Line(mid + e * s0, mid + e * s1, LineClass.CenterMark, tag);
    }
}
