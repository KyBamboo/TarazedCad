using System.Globalization;
using System.IO.Compression;
using System.Text;
using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace TarazedCad.Drafting;

/// <summary>
/// Minimal PDF 1.7 writer for vector drawings: pages sized in millimetres, Flate-compressed content streams drawn in a
/// millimetre user space (1 unit = 1 mm on paper), the standard Helvetica font with WinAnsi encoding (Ø, ±, °, ×, µ print
/// and copy as text), document info. No third-party code.
/// </summary>
public sealed class PdfWriter
{
    public const double PointsPerMm = 72.0 / 25.4;
    private readonly List<(double W, double H, byte[] Content)> _pages = new();

    public string Title { get; set; } = "";
    public string Author { get; set; } = "";
    public string Subject { get; set; } = "";
    public string Creator { get; set; } = "TarazedCad";
    public bool Compress { get; set; } = true;
    public DateTime Created { get; set; } = DateTime.Now;

    /// <summary>Adds a page of the given size (mm) whose content is drawn by <paramref name="draw"/> in mm coordinates (origin bottom-left).</summary>
    public void AddPage(double widthMm, double heightMm, Action<PdfContent> draw)
    {
        var c = new PdfContent();
        // "a b c d e f cm" multiplies the current transformation matrix: scaling by 72/25.4 makes one user unit
        // 1 mm (PDF's default unit is the 1/72 in point). "1 j" sets round line joins.
        c.Raw(F(PointsPerMm) + " 0 0 " + F(PointsPerMm) + " 0 0 cm");
        c.Raw("1 j");
        draw(c);
        _pages.Add((widthMm, heightMm, Encoding.Latin1.GetBytes(c.ToString())));
    }

    public int PageCount => _pages.Count;

    public byte[] ToBytes()
    {
        using var ms = new MemoryStream();
        Write(ms);
        return ms.ToArray();
    }

    public void Save(string path) => File.WriteAllBytes(path, ToBytes());

    public void Write(Stream output)
    {
        // offsets[k] = byte position of object k + 1; the cross-reference table at the end lists them so a reader can
        // seek straight to any object.
        var offsets = new List<long>();
        var w = new BinaryWriter(output, Encoding.Latin1, leaveOpen: true);
        void Str(string s) => w.Write(Encoding.Latin1.GetBytes(s));
        int nObj = 0;
        int Begin() { offsets.Add(output.Position); nObj = offsets.Count; Str($"{nObj} 0 obj\n"); return nObj; }
        void End() => Str("endobj\n");

        Str("%PDF-1.7\n");
        // Comment line of bytes above 127, recommended by the PDF spec so transfer tools treat the file as binary.
        w.Write(new byte[] { (byte)'%', 0xE2, 0xE3, 0xCF, 0xD3, (byte)'\n' });

        // Object numbers: 1 catalog, 2 pages, 3 font, 4 info, then (page, content) pairs.
        int pageBase = 5;
        var kids = string.Join(" ", Enumerable.Range(0, _pages.Count).Select(i => $"{pageBase + 2 * i} 0 R"));
        Begin(); Str("<< /Type /Catalog /Pages 2 0 R /ViewerPreferences << /DisplayDocTitle true >> >>\n"); End();
        Begin(); Str($"<< /Type /Pages /Kids [{kids}] /Count {_pages.Count} >>\n"); End();
        Begin(); Str("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>\n"); End();
        Begin();
        Str($"<< /Title {TextString(Title)} /Author {TextString(Author)} /Subject {TextString(Subject)} /Creator {TextString(Creator)} /Producer (TarazedCad PDF writer) /CreationDate {TextString(PdfDate(Created))} >>\n");
        End();
        for (int i = 0; i < _pages.Count; i++)
        {
            var (pw, ph, content) = _pages[i];
            int contentObj = pageBase + 2 * i + 1;
            Begin();
            Str($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {F(pw * PointsPerMm)} {F(ph * PointsPerMm)}] /Resources << /Font << /F1 3 0 R >> /ProcSet [/PDF /Text] >> /Contents {contentObj} 0 R >>\n");
            End();
            byte[] data = content;
            string filter = "";
            if (Compress)
            {
                using var cms = new MemoryStream();
                using (var z = new ZLibStream(cms, CompressionLevel.Optimal, leaveOpen: true)) z.Write(content);
                data = cms.ToArray();
                filter = " /Filter /FlateDecode";
            }
            Begin();
            Str($"<< /Length {data.Length}{filter} >>\nstream\n");
            w.Write(data);
            Str("\nendstream\n");
            End();
        }
        w.Flush();
        long xref = output.Position;
        // Classic xref table: every entry is exactly 20 bytes ("oooooooooo ggggg n" plus a 2-byte end of line, here
        // space + LF). Entry 0 is the head of the free list with generation 65535; /Size counts it too.
        var sb = new StringBuilder();
        sb.Append($"xref\n0 {offsets.Count + 1}\n0000000000 65535 f \n");
        foreach (var o in offsets) sb.Append(o.ToString("D10", CultureInfo.InvariantCulture)).Append(" 00000 n \n");
        sb.Append($"trailer\n<< /Size {offsets.Count + 1} /Root 1 0 R /Info 4 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        Str(sb.ToString());
        w.Flush();
    }

    // PDF date string: D:YYYYMMDDHHmmSS followed by the UTC offset as +HH'mm'.
    private static string PdfDate(DateTime d)
    {
        var off = TimeZoneInfo.Local.GetUtcOffset(d);
        var sign = off < TimeSpan.Zero ? "-" : "+";
        return "D:" + d.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) + sign + Math.Abs(off.Hours).ToString("00", CultureInfo.InvariantCulture) + "'" + Math.Abs(off.Minutes).ToString("00", CultureInfo.InvariantCulture) + "'";
    }

