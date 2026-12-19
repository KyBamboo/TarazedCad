using TarazedCad.Geometry;
using TarazedCad.Mathematics;
using TarazedCad.Sketching;
using TarazedCad.Testing;
using TarazedCad.Text;

/// <summary>
/// Sketch text: glyph conversion, profiles with counters, frames, the single-stroke font and the exact 2D boolean.
/// Tests that need a TrueType font use the default family (Arial, or its metric clone Liberation Sans / any installed
/// sans on Linux) and print a note instead of failing when the machine has no TrueType font at all.
/// </summary>
public static class TextTests
{
    private static TrueTypeFont? Font(out string name)
    {
        var r = FontCatalog.Resolve(FontCatalog.DefaultFamily, false, false);
        name = r.Face != null ? $"{r.Face.Family} {r.Face.Style}" : r.Font?.FamilyName ?? "<none>";
        if (r.Font == null) Console.WriteLine("    (no TrueType font installed: outline text checks skipped)");
        return r.Font;
    }

    private static double Area(IEnumerable<Region2d> regions) => regions.Sum(r => r.Area(1e-4));

    [Test]
    public static void HersheyGlyphsParse()
    {
        Assert.True(HersheyFont.Has('A') && !HersheyFont.Has(0xE9));
        var a = HersheyFont.Get('A');
        Assert.Equal(3, a.Strokes.Count);            // two legs and the bar
        Assert.Near(18, a.Advance, 1e-12);
        var o = HersheyFont.Get('O');
        Assert.Equal(1, o.Strokes.Count);
        Assert.True(o.Strokes[0][0] == o.Strokes[0][^1], "O is one closed stroke");
        Assert.Equal(3, HersheyFont.Get('H').Strokes.Count);
        Assert.Equal(0, HersheyFont.Get(' ').Strokes.Count);
        Assert.Near(16, HersheyFont.Get(' ').Advance, 1e-12);
        // Cap height: 'H' spans baseline 0 to 21.
        var ys = HersheyFont.Get('H').Strokes.SelectMany(s => s).Select(p => p.Y).ToList();
        Assert.Near(0, ys.Min(), 1e-12); Assert.Near(HersheyFont.CapHeight, ys.Max(), 1e-12);
        // Non-ASCII falls back to '?'.
        Assert.Equal(HersheyFont.Get('?').Strokes.Count, HersheyFont.Get(0x20AC).Strokes.Count);
    }

    [Test]
    public static void StrokeTextIsOpenPathsWithoutProfiles()
    {
        var m = new SketchModel();
        var id = m.AddText("RF OUT", new Vec2d(0, 0), 4, FontCatalog.HersheySimplex);
        var t = m.Text(id);
        var geo = m.TextGeometryOf(t);
        Assert.True(geo.IsStroke);
        Assert.Equal(0, geo.Contours.Count);
        // R(3) F(3) O(1) U(1) T(2)
        Assert.Equal(10, geo.Strokes.Count);
        Assert.Equal(0, m.FindRegions().Count, "single-line text makes no profiles");
        Assert.Equal(0, m.TextRegions(id).Count);
        // Cap height scales to 4 mm: the 'T' top is 4 mm above the baseline.
        double maxY = geo.Strokes.SelectMany(s => s).Max(p => p.Y);
        Assert.Near(4, maxY, 1e-9);
        // Frame fits the ink: left of 'R' at x = 0, right of 'T' at the frame width.
        var f = m.FrameOf(t);
        Assert.Near(0, geo.Strokes.SelectMany(s => s).Min(p => p.X), 1e-9);
        Assert.Near(f.Width, geo.Strokes.SelectMany(s => s).Max(p => p.X), 1e-9);
        Assert.Near(4, f.Height, 1e-9);
    }

