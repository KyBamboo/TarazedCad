using System.Diagnostics;
using System.Text.Json;
using TarazedCad.Dxf;
using TarazedCad.Geometry;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>
/// DXF reader and writer. Data/dxf is written by make_dxf_tests.py with ezdxf; each <c>name.ref.json</c> is ezdxf's own
/// interpretation of <c>name.dxf</c> (blocks decomposed, OCS applied, curves flattened in WCS), so the reader is checked
/// against an independent implementation in both directions: every reference vertex lies on a curve we read, and every
/// curve we read lies on the reference geometry.
/// </summary>
public static class DxfTests
{
    private static string DataFile(string name) => Path.Combine(AppContext.BaseDirectory, "Data", "dxf", name);
    private static DxfDrawing Read(string name, DxfReadOptions? o = null) => DxfReader.ReadFile(DataFile(name), o);

    // ------------------------------------------------------------------ helpers

    private sealed record RefItem(string Type, string Layer, List<Vec2d> Points);

    private static List<RefItem> Reference(string name)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(DataFile(name + ".ref.json")));
        var items = new List<RefItem>();
        foreach (var it in doc.RootElement.GetProperty("items").EnumerateArray())
        {
            var pts = it.GetProperty("points").EnumerateArray().Select(p => new Vec2d(p[0].GetDouble(), p[1].GetDouble())).ToList();
            items.Add(new RefItem(it.GetProperty("type").GetString()!, it.GetProperty("layer").GetString()!, pts));
        }
        return items;
    }

    /// <summary>Distance from a point to a curve: dense sampling plus golden-section refinement.</summary>
    internal static double Dist(Curve2d c, Vec2d p)
    {
        const int N = 400;
        int best = 0; double bd = double.MaxValue;
        for (int i = 0; i <= N; i++) { var d = Vec2d.Distance(c.PointAt((double)i / N), p); if (d < bd) { bd = d; best = i; } }
        double lo = Math.Max(0, (best - 1.0) / N), hi = Math.Min(1, (best + 1.0) / N);
        for (int k = 0; k < 80; k++)
        {
            double m1 = lo + (hi - lo) * 0.382, m2 = lo + (hi - lo) * 0.618;
            if (Vec2d.Distance(c.PointAt(m1), p) < Vec2d.Distance(c.PointAt(m2), p)) hi = m2; else lo = m1;
        }
        return Math.Min(bd, Vec2d.Distance(c.PointAt(0.5 * (lo + hi)), p));
    }

    private static double DistToPolyline(IReadOnlyList<Vec2d> pl, Vec2d p)
    {
        if (pl.Count == 1) return Vec2d.Distance(pl[0], p);
        double best = double.MaxValue;
        for (int i = 1; i < pl.Count; i++)
        {
            var a = pl[i - 1]; var d = pl[i] - a; var l2 = d.LengthSquared;
            var t = l2 > 0 ? MathX.Clamp(Vec2d.Dot(p - a, d) / l2, 0, 1) : 0;
            best = Math.Min(best, Vec2d.Distance(p, a + d * t));
        }
        return best;
    }

    /// <summary>
    /// Two-sided comparison of what we read with ezdxf's reference geometry (one reference item per line/arc/curve, polylines
    /// exploded into segments like ours; reference vertices lie exactly on the curves).
    /// </summary>
    private static void MatchesReference(DxfDrawing d, List<RefItem> reference, double onCurveTol = 1e-7, double flattenTol = 1.2e-3)
    {
        Assert.Equal(reference.Count(r => r.Type != "POINT"), d.Curves.Count, "curve count vs ezdxf");
        var curves = d.Curves.Select(c => (c.Curve, Box: c.Curve.Bounds())).ToList();
        foreach (var r in reference)
        {
            if (r.Type == "POINT")
            {
                Assert.True(d.Points.Any(p => Vec2d.Distance(p.Position, r.Points[0]) < onCurveTol), $"reference point {r.Points[0]} not read");
                continue;
            }
            double tol = onCurveTol;
            foreach (var p in r.Points)
            {
                double best = double.MaxValue;
                foreach (var (c, box) in curves)
                {
                    if (!box.Contains(p, 1e-3)) continue;
                    best = Math.Min(best, Dist(c, p));
                    if (best < tol) break;
                }
                Assert.True(best < tol, $"{r.Type} on {r.Layer}: reference vertex {p} is {best:G3} from every curve read");
            }
        }
        var refLines = reference.Where(r => r.Type != "POINT").Select(r => r.Points).ToList();
        foreach (var c in d.Curves)
            for (int i = 0; i <= 40; i++)
            {
                var p = c.Curve.PointAt(i / 40.0);
                var best = refLines.Min(pl => DistToPolyline(pl, p));
                Assert.True(best < flattenTol, $"{c}: point {p} at t={i / 40.0} is {best:G3} from the reference geometry");
            }
    }

    // ------------------------------------------------------------------ reader

    [Test]
    public static void ReadsEveryEntityTypeLikeEzdxf()
    {
        var d = Read("entities.dxf");
        Assert.Equal("AC1015", d.Version);
        Assert.Equal(DxfUnit.Millimeters, d.Units);
        Assert.Equal("$INSUNITS", d.UnitsSource);
        MatchesReference(d, Reference("entities"));
        // 1 line + 1 arc + 1 circle + 2 ellipses + 4 bulge-polyline segments + 2 polyline segments + 3 splines.
        Assert.Equal(14, d.Curves.Count, string.Join("\n", d.Curves));
        Assert.Equal(2, d.Points.Count);
        Assert.True(d.Curves.Count(c => c.Curve is ArcSeg2d) >= 4, "bulges become arcs");
        Assert.Equal(1, d.Curves.Count(c => c.Curve is CircleSeg2d));
        Assert.Equal(2, d.Curves.Count(c => c.Curve is EllipseSeg2d));
        Assert.Equal(3, d.Curves.Count(c => c.Curve is SplineSeg2d));
        Assert.True(d.Curves.Where(c => c.FitPoints != null).Select(c => c.FitPoints!.Count).SequenceEqual(new[] { 4, 3 }), "fit point counts");
        // Text is collected, other annotation skipped, paper space and hidden layers ignored.
        Assert.Equal(2, d.Texts.Count);
        Assert.True(d.Texts.Any(t => t.Text == "Hello" && t.Position.ApproxEquals(new Vec2d(10, -10), 1e-9)));
        Assert.True(d.Texts.Any(t => t.Text == "Line one\nLine two"));
        Assert.Equal(1, d.Skipped["HATCH"]);
        Assert.Equal(1, d.Skipped["DIMENSION"]);
        Assert.Equal(1, d.Skipped["(paper space)"]);
        Assert.Equal(2, d.Skipped["(filtered layers)"]);
        Assert.Equal(3, d.Layer("OUTLINE")!.EntityCount);
        Assert.Equal(2, d.Layer("HOLES")!.EntityCount);
        Assert.True(d.Layer("FROZEN")!.Frozen && d.Layer("OFF")!.Off);
        Assert.Equal("DASHED", d.Curves.Single(c => c.Curve is CircleSeg2d).Linetype);
        Assert.Equal(3, d.Curves.Single(c => c.Curve is CircleSeg2d).Color);
    }

    [Test]
    public static void MirroredOcsEntitiesMatchEzdxf()
    {
        var d = Read("ocs.dxf");
        MatchesReference(d, Reference("ocs"));
        // ARC (10, 5) r 4, 30°..120° with extrusion −Z: WCS centre (−10, 5), running clockwise from 150° to 60°.
        var arc = d.Curves.Where(c => c.EntityType == "ARC").Select(c => c.Curve).OfType<ArcSeg2d>().First(a => Math.Abs(a.Radius - 4) < 1e-12);
        Assert.True(arc.Center.ApproxEquals(new Vec2d(-10, 5), 1e-12), arc.ToString());
        Assert.True(arc.Start.ApproxEquals(new Vec2d(-10, 5) + Vec2d.FromAngle(MathX.Rad(150), 4), 1e-9), arc.ToString());
        Assert.True(arc.End.ApproxEquals(new Vec2d(-10, 5) + Vec2d.FromAngle(MathX.Rad(60), 4), 1e-9), arc.ToString());
        Assert.True(arc.Sweep < 0);
        Assert.True(d.Curves.Any(c => c.Curve is CircleSeg2d ci && ci.Center.ApproxEquals(new Vec2d(20, 3), 1e-12)));
        // The tilted arc is projected (an elliptical arc in XY) and reported.
        Assert.True(d.Curves.Any(c => c.EntityType == "ARC" && c.Curve is EllipseSeg2d));
        Assert.True(d.Warnings.Any(w => w.Contains("projected")));
    }

    [Test]
    public static void NestedScaledMirroredAndArrayedBlocksMatchEzdxf()
    {
        var d = Read("blocks.dxf");
        var reference = Reference("blocks");
        MatchesReference(d, reference);
        // ezdxf turns circles and arcs under non-uniform scale into ELLIPSE entities.
        Assert.Equal(reference.Count(r => r.Type is "CIRCLE" or "ELLIPSE"), d.Curves.Count(c => c.EntityType == "CIRCLE" || (c.EntityType == "ARC" && c.Curve is EllipseSeg2d)));
        // Non-uniform scale turns A's circle into an ellipse.
        Assert.True(d.Curves.Any(c => c.EntityType == "CIRCLE" && c.Curve is EllipseSeg2d e && Math.Abs(e.MajorRadius - 4.5) < 1e-9 && Math.Abs(e.MinorRadius - 2.25) < 1e-9));
        // Layer 0 content takes the insert's layer.
        Assert.True(d.Curves.Any(c => c.EntityType == "CIRCLE" && c.Layer == "PARTS"));
        Assert.True(d.Curves.Any(c => c.EntityType == "CIRCLE" && c.Layer == "0"));
    }

    [Test]
    public static void NurbsSplinesMatchEzdxfEvaluation()
    {
        var d = Read("nurbs.dxf");
        using var doc = JsonDocument.Parse(File.ReadAllText(DataFile("nurbs.eval.json")));
        var splines = d.Curves.Select(c => c.Curve).OfType<SplineSeg2d>().ToList();
        var refs = doc.RootElement.GetProperty("splines").EnumerateArray().ToList();
        Assert.Equal(refs.Count, splines.Count);
        for (int i = 0; i < refs.Count; i++)
        {
            var s = splines[i];
            Assert.Equal(refs[i].GetProperty("degree").GetInt32(), s.Degree);
            Assert.True(s.Knots[0] == 0 && s.Knots[^1] == 1 && s.Knots.Take(s.Degree + 1).All(k => k == 0), "clamped and normalised");
            var pts = refs[i].GetProperty("points").EnumerateArray().Select(p => new Vec2d(p[0].GetDouble(), p[1].GetDouble())).ToList();
            for (int j = 0; j < pts.Count; j++)
            {
                var q = s.PointAt(j / 50.0);
                Assert.True(Vec2d.Distance(q, pts[j]) < 1e-9, $"spline {i} (degree {s.Degree}) at t={j / 50.0}: {q} vs ezdxf {pts[j]}");
            }
        }
        MatchesReference(d, Reference("nurbs"));
        // The rational quarter circle is recognised as an exact arc; the periodic spline is closed.
        var quarter = DxfGeometry.AsCircular(splines[2]) as ArcSeg2d;
        Assert.NotNull(quarter);
        Assert.Near(10, quarter!.Radius, 1e-9);
        Assert.Near(Math.PI / 2, Math.Abs(quarter.Sweep), 1e-9);
        Assert.Null(DxfGeometry.AsCircular(splines[0]));
        Assert.True(splines[4].Start.ApproxEquals(splines[4].End, 1e-9), "closed periodic spline");
    }

    [Test]
    public static void UnitsFromHeaderMeasurementAndOverride()
    {
        var inch = Read("units_inch.dxf");
        Assert.Equal(DxfUnit.Inches, inch.FileUnits);
        Assert.RelNear(25.4, inch.ScaleToMm, 1e-15);
        var b = inch.Bounds();
        Assert.Near(50.8, b.Size.X, 1e-9); Assert.Near(25.4, b.Size.Y, 1e-9);
        Assert.Near(6.35, inch.Curves.Select(c => c.Curve).OfType<CircleSeg2d>().Single().Radius, 1e-12);
        var forced = Read("units_inch.dxf", new DxfReadOptions { Units = DxfUnit.Millimeters });
        Assert.Equal("override", forced.UnitsSource);
        Assert.Near(2, forced.Bounds().Size.X, 1e-12);
        var r12 = Read("units_r12.dxf");
        Assert.Equal("AC1009", r12.Version);
        Assert.Equal("default", r12.UnitsSource);
        Assert.Equal(DxfUnit.Millimeters, r12.Units);
        var meas = Read("units_measurement.dxf");
        Assert.Equal("$MEASUREMENT", meas.UnitsSource);
        Assert.Equal(DxfUnit.Inches, meas.Units);
        Assert.Equal(DxfUnit.Inches, DxfUnits.Parse("inch"));
        Assert.Null(DxfUnits.Parse("auto"));
        Assert.Throws<ArgumentException>(() => DxfUnits.Parse("furlong"));
    }

    [Test]
    public static void BinaryDxfIsRejectedWithAClearMessage()
    {
        var e = Assert.Throws<DxfFormatException>(() => Read("binary.dxf"));
        Assert.True(e.Message.Contains("binary", StringComparison.OrdinalIgnoreCase) && e.Message.Contains("ASCII"), e.Message);
        Assert.Throws<DxfFormatException>(() => DxfReader.Parse("hello world\nthis is not dxf\n"));
        Assert.Throws<DxfFormatException>(() => DxfReader.Parse(""));
    }

    [Test]
    public static void LayerFilterWildcardsExclusionAndHiddenLayers()
    {
        Assert.True(Read("entities.dxf", new DxfReadOptions { Layers = new[] { "outline" } }).Curves.All(c => c.Layer == "OUTLINE"));
        var noHoles = Read("entities.dxf", new DxfReadOptions { Layers = DxfReadOptions.ParseLayerList("-HOLES") });
        Assert.True(noHoles.Curves.Count > 0 && noHoles.Curves.All(c => c.Layer != "HOLES") && noHoles.Points.All(p => p.Layer != "HOLES"));
        var h = Read("entities.dxf", new DxfReadOptions { Layers = DxfReadOptions.ParseLayerList("H*, 0") });
        Assert.True(h.Curves.Any(c => c.Layer == "HOLES") && h.Curves.Any(c => c.Layer == "0") && h.Curves.All(c => c.Layer != "OUTLINE"));
        var all = Read("entities.dxf", new DxfReadOptions { IncludeHiddenLayers = true });
        Assert.Equal(16, all.Curves.Count);
        Assert.True(all.Curves.Any(c => c.Layer == "FROZEN") && all.Curves.Any(c => c.Layer == "OFF"));
        Assert.Equal(1, Read("entities.dxf").Layer("OUTLINE")!.Color);
    }

    [Test]
    public static void R12PolylinesBulgesThreeDAndSplineFit()
    {
        var d = Read("r12_polylines.dxf");
        MatchesReference(d, Reference("r12_polylines"));
        // Closed 2D polyline with two bulges: 4 segments, 2 arcs. 3D polyline: 2 lines. Spline-fit: the 13 fitted vertices.
        Assert.Equal(4 + 2 + 12, d.Curves.Count, string.Join("\n", d.Curves));
        Assert.Equal(2, d.Curves.Count(c => c.Curve is ArcSeg2d));
    }

    [Test]
    public static void BulgeSegmentsAndConics()
    {
        var semi = (ArcSeg2d)DxfGeometry.BulgeSegment(new Vec2d(0, 0), new Vec2d(10, 0), 1)!;
        Assert.True(semi.Center.ApproxEquals(new Vec2d(5, 0), 1e-12));
        Assert.Near(5, semi.Radius, 1e-12);
        Assert.Near(Math.PI, semi.Sweep, 1e-12);
        Assert.True(semi.PointAt(0.5).ApproxEquals(new Vec2d(5, -5), 1e-12), "CCW from (0,0) to (10,0) passes below");
        var cw = (ArcSeg2d)DxfGeometry.BulgeSegment(new Vec2d(0, 0), new Vec2d(10, 0), -Math.Tan(Math.PI / 8))!;
        Assert.Near(-Math.PI / 2, cw.Sweep, 1e-12);
        Assert.True(cw.PointAt(0.5).Y > 0);
        Assert.True(DxfGeometry.BulgeSegment(new Vec2d(0, 0), new Vec2d(1, 0), 0) is LineSeg2d);
        Assert.Null(DxfGeometry.BulgeSegment(new Vec2d(1, 1), new Vec2d(1, 1), 0.5));
        // Bulge round trip.
        Assert.Near(0.3, DxfGeometry.Bulge(4 * Math.Atan(0.3)), 1e-15);
        // Non-uniform scale of an arc gives an elliptical arc through the mapped points.
        var arc = new ArcSeg2d(new Vec2d(1, 2), 3, 0.2, 2.0);
        var m = Affine2.Scale(2, 0.5) * Affine2.Rotation(0.3);
        var e = DxfGeometry.Transform(arc, m)!;
        Assert.True(e is EllipseSeg2d);
        for (int i = 0; i <= 10; i++) Assert.True(e.PointAt(i / 10.0).ApproxEquals(m.Apply(arc.PointAt(i / 10.0)), 1e-9));
        // A mirror keeps circles circular and reverses arcs.
        var mir = DxfGeometry.Transform(arc, Affine2.Scale(-1, 1));
        Assert.True(mir is ArcSeg2d ma && ma.Sweep < 0 && ma.Start.ApproxEquals(new Vec2d(-arc.Start.X, arc.Start.Y), 1e-12));
    }

    [Test]
    public static void LargeFileReadsQuickly()
    {
        var w = new DxfWriter();
        for (int i = 0; i < 4000; i++)
        {
            var o = new Vec2d(i % 80 * 12, i / 80 * 12);
            w.Polyline(new[] { new DxfVertex(o, 0), new DxfVertex(o + new Vec2d(8, 0), 0.4), new DxfVertex(o + new Vec2d(8, 8)), new DxfVertex(o + new Vec2d(0, 8)) }, true);
            w.Circle(o + new Vec2d(4, 4), 1.5);
        }
        var text = w.ToDxfString();
        var sw = Stopwatch.StartNew();
        var d = DxfReader.Parse(text);
        sw.Stop();
        Assert.Equal(4000 * 5, d.Curves.Count);
        Assert.True(sw.ElapsedMilliseconds < 3000, $"read 8000 entities in {sw.ElapsedMilliseconds} ms");
        Console.WriteLine($"       read {text.Length / 1024} KB, {d.Curves.Count} curves in {sw.ElapsedMilliseconds} ms");
    }

    // ------------------------------------------------------------------ writer

    private static readonly double R2 = Math.Sqrt(0.5);

    /// <summary>One of every curve kind, including clockwise arcs and ellipses with minor &gt; major.</summary>
    private static List<Curve2d> SampleCurves() => new()
    {
        new LineSeg2d(new Vec2d(0, 0), new Vec2d(100, 0)),
        new ArcSeg2d(new Vec2d(50, 50), 10, 0.3, 1.9),
        new ArcSeg2d(new Vec2d(80, 50), 7, 2.0, -2.5),
        new CircleSeg2d(new Vec2d(20, 20), 5),
        new EllipseSeg2d(new Vec2d(70, 20), 10, 4, 0.4),
        new EllipseSeg2d(new Vec2d(70, 70), 3, 6, 0.2, 0.5, 2.2),
        new EllipseSeg2d(new Vec2d(40, 90), 8, 2, -0.7, 1.0, -1.5),
        new SplineSeg2d(new List<Vec2d> { new(0, 80), new(10, 90), new(20, 80), new(30, 95), new(40, 80) }, 3, new List<double> { 0, 0, 0, 0, 0.35, 1, 1, 1, 1 }),
        new SplineSeg2d(new List<Vec2d> { new(110, 0), new(110, 10), new(100, 10) }, 2, new List<double> { 0, 0, 0, 1, 1, 1 }, new List<double> { 1, R2, 1 }),
    };

    [Test]
    public static void WriterRoundTripsEveryCurveExactly()
    {
        var w = new DxfWriter();
        w.AddLayer("CUT", DxfColors.Red);
        var curves = SampleCurves();
        foreach (var c in curves) w.Curve(c, DxfStyle.OnLayer("CUT"));
        w.Polyline(new[] { new DxfVertex(new Vec2d(0, -20), 0.5), new DxfVertex(new Vec2d(20, -20)), new DxfVertex(new Vec2d(20, -10), -1), new DxfVertex(new Vec2d(0, -10)) }, true, DxfStyle.OnLayer("CUT"));
        w.Point(new Vec2d(3, 4));
        w.Text(new Vec2d(10, -30), "Ø6 ±0.1 45°", 3.5, MathX.Rad(30), DxfTextAlign.MiddleCenter);
        var d = DxfReader.Parse(w.ToDxfString());
        Assert.Equal(DxfUnit.Millimeters, d.FileUnits);
        Assert.Equal(curves.Count + 4, d.Curves.Count);
        for (int i = 0; i < curves.Count; i++)
        {
            var dev = DxfGeometry.Deviation(curves[i], d.Curves[i].Curve);
            Assert.True(dev < 1e-9, $"{curves[i]} came back {dev:G3} away as {d.Curves[i].Curve}");
            Assert.Equal("CUT", d.Curves[i].Layer);
            Assert.Equal(DxfColors.Red, d.Curves[i].Color);
        }
        var rational = (SplineSeg2d)d.Curves[8].Curve;
        Assert.Equal(3, rational.Weights.Count);
        // Polyline bulges: 4 segments, 2 arcs.
        Assert.Equal(2, d.Curves.Skip(curves.Count).Count(c => c.Curve is ArcSeg2d));
        Assert.True(d.Points.Single().Position.ApproxEquals(new Vec2d(3, 4), 1e-12));
        var t = d.Texts.Single();
        Assert.Equal("Ø6 ±0.1 45°", t.Text);
        Assert.Near(MathX.Rad(30), t.Rotation, 1e-12);
        Assert.True(t.Position.ApproxEquals(new Vec2d(10, -30), 1e-12));
        Assert.Equal(1, t.HorizontalAlign); Assert.Equal(2, t.VerticalAlign);
    }

    [Test]
    public static void WriterLayersLinetypesUnitsAndBlocks()
    {
        var w = new DxfWriter(DxfVersion.R2000, DxfUnit.Inches);
        w.AddLayer("VISIBLE", DxfColors.White, lineweight: DxfLineweights.W050);
        w.AddLayer("HIDDEN", DxfColors.Yellow, DxfLinetypes.Hidden, DxfLineweights.W025);
        w.AddLayer("CENTER", DxfColors.Cyan, DxfLinetypes.Center);
        w.AddLayer("PHANTOM", DxfColors.Magenta, DxfLinetypes.Phantom);
        w.AddLinetype("MYDASH", "custom", 0.2, -0.1);
        w.Line(new Vec2d(0, 0), new Vec2d(1, 0), new DxfStyle("VISIBLE"));
        w.Line(new Vec2d(0, 1), new Vec2d(1, 1), new DxfStyle("HIDDEN"));
        w.Line(new Vec2d(0, 2), new Vec2d(1, 2), new DxfStyle("0", Linetype: "MYDASH", Color: 1, LinetypeScale: 2));
        w.BeginBlock("BOLT", new Vec2d(0.5, 0.5));
        w.Circle(new Vec2d(0.5, 0.5), 0.25);
        w.Line(new Vec2d(0, 0.5), new Vec2d(1, 0.5), new DxfStyle("CENTER"));
        w.EndBlock();
        w.Insert("BOLT", new Vec2d(5, 5), 2, 2, MathX.Rad(90));
        w.Insert("BOLT", new Vec2d(8, 5), -1, 1);
        Assert.Throws<ArgumentException>(() => w.AddLayer("BAD", 1, "NOSUCHTYPE"));
        Assert.Throws<ArgumentException>(() => w.Line(Vec2d.Zero, Vec2d.UnitX, new DxfStyle(Linetype: "NOPE")));
        Assert.Throws<ArgumentException>(() => w.Insert("NOBLOCK", Vec2d.Zero));
        var text = w.ToDxfString();
        foreach (var lt in new[] { "HIDDEN", "CENTER", "PHANTOM", "MYDASH" }) Assert.True(text.Contains($"  2\r\n{lt}\r\n"), $"linetype {lt} defined");
        var d = DxfReader.Parse(text);
        Assert.Equal(DxfUnit.Inches, d.FileUnits);
        Assert.Near(25.4, d.Curves[0].Curve.Length, 1e-9);
        Assert.Equal("HIDDEN", d.Curves[1].Linetype);
        Assert.Equal("MYDASH", d.Curves[2].Linetype);
        Assert.Equal(DxfLinetypes.Hidden, d.Layer("HIDDEN")!.Linetype);
        Assert.Equal(25, d.Layer("HIDDEN")!.Lineweight);
        var circles = d.Curves.Select(c => c.Curve).OfType<CircleSeg2d>().ToList();
        Assert.Equal(2, circles.Count);
        Assert.Near(0.5 * 25.4, circles[0].Radius, 1e-9);
        Assert.True(circles[0].Center.ApproxEquals(new Vec2d(5, 5) * 25.4, 1e-9));
        Assert.True(circles[1].Center.ApproxEquals(new Vec2d(8, 5) * 25.4, 1e-9));
        // The rotated insert turns the block's horizontal centre line vertical.
        var center = d.Curves.Where(c => c.Layer == "CENTER").Select(c => (LineSeg2d)c.Curve).ToList();
        Assert.True(center.Any(l => Math.Abs(l.A.X - l.B.X) < 1e-9 && Math.Abs(l.Length - 2 * 25.4) < 1e-9));
    }

    [Test]
    public static void WriterR12UsesOnlyR12EntitiesAndApproximatesCurves()
    {
        var w = new DxfWriter(DxfVersion.R12) { ChordTolerance = 0.001 };
        var curves = SampleCurves();
        foreach (var c in curves) w.Curve(c);
        w.Polyline(new[] { new DxfVertex(new Vec2d(0, -20), 0.5), new DxfVertex(new Vec2d(20, -20)), new DxfVertex(new Vec2d(20, -10)) }, true);
        w.Hatch(new[] { Loop2d.Rectangle(new Vec2d(0, 0), new Vec2d(10, 10)) }, DxfHatchPattern.Ansi31());
        w.Hatch(new[] { Loop2d.Rectangle(new Vec2d(20, 0), new Vec2d(30, 10)), Loop2d.Circle(new Vec2d(25, 5), 2) }, DxfHatchPattern.Solid);
        var text = w.ToDxfString();
        foreach (var bad in new[] { "LWPOLYLINE", "SPLINE", "ELLIPSE", "HATCH", "AcDb", "$INSUNITS" })
            Assert.False(text.Contains(bad), $"R12 output contains {bad}");
        var d = DxfReader.Parse(text);
        Assert.Equal("AC1009", d.Version);
        // Exact entities stay exact; ellipses and splines are within the chord tolerance.
        Assert.True(d.Curves.Any(c => c.Curve is CircleSeg2d));
        Assert.True(d.Curves.Count(c => c.EntityType == "ARC") == 2);
        foreach (var c in curves.Where(c => c is EllipseSeg2d or SplineSeg2d))
            for (int i = 0; i <= 50; i++)
            {
                var p = c.PointAt(i / 50.0);
                var best = d.Curves.Where(x => x.EntityType == "POLYLINE").Min(x => Dist(x.Curve, p));
                Assert.True(best < 0.0011, $"{c} approximated {best:G3} away");
            }
        Assert.True(d.Skipped.ContainsKey("SOLID"), "solid hatch → SOLID triangles");
        Assert.True(d.Curves.Count(c => c.EntityType == "LINE") > 3, "pattern hatch → lines");
    }

    [Test]
    public static void HatchEntityAndClippedLinesStayInsideTheBoundary()
    {
        var outer = Loop2d.Rectangle(new Vec2d(0, 0), new Vec2d(40, 20));
        var hole = Loop2d.Circle(new Vec2d(20, 10), 5);
        var w = new DxfWriter();
        w.AddLayer("HATCH", DxfColors.Gray);
        w.Hatch(new[] { outer, hole }, DxfHatchPattern.Ansi31(), new DxfStyle("HATCH"));
        w.Hatch(new[] { outer }, DxfHatchPattern.Solid);
        w.Hatch(new[] { outer }, DxfHatchPattern.UserLines(30, 2));
        var text = w.ToDxfString();
        Assert.True(text.Contains("ANSI31") && text.Contains("_USER") && text.Contains("SOLID"));
        var segs = w.ClipPatternLines(new List<List<Vec2d>> { outer.ToPolygon(), hole.ToPolygon(0.001) }, DxfHatchPattern.Ansi31());
        Assert.True(segs.Count > 10);
        foreach (var (a, b) in segs)
            for (int i = 1; i < 10; i++)
            {
                var p = Vec2d.Lerp(a, b, i / 10.0);
                Assert.True(p.X > -1e-9 && p.X < 40 + 1e-9 && p.Y > -1e-9 && p.Y < 20 + 1e-9, $"{p} outside");
                Assert.True(Vec2d.Distance(p, new Vec2d(20, 10)) > 5 - 1e-3, $"{p} inside the hole");
            }
        // Spacing of ANSI31 at scale 1 is 3.175 mm perpendicular to the 45° lines.
        var n = Vec2d.FromAngle(MathX.Rad(45)).Perp();
        var offsets = segs.Select(s => Vec2d.Dot(s.A, n)).Select(x => Math.Round(x / 3.175, 6)).Distinct().ToList();
        Assert.True(offsets.All(o => Math.Abs(o - Math.Round(o)) < 1e-6), "lines on the pattern grid");
        // Lines mode in R2000.
        var w2 = new DxfWriter();
        w2.Hatch(new[] { outer, hole }, DxfHatchPattern.Ansi31(2), mode: DxfHatchMode.Lines);
        Assert.False(w2.ToDxfString().Contains("HATCH"));
        Assert.True(DxfReader.Parse(w2.ToDxfString()).Curves.Count > 5);
    }

    /// <summary>The triangles of every SOLID entity in DXF text (the third corner is written as both 12 and 13).</summary>
    private static List<(Vec2d A, Vec2d B, Vec2d C)> SolidTriangles(string dxf)
    {
        var lines = dxf.Replace("\r", "").Split('\n');
        var tris = new List<(Vec2d, Vec2d, Vec2d)>();
        for (int i = 0; i + 1 < lines.Length; i += 2)
        {
            if (lines[i].Trim() != "0" || lines[i + 1].Trim() != "SOLID") continue;
            var c = new Dictionary<int, double>();
            for (int j = i + 2; j + 1 < lines.Length && lines[j].Trim() != "0"; j += 2)
                if (int.Parse(lines[j].Trim()) is var code && code is >= 10 and <= 23 && code % 10 <= 3)
                    c[code] = double.Parse(lines[j + 1].Trim(), System.Globalization.CultureInfo.InvariantCulture);
            tris.Add((new Vec2d(c[10], c[20]), new Vec2d(c[11], c[21]), new Vec2d(c[13], c[23])));
        }
        return tris;
    }

    [Test]
    public static void SolidHatchAsTrianglesFillsIslandsEvenOdd()
    {
        // Two separate squares of the same size, and a frame (square with a square hole) with an island in the hole.
        // Even-odd area: 100 + 100 + (900 − 400) + 100 = 800. Before, the largest loop was the outline and all others
        // holes, so the separate squares and the island were cut out of (or bridged into) the frame.
        var loops = new[]
        {
            Loop2d.Rectangle(new Vec2d(0, 0), new Vec2d(10, 10)),
            Loop2d.Rectangle(new Vec2d(20, 0), new Vec2d(30, 10)),
            Loop2d.Rectangle(new Vec2d(40, 0), new Vec2d(70, 30)),
            Loop2d.Rectangle(new Vec2d(45, 5), new Vec2d(65, 25)),
            Loop2d.Rectangle(new Vec2d(50, 10), new Vec2d(60, 20)),
        };
        static bool Filled(Vec2d p) =>
            (p.X > 0 && p.X < 10 && p.Y > 0 && p.Y < 10) || (p.X > 20 && p.X < 30 && p.Y > 0 && p.Y < 10)
            || (p.X > 40 && p.X < 70 && p.Y > 0 && p.Y < 30 && !(p.X > 45 && p.X < 65 && p.Y > 5 && p.Y < 25))
            || (p.X > 50 && p.X < 60 && p.Y > 10 && p.Y < 20);
        foreach (var (version, mode) in new[] { (DxfVersion.R12, DxfHatchMode.Entity), (DxfVersion.R2000, DxfHatchMode.Lines) })
        {
            var w = new DxfWriter(version);
            w.Hatch(loops, DxfHatchPattern.Solid, mode: mode);
            var tris = SolidTriangles(w.ToDxfString());
            Assert.True(tris.Count > 0, $"{version}: SOLID triangles");
            double area = 0;
            foreach (var (a, b, c) in tris)
            {
                area += Math.Abs(Vec2d.Cross(b - a, c - a)) * 0.5;
                var centroid = (a + b + c) / 3;
                Assert.True(Filled(centroid), $"{version}: triangle at {centroid} is outside the filled area");
            }
            Assert.Near(800, area, 1e-6, $"{version}: filled area");
        }
        // Loops given in any order and winding nest the same way; touching loops (a hole sharing a corner with its
        // outline) still find their container.
        var nested = Polygon2d.NestEvenOdd(new List<List<Vec2d>>
        {
            new() { new(5, 5), new(5, 8), new(8, 8), new(8, 5) },
            new() { new(0, 0), new(10, 0), new(10, 10), new(0, 10) },
            new() { new(0, 0), new(0, 2), new(2, 2), new(2, 0) },
            new() { new(3, 0), new(4, 0), new(4, 2), new(3, 2) },
        });
        Assert.Equal(1, nested.Count);
        Assert.Equal(3, nested[0].Holes.Count);
        Assert.Near(100, Math.Abs(Polygon2d.SignedArea(nested[0].Outer)), 1e-12);
    }

    [Test]
    public static void NumberFormattingHasNoExponents()
    {
        Assert.Equal("0.0", DxfWriter.FormatNumber(1e-20));
        Assert.Equal("0.00001", DxfWriter.FormatNumber(1e-5));
        Assert.Equal("12.5", DxfWriter.FormatNumber(12.5));
        Assert.Equal("3.0", DxfWriter.FormatNumber(3));
        Assert.Equal("-0.25", DxfWriter.FormatNumber(-0.25));
        Assert.Equal(0.1 + 0.2, double.Parse(DxfWriter.FormatNumber(0.1 + 0.2), System.Globalization.CultureInfo.InvariantCulture));
        Assert.Throws<ArgumentException>(() => DxfWriter.FormatNumber(double.NaN));
    }

    /// <summary>
    /// Writes a sample of everything the writer can produce to $TARAZEDCAD_DXF_AUDIT_DIR (when set) so it can be checked with
    /// ezdxf's auditor (see make_dxf_tests.py's companion audit step in the DXF notes).
    /// </summary>
    [Test]
    public static void WritesAuditSamples()
    {
        var dir = Environment.GetEnvironmentVariable("TARAZEDCAD_DXF_AUDIT_DIR");
        foreach (var version in new[] { DxfVersion.R2000, DxfVersion.R12 })
        {
            var w = new DxfWriter(version);
            w.AddLayer("VISIBLE", DxfColors.White, lineweight: DxfLineweights.W050);
            w.AddLayer("HIDDEN", DxfColors.Yellow, DxfLinetypes.Hidden, DxfLineweights.W025);
            w.AddLayer("CENTER", DxfColors.Cyan, DxfLinetypes.Center, DxfLineweights.W018);
            w.AddLayer("PHANTOM", DxfColors.Magenta, DxfLinetypes.Phantom);
            w.AddLayer("DASHED", DxfColors.Green, DxfLinetypes.Dashed);
            w.AddLayer("HATCH", DxfColors.Gray, lineweight: DxfLineweights.W013);
            w.AddLayer("TEXT", DxfColors.White);
            w.AddLayer("BEND", DxfColors.Blue, DxfLinetypes.Dashed2, plot: false);
            w.Current = DxfStyle.OnLayer("VISIBLE");
            foreach (var c in SampleCurves()) w.Curve(c);
            w.Loop(Loop2d.Rectangle(new Vec2d(-50, -50), new Vec2d(-10, -20)), asPolyline: true);
            w.Line(new Vec2d(-60, -35), new Vec2d(0, -35), DxfStyle.OnLayer("CENTER"));
            w.Line(new Vec2d(-50, -45), new Vec2d(-10, -45), DxfStyle.OnLayer("HIDDEN"));
            w.Line(new Vec2d(-50, -48), new Vec2d(-10, -48), DxfStyle.OnLayer("PHANTOM"));
            w.Line(new Vec2d(-50, -15), new Vec2d(-10, -15), DxfStyle.OnLayer("BEND"));
            w.Point(new Vec2d(-30, -30));
            w.Hatch(new[] { Loop2d.Rectangle(new Vec2d(-100, 0), new Vec2d(-60, 30)), Loop2d.Circle(new Vec2d(-80, 15), 6) }, DxfHatchPattern.Ansi31(), DxfStyle.OnLayer("HATCH"));
            w.Hatch(new[] { new Loop2d(new LineSeg2d(new Vec2d(-100, 40), new Vec2d(-60, 40)), new ArcSeg2d(new Vec2d(-80, 40), 20, 0, Math.PI)) }, DxfHatchPattern.Solid, DxfStyle.OnLayer("HATCH"));
            w.Hatch(new[] { Loop2d.Rectangle(new Vec2d(-100, -40), new Vec2d(-60, -10)) }, DxfHatchPattern.Ansi37(0.5, 15), DxfStyle.OnLayer("HATCH"));
            w.Hatch(new[] { Loop2d.Rectangle(new Vec2d(-150, -40), new Vec2d(-110, -10)) }, DxfHatchPattern.UserLines(60, 2.5), DxfStyle.OnLayer("HATCH"));
            foreach (DxfTextAlign a in Enum.GetValues<DxfTextAlign>()) w.Text(new Vec2d(150, (int)a * 6), $"{a} Ø10 45°", 2.5, (int)a * 0.1, a, DxfStyle.OnLayer("TEXT"));
            w.Solid(new Vec2d(0, -60), new Vec2d(5, -58), new Vec2d(5, -62));
            w.Solid(new Vec2d(10, -60), new Vec2d(15, -60), new Vec2d(15, -55), new Vec2d(10, -55));
            w.BeginBlock("TITLE", Vec2d.Zero);
            w.Loop(Loop2d.Rectangle(Vec2d.Zero, new Vec2d(180, 40)), DxfStyle.OnLayer("VISIBLE"), asPolyline: true);
            w.Text(new Vec2d(5, 30), "TarazedCad", 5, style: DxfStyle.OnLayer("TEXT"));
            w.EndBlock();
            w.Insert("TITLE", new Vec2d(200, -100));
            w.Insert("TITLE", new Vec2d(200, -160), -1, 1, 0.2);
            var text = w.ToDxfString();
            Assert.True(DxfReader.Parse(text).Curves.Count > 20);
            if (!string.IsNullOrEmpty(dir)) File.WriteAllText(Path.Combine(dir, $"writer_{version}.dxf"), text);
        }
    }
}