    /// <summary>PDF text string: UTF-16BE with BOM when needed (metadata), else a literal string.</summary>
    internal static string TextString(string s)
    {
        if (s.All(c => c >= 32 && c < 127)) return "(" + Escape(s) + ")";
        var sb = new StringBuilder("<FEFF");
        foreach (var c in s) sb.Append(((int)c).ToString("X4", CultureInfo.InvariantCulture));
        return sb.Append('>').ToString();
    }

    // Inside a (literal string) only the parentheses and the backslash need a backslash in front.
    internal static string Escape(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var c in s)
        {
            if (c is '(' or ')' or '\\') sb.Append('\\');
            sb.Append(c);
        }
        return sb.ToString();
    }

    // Number formatting for content streams: 4 decimals (0.1 µm in the mm user space), invariant culture, no
    // exponent notation (PDF does not accept it).
    internal static string F(double v)
    {
        if (!double.IsFinite(v)) v = 0;
        var r = Math.Round(v, 4);
        if (r == 0) return "0";
        return r.ToString("0.####", CultureInfo.InvariantCulture);
    }
}

/// <summary>Content-stream builder in millimetres.</summary>
public sealed class PdfContent
{
    private readonly StringBuilder _sb = new();
    private double _width = -1;
    private string _dash = "";
    private int _cap = -1;
    private static string F(double v) => PdfWriter.F(v);

    public void Raw(string op) => _sb.Append(op).Append('\n');

    /// <summary>
    /// Sets line width (w), dash pattern (d, lengths in mm) and cap style (J), writing only the operators whose value
    /// changed since the last call.
    /// </summary>
    public void SetStroke(double width, double[]? dash)
    {
        if (Math.Abs(width - _width) > 1e-9) { Raw(F(width) + " w"); _width = width; }
        var d = dash == null ? "[] 0 d" : "[" + string.Join(" ", dash.Select(F)) + "] 0 d";
        if (d != _dash) { Raw(d); _dash = d; }
        int cap = dash == null ? 1 : 0; // round caps for continuous lines, butt caps keep dash gaps open
        if (cap != _cap) { Raw(cap + " J"); _cap = cap; }
    }