    [Test]
    public static void GlyphContourCountsAndCounters()
    {
        var font = Font(out var name);
        if (font == null) return;
        Console.WriteLine($"    font: {name}");
        int Contours(char c) => TextLayout.ConvertOutline(font.GetGlyphOutline(font.GetGlyphIndex(c)), (x, y) => new Vec2d(x, y)).Count;
        Assert.Equal(1, Contours('H'));
        Assert.Equal(2, Contours('O'));
        Assert.Equal(2, Contours('A'));
        Assert.Equal(3, Contours('B'));
        Assert.Equal(3, Contours('8'));
        Assert.Equal(2, Contours('i'));
        foreach (var (ch, regions, holes) in new[] { ('O', 1, 1), ('A', 1, 1), ('B', 1, 2), ('8', 1, 2), ('i', 2, 0), ('H', 1, 0), ('%', 3, 2) })
        {
            var m = new SketchModel();
            var id = m.AddText(ch.ToString(), Vec2d.Zero, 10);
            var rs = m.TextRegions(id);
            Assert.Equal(regions, rs.Count, $"'{ch}' regions");
            Assert.Equal(holes, rs.Sum(r => r.Holes.Count), $"'{ch}' holes");
            foreach (var r in rs)
            {
                Assert.True(r.Outer.IsCounterClockwise, $"'{ch}' outer CCW");
                Assert.True(r.Holes.All(h => !h.IsCounterClockwise), $"'{ch}' holes CW");
                Assert.True(r.Outer.IsClosedChain(1e-9), $"'{ch}' outer closed");
            }
            // Filled area = |sum of signed contour areas| (contours of these glyphs do not overlap).
            double signed = m.TextGeometryOf(m.Text(id)).Contours.Sum(c => c.SignedArea(1e-4));
            Assert.RelNear(Math.Abs(signed), Area(rs), 1e-4, $"'{ch}' area");
        }
    }

    [Test]
    public static void SplineRunsReproduceTheTrueTypeOutlineExactly()
    {
        var font = Font(out _);
        if (font == null) return;
        double worst = 0; int curves = 0, beziers = 0;
        foreach (var ch in "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789&@%?$")
        {
            var o = font.GetGlyphOutline(font.GetGlyphIndex(ch));
            var loops = TextLayout.ConvertOutline(o, (x, y) => new Vec2d(x, y));
            var segs = loops.SelectMany(l => l.Segments).ToList();
            curves += segs.Count;
            // Every original quadratic piece must lie on the converted curves.
            Vec2d cur = default;
            foreach (var c in o.Commands)
            {
                var p = new Vec2d(c.X, c.Y);
                if (c.Verb == OutlineVerb.QuadTo)
                {
                    beziers++;
                    var ctrl = new Vec2d(c.CX, c.CY);
                    for (int k = 1; k < 8; k++)
                    {
                        double t = k / 8.0;
                        var q = cur * ((1 - t) * (1 - t)) + ctrl * (2 * t * (1 - t)) + p * (t * t);
                        double d = segs.Where(s => s.Bounds().Contains(q, 2)).Select(s => CurveMath.Distance(s, q)).DefaultIfEmpty(double.MaxValue).Min();
                        worst = Math.Max(worst, d);
                    }
                }
                cur = p;
            }
        }
        Console.WriteLine($"    {beziers} quadratic pieces → {curves} curves, worst deviation {worst:G3} font units");
        // Smooth on-curve points are snapped onto their tangent line by at most SmoothSnapUnits.
        Assert.True(worst <= TextLayout.SmoothSnapUnits + 1e-6, $"deviation {worst}");
        Assert.True(curves < beziers, "runs merge several Bézier pieces");
    }

    [Test]
    public static void TextInsideRectangleBecomesHolesOfThePanelProfile()
    {
        var font = Font(out _);
        if (font == null) return;
        var m = new SketchModel();
        m.AddRectangle(new Vec2d(-5, -5), new Vec2d(60, 15));
        var id = m.AddText("RF OUT", new Vec2d(0, 0), 5);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var regions = m.FindRegions();
        Console.WriteLine($"    FindRegions with text: {regions.Count} regions in {sw.ElapsedMilliseconds} ms");
        var panel = regions.OrderByDescending(r => r.Bounds().Size.X).First();
        Assert.Equal(5, panel.Holes.Count, "R F O U T outlines are holes of the panel");
        // Islands: each letter plus the counters of R and O.
        Assert.Equal(1 + 5 + 2, regions.Count);
        var letters = m.TextRegions(id);
        Assert.Equal(5, letters.Count);
        Assert.Equal(2, letters.Sum(r => r.Holes.Count));
        double panelArea = 65 * 20;
        Assert.RelNear(panelArea - Area(letters) - letters.Sum(r => r.Holes.Sum(h => Math.Abs(h.SignedArea(1e-4)))), panel.Area(1e-4), 1e-4);
    }

    [Test]
    public static void LabelOfTwentyCharactersIsFast()
    {
        var font = Font(out _);
        if (font == null) return;
        var m = new SketchModel();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var id = m.AddText("28 VDC IN J1 RF OUT8", new Vec2d(0, 0), 5);
        var geo = m.TextGeometryOf(m.Text(id));
        var layoutMs = sw.Elapsed.TotalMilliseconds; sw.Restart();
        var letters = m.TextRegions(id);
        var fillMs = sw.Elapsed.TotalMilliseconds; sw.Restart();
        var regions = m.FindRegions();
        var findMs = sw.Elapsed.TotalMilliseconds;
        Console.WriteLine($"    {geo.CurveCount} curves; layout {layoutMs:F0} ms, fill {fillMs:F0} ms ({letters.Count} regions), FindRegions {findMs:F0} ms ({regions.Count})");
        Assert.Equal(15, letters.Count); // 20 characters minus 5 spaces
        Assert.True(fillMs < 4000 && findMs < 8000, "text profiles must not stall the sketcher");
    }

    [Test]
    public static void FrameAlignmentRotationAndFit()
    {
        var m = new SketchModel();
        var id = m.AddText("J1", new Vec2d(10, 20), 6, FontCatalog.HersheySimplex, angle: Math.PI / 2,
            hAlign: SkTextHAlign.Center, vAlign: SkTextVAlign.Middle);
        var t = m.Text(id);
        var f = m.FrameOf(t);
        Assert.Near(Math.PI / 2, f.Angle, 1e-12);
        Assert.True(f.Center.ApproxEquals(new Vec2d(10, 20), 1e-9), $"centre {f.Center}");
        Assert.Near(6, f.Height, 1e-9);
        // The frame is a rectangle held by constraints: solving keeps it.
        var r = m.Solve();
        Assert.True(r.Ok, r.ToString());
        Assert.True(m.FrameOf(t).Center.ApproxEquals(new Vec2d(10, 20), 1e-7));
        // Parametric height: a new height refits the frame about its centre.
        double w0 = f.Width;
        t.Height = 12;
        Assert.True(m.FitTextFrame(t));
        m.Solve();
        var f2 = m.FrameOf(t);
        Assert.Near(2 * w0, f2.Width, 1e-6);
        Assert.Near(12, f2.Height, 1e-6);
        Assert.True(f2.Center.ApproxEquals(new Vec2d(10, 20), 1e-6));
        // Glyphs follow: ink spans the frame width along the text direction (+Y).
        var pts = m.TextGeometryOf(t).Strokes.SelectMany(s => s).ToList();
        Assert.Near(f2.Width, pts.Max(p => p.Y) - pts.Min(p => p.Y), 1e-6);
        // Multi-line: Bottom alignment puts the last baseline on the frame bottom.
        var m2 = new SketchModel();
        var id2 = m2.AddText("A\nB", Vec2d.Zero, 5, FontCatalog.HersheySimplex);
        var g2 = m2.TextGeometryOf(m2.Text(id2));
        Assert.Near(0, g2.Strokes.SelectMany(s => s).Min(p => p.Y), 1e-9);
        Assert.Near(5 + 5 * 32.0 / 21.0, m2.FrameOf(m2.Text(id2)).Height, 1e-9);
    }

    [Test]
    public static void TextSavesLoadsClonesAndDeletes()
    {
        var m = new SketchModel();
        m.AddLine(new Vec2d(0, -10), new Vec2d(50, -10));
        var id = m.AddText("28 VDC", new Vec2d(1, 2), 3.5, FontCatalog.HersheySimplex, hAlign: SkTextHAlign.Right, letterSpacing: 10, heightExpression: "h_lbl");
        var json = m.ToJson();
        var back = SketchModel.FromJson(json);
        var t = back.Text(id);
        Assert.Equal("28 VDC", t.Text);
        Assert.Equal(FontCatalog.HersheySimplex, t.Font);
        Assert.Equal(SkTextHAlign.Right, t.HAlign);
        Assert.Near(10, t.LetterSpacing, 0);
        Assert.Equal("h_lbl", t.HeightExpression);
        Assert.Equal(4, t.PointIds.Count);
        Assert.True(back.Exists(id) && back.NextId > id);
        var a = m.TextGeometryOf(m.Text(id)).Strokes.SelectMany(s => s).ToList();
        var b = back.TextGeometryOf(t).Strokes.SelectMany(s => s).ToList();
        Assert.Equal(a.Count, b.Count);
        for (int i = 0; i < a.Count; i++) Assert.True(a[i].ApproxEquals(b[i], 1e-12));
        var c = m.Clone();
        Assert.Equal(1, c.Texts.Count);
        Assert.False(ReferenceEquals(c.Texts[0], m.Texts[0]));
        // Deleting a frame edge deletes the text and its frame; the other line stays.
        int curvesBefore = m.Curves.Count;
        m.Delete(m.Text(id).CurveIds[2]);
        Assert.Equal(0, m.Texts.Count);
        Assert.Equal(curvesBefore - 4, m.Curves.Count);
        Assert.Equal(2, m.Points.Count);
        Assert.Equal(0, m.Constraints.Count);
    }