    public void MoveTo(Vec2d p) => Raw($"{F(p.X)} {F(p.Y)} m");
    public void LineTo(Vec2d p) => Raw($"{F(p.X)} {F(p.Y)} l");
    public void CurveTo(Vec2d c1, Vec2d c2, Vec2d p) => Raw($"{F(c1.X)} {F(c1.Y)} {F(c2.X)} {F(c2.Y)} {F(p.X)} {F(p.Y)} c");
    public void Close() => Raw("h");
    public void Stroke() => Raw("S");
    public void Fill() => Raw("f");

    /// <summary>Appends a curve to the current path (exact cubic Béziers for arcs, circles and ellipses).</summary>
    public void Path(Curve2d c, bool moveTo = true)
    {
        switch (c)
        {
            case LineSeg2d l:
                if (moveTo) MoveTo(l.A);
                LineTo(l.B);
                break;
            case PolylineSeg2d p:
                if (moveTo) MoveTo(p.Points[0]);
                for (int i = 1; i < p.Points.Count; i++) LineTo(p.Points[i]);
                if (p.Closed) Close();
                break;
            case CircleSeg2d ci:
                EllipticArc(ci.Center, ci.Radius, ci.Radius, 0, ci.StartAngle, ci.Clockwise ? -MathX.TwoPi : MathX.TwoPi, moveTo);
                Close();
                break;
            case ArcSeg2d a:
                EllipticArc(a.Center, a.Radius, a.Radius, 0, a.StartAngle, a.Sweep, moveTo);
                break;
            case EllipseSeg2d e:
                EllipticArc(e.Center, e.MajorRadius, e.MinorRadius, e.Rotation, e.StartParam, e.Sweep, moveTo);
                if (e.IsClosed) Close();
                break;
            default:
                {
                    var pts = c.Polyline(0.005);
                    if (moveTo) MoveTo(pts[0]);
                    for (int i = 1; i < pts.Count; i++) LineTo(pts[i]);
                    break;
                }
        }
    }

    /// <summary>Elliptic arc as cubic Béziers of at most 90° each (error below 3·10⁻⁴ of the radius).</summary>
    private void EllipticArc(Vec2d c, double a, double b, double rot, double t0, double sweep, bool moveTo)
    {
        int n = Math.Max(1, (int)Math.Ceiling(Math.Abs(sweep) / MathX.HalfPi - 1e-9));
        double step = sweep / n;
        // Standard Bézier arc approximation: the control points sit along the end tangents at k = 4/3·tan(θ/4) times
        // the derivative. An ellipse is an affine image of a circle and affine maps carry Béziers to Béziers, so
        // working in the ellipse's parameter keeps the same relative error as for a circle.
        double k = 4.0 / 3.0 * Math.Tan(step / 4);
        Vec2d P(double t) => c + new Vec2d(a * Math.Cos(t), b * Math.Sin(t)).Rotate(rot);
        Vec2d D(double t) => new Vec2d(-a * Math.Sin(t), b * Math.Cos(t)).Rotate(rot);
        if (moveTo) MoveTo(P(t0));
        for (int i = 0; i < n; i++)
        {
            double s = t0 + step * i, e = s + step;
            CurveTo(P(s) + D(s) * k, P(e) - D(e) * k, P(e));
        }
    }

    /// <summary>Helvetica text: <paramref name="position"/> is the baseline-left corner, size is the em size (mm).</summary>
    public void Text(string text, Vec2d position, double emSize, double rotation)
    {
        // Characters become WinAnsi byte codes; codes outside printable ASCII are written as \ooo octal escapes.
        var bytes = text.Select(DraftFont.Encode).ToArray();
        var sb = new StringBuilder("(");
        foreach (var b in bytes)
        {
            if (b is (byte)'(' or (byte)')' or (byte)'\\') sb.Append('\\').Append((char)b);
            else if (b < 32 || b > 126) sb.Append('\\').Append(Convert.ToString(b, 8).PadLeft(3, '0'));
            else sb.Append((char)b);
        }
        sb.Append(')');
        // BT..ET text object: Tf selects font F1 at the em size, Tm sets the text matrix [cos sin −sin cos x y]
        // (rotation about the baseline-left point), Tj shows the string.
        double c = Math.Cos(rotation), s = Math.Sin(rotation);
        Raw($"BT /F1 {F(emSize)} Tf {F(c)} {F(s)} {F(-s)} {F(c)} {F(position.X)} {F(position.Y)} Tm {sb} Tj ET");
    }

    public override string ToString() => _sb.ToString();
}

/// <summary>Renders <see cref="SheetGraphics"/> pages into a PDF.</summary>
public static class SheetPdf
{
    public static byte[] Render(IReadOnlyList<SheetGraphics> sheets, string title = "", string author = "", string subject = "")
    {
        var pdf = new PdfWriter { Title = title, Author = author, Subject = subject };
        foreach (var sheet in sheets) pdf.AddPage(sheet.Width, sheet.Height, c => Draw(c, sheet));
        return pdf.ToBytes();
    }

    public static void Draw(PdfContent c, SheetGraphics sheet)
    {
        // G / g = stroke / fill grey level; 0 is black.
        c.Raw("0 G 0 g");
        // Hatching first, then thin lines, then thick lines, text last (stroke order affects nothing visually but keeps
        // state changes few).
        foreach (var grp in sheet.Items.OfType<SheetHatch>())
        {
            var st = DraftStyles.For(LineClass.Hatch);
            c.SetStroke(st.Width, null);
            foreach (var (a, b) in Hatching.Lines(grp.Loops, grp.AngleDeg, grp.Spacing, grp.ClipCenter, grp.ClipRadius))
            { c.MoveTo(a); c.LineTo(b); }
            c.Stroke();
        }
        foreach (var cls in sheet.Items.OfType<SheetCurve>().Select(i => i.Class).Distinct().OrderBy(x => DraftStyles.For(x).Width))
        {
            var st = DraftStyles.For(cls);
            c.SetStroke(st.Width, st.Dash);
            int n = 0;
            foreach (var it in sheet.Items.OfType<SheetCurve>().Where(i => i.Class == cls))
            {
                c.Path(it.Curve);
                // Dashed curves are stroked one by one so each starts its own dash pattern.
                if (st.Dash != null || ++n % 64 == 0) c.Stroke();
            }
            c.Stroke();
        }
        foreach (var f in sheet.Items.OfType<SheetFill>())
        {
            if (f.Polygon.Count < 3) continue;
            c.MoveTo(f.Polygon[0]);
            for (int i = 1; i < f.Polygon.Count; i++) c.LineTo(f.Polygon[i]);
            c.Close(); c.Fill();
        }
        foreach (var t in sheet.Items.OfType<SheetText>())
        {
            var origin = t.Position + DraftFont.AnchorOffset(t.Text, t.Height, t.H, t.V).Rotate(t.Rotation);
            double em = DraftFont.EmSize(t.Height);
            foreach (var run in DraftFont.Runs(t.Text, t.Height))
            {
                var at = origin + new Vec2d(run.X, 0).Rotate(t.Rotation);
                if (run.Symbol == '\0') { c.Text(run.Text, at, em, t.Rotation); continue; }
                c.SetStroke(DraftFont.SymbolWeight(t.Height), null);
                foreach (var stroke in DraftFont.SymbolStrokes(run.Symbol, t.Height))
                {
                    c.MoveTo(at + stroke[0].Rotate(t.Rotation));
                    for (int i = 1; i < stroke.Count; i++) c.LineTo(at + stroke[i].Rotate(t.Rotation));
                    c.Stroke();
                }
            }
        }
    }
}