    [Test]
    public static void NonZeroFillMergesOverlapsAndKeepsHoles()
    {
        // Two overlapping squares (same orientation) + a CW square hole inside the first.
        var a = Loop2d.Rectangle(new Vec2d(0, 0), new Vec2d(10, 10));
        var b = Loop2d.Rectangle(new Vec2d(5, 5), new Vec2d(15, 15));
        var hole = Loop2d.Rectangle(new Vec2d(1, 1), new Vec2d(3, 3)).Reversed();
        var rs = RegionBoolean.FillNonZero(new[] { a, b, hole });
        Assert.Equal(1, rs.Count);
        Assert.Equal(1, rs[0].Holes.Count);
        Assert.Near(100 + 100 - 25 - 4, rs[0].Area(1e-6), 1e-9);
        Assert.Equal(8, rs[0].Outer.Segments.Count);
        // Opposite orientation cancels (non-zero rule): a CW square over a CCW one leaves the difference.
        var rs2 = RegionBoolean.FillNonZero(new[] { a, Loop2d.Rectangle(new Vec2d(2, 2), new Vec2d(8, 8)).Reversed() });
        Assert.Equal(1, rs2.Count);
        Assert.Equal(1, rs2[0].Holes.Count);
        Assert.Near(64, rs2[0].Area(1e-6), 1e-9);
    }

    [Test]
    public static void StrokeOutlineIsTheRoundToolSweep()
    {
        double r = 0.25;
        // One segment: a stadium.
        var one = RegionBoolean.StrokeOutline(new[] { new[] { new Vec2d(0, 0), new Vec2d(10, 0) } }, r);
        Assert.Equal(1, one.Count);
        Assert.Near(2 * r * 10 + Math.PI * r * r, one[0].Area(1e-6), 1e-5);
        // An L: two stadiums sharing the corner disc.
        var l = RegionBoolean.StrokeOutline(new[] { new[] { new Vec2d(0, 0), new Vec2d(10, 0), new Vec2d(10, 10) } }, r);
        Assert.Equal(1, l.Count);
        Assert.Equal(0, l[0].Holes.Count);
        double expectL = 2 * (2 * r * 10) - r * r + Math.PI * r * r + Math.PI * r * r * 0.25; // two bars less their overlap, end caps, outer corner quarter disc
        Assert.Near(expectL, l[0].Area(1e-6), 1e-5);
        // A closed square stroke makes a ring (one hole).
        var sq = RegionBoolean.StrokeOutline(new[] { new[] { new Vec2d(0, 0), new Vec2d(10, 0), new Vec2d(10, 10), new Vec2d(0, 10), new Vec2d(0, 0) } }, r);
        Assert.Equal(1, sq.Count);
        Assert.Equal(1, sq[0].Holes.Count);
        double outer = (10 + 2 * r) * (10 + 2 * r) - (4 - Math.PI) * r * r, inner = (10 - 2 * r) * (10 - 2 * r);
        Assert.Near(outer - inner, sq[0].Area(1e-6), 1e-5);
        // Hershey text: every glyph becomes a filled groove region; 'O' is a ring.
        var m = new SketchModel();
        var id = m.AddText("OH", Vec2d.Zero, 5, FontCatalog.HersheySimplex);
        var grooves = RegionBoolean.StrokeOutline(m.TextStrokes(id), 0.2);
        Assert.Equal(2, grooves.Count);
        Assert.Equal(1, grooves.Sum(g => g.Holes.Count));
    }
    [Test]
    public static void EveryHersheyGlyphGroovesLikeTheToolSweep()
    {
        // Independent oracle: sample the distance from a grid of points to the glyph's strokes; inside the groove iff the
        // distance is at most the tool radius. Thin and wide tools, so slivers between neighbouring stadiums are exercised.
        foreach (var r in new[] { 0.2, 0.05 })
        {
            double worst = 0; char worstCh = ' ';
            for (int ch = 33; ch < 127; ch++)
            {
                var m = new SketchModel();
                var id = m.AddText(((char)ch).ToString(), new Vec2d(10.3, 4.7), 3, FontCatalog.HersheySimplex);
                var strokes = m.TextStrokes(id).ToList();
                var rs = RegionBoolean.StrokeOutline(strokes, r);
                double area = rs.Sum(x => x.Area(1e-5));
                var box = Box2d.Empty;
                foreach (var st in strokes) foreach (var p in st) box.Add(p);
                double h = r / 12, inside = 0;
                var segs = strokes.SelectMany(st => Enumerable.Range(0, st.Count - 1).Select(i => new LineSeg2d(st[i], st[i + 1]))).ToList();
                for (double x = box.Min.X - r + h / 2; x < box.Max.X + r; x += h)
                    for (double y = box.Min.Y - r + h / 2; y < box.Max.Y + r; y += h)
                    {
                        var q = new Vec2d(x, y);
                        foreach (var sg in segs) if (CurveMath.Distance(sg, q) <= r) { inside++; break; }
                    }
                double sampled = inside * h * h;
                double err = Math.Abs(area - sampled) / sampled;
                if (err > worst) { worst = err; worstCh = (char)ch; }
                Assert.True(err < 0.03, $"'{(char)ch}' r={r}: union {area:F4} vs sampled {sampled:F4} ({rs.Count} regions)");
                foreach (var reg in rs) Assert.True(reg.Outer.IsClosedChain(1e-6) && reg.Holes.All(hl => hl.IsClosedChain(1e-6)), $"'{(char)ch}' closed boundaries");
            }
            Console.WriteLine($"    r={r}: worst glyph '{worstCh}' differs {worst:P2} from the sampled sweep");
        }
    }

    [Test]
    public static void EveryAsciiGlyphFillsLikeItsContours()
    {
        var font = Font(out var name);
        if (font == null) return;
        var m = new SketchModel();
        int checkedGlyphs = 0;
        for (int ch = 33; ch < 127; ch++)
        {
            if (!font.HasGlyph(ch)) continue;
            var id = m.AddText(((char)ch).ToString(), new Vec2d(ch * 10, 0), 8);
            var geo = m.TextGeometryOf(m.Text(id));
            double signed = Math.Abs(geo.Contours.Sum(c => c.SignedArea(1e-5)));
            double filled = m.TextRegions(id).Sum(r => r.Area(1e-5));
            Assert.RelNear(signed, filled, 1e-4, $"'{(char)ch}' in {name}");
            checkedGlyphs++;
        }
        Console.WriteLine($"    {checkedGlyphs} glyphs of {name}");
    }
    [Test]
    public static void FontResolutionReportsOnlyRealSubstitutions()
    {
        var bogus = FontCatalog.Resolve("No Such Font 123", false, false);
        if (bogus.Font == null) { Console.WriteLine("    (no fonts)"); return; }
        Assert.True(bogus.Note != null && bogus.Note.Contains("not installed"), bogus.Note ?? "<null>");
        // The default family (or its metric-compatible clone) resolves without a warning.
        var def = FontCatalog.Resolve(FontCatalog.DefaultFamily, false, false);
        Assert.Null(def.Note);
        Console.WriteLine($"    {FontCatalog.DefaultFamily} → {def.Face?.Family}; {FontCatalog.Families().Count} families");
        var styles = FontCatalog.StylesOf(FontCatalog.DefaultFamily);
        if (styles.Bold) Assert.True(FontCatalog.Resolve(FontCatalog.DefaultFamily, true, false).Face!.Bold);
        // A family that only exists with CFF outlines is reported as such and replaced.
        var cffOnly = FontCatalog.Faces.Where(f => f.IsCff).Select(f => f.Family)
            .FirstOrDefault(fam => !FontCatalog.Faces.Any(g => !g.IsCff && g.Family.Equals(fam, StringComparison.OrdinalIgnoreCase)));
        if (cffOnly != null)
        {
            var r = FontCatalog.Resolve(cffOnly, false, false);
            Assert.True(r.Note != null && r.Note.Contains("CFF"), r.Note ?? "<null>");
            var m = new SketchModel();
            var id = m.AddText("A", Vec2d.Zero, 5, cffOnly);
            Assert.True(m.TextGeometryOf(m.Text(id)).Note!.Contains("CFF"));
            Assert.Equal(1, m.TextRegions(id).Count); // still laid out, with the substitute
            Console.WriteLine($"    CFF-only family '{cffOnly}' reported and substituted");
        }
        // Stroke font: no bold/italic, non-ASCII shown as '?' with a note.
        var mh = new SketchModel();
        var hid = mh.AddText("Ω1", Vec2d.Zero, 5, FontCatalog.HersheySimplex, bold: true);
        var note = mh.TextGeometryOf(mh.Text(hid)).Note ?? "";
        Assert.True(note.Contains("single stroke weight") && note.Contains("Ω"), note);
    }
}
