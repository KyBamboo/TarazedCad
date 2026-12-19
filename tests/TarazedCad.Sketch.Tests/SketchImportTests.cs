using System.Diagnostics;
using TarazedCad.Dxf;
using TarazedCad.Geometry;
using TarazedCad.Mathematics;
using TarazedCad.Sketching;
using TarazedCad.Testing;

/// <summary>Control-point (NURBS) sketch splines and <see cref="SketchImporter"/>.</summary>
public static class SketchImportTests
{
    private static readonly double R2 = Math.Sqrt(0.5);

    private static SplineSeg2d Cubic() => new(new List<Vec2d> { new(0, 0), new(10, 20), new(30, -5), new(40, 15), new(55, 0) }, 3,
        new List<double> { 0, 0, 0, 0, 0.4, 1, 1, 1, 1 });

    private static SplineSeg2d Rational() => new(new List<Vec2d> { new(60, 0), new(60, 10), new(50, 10), new(40, 25) }, 2,
        new List<double> { 0, 0, 0, 0.5, 1, 1, 1 }, new List<double> { 1, R2, 1, 2 });

    private static double MaxDiff(Curve2d a, Curve2d b, int n = 60)
    {
        double worst = 0;
        for (int i = 0; i <= n; i++) worst = Math.Max(worst, Vec2d.Distance(a.PointAt(i / (double)n), b.PointAt(i / (double)n)));
        return worst;
    }

    // ------------------------------------------------------------------ NURBS splines

    [Test]
    public static void ControlPointSplineIsExactAndSurvivesJsonAndClone()
    {
        var m = new SketchModel();
        var a = m.AddControlPointSpline(Cubic());
        var b = m.AddControlPointSpline(Rational());
        Assert.True(MaxDiff(Cubic(), m.ToCurve2d(a)) < 1e-12);
        Assert.True(MaxDiff(Rational(), m.ToCurve2d(b)) < 1e-12);
        Assert.Equal(5, m.Curve(a).PointIds.Count);
        Assert.Equal(m.Curve(a).StartPointId, m.Curve(a).PointIds[0]);
        var back = SketchModel.FromJson(m.ToJson());
        Assert.True(MaxDiff(Rational(), back.ToCurve2d(b)) < 1e-12);
        Assert.Equal(4, back.Curve(b).Nurbs!.Weights.Count);
        Assert.True(MaxDiff(Cubic(), m.Clone().ToCurve2d(a)) < 1e-12);
        // Fit-point splines are unchanged and serialise without a Nurbs member.
        var f = m.AddSpline(new List<Vec2d> { new(0, 50), new(10, 60), new(20, 50) });
        Assert.Null(m.Curve(f).Nurbs);
        Assert.False(new SketchModel { Curves = { m.Curve(f) } }.ToJson().Contains("Nurbs"));
        Assert.Throws<ArgumentException>(() => m.AddControlPointSpline(new List<int> { m.Curve(a).PointIds[0], m.Curve(a).PointIds[1] }, 3, new double[] { 0, 0, 0, 0, 1, 1 }));
    }

    [Test]
    public static void SolverHandlesPointOnAndTangentToControlPointSplines()
    {
        var m = new SketchModel();
        var s = m.AddControlPointSpline(Rational());
        m.AddConstraint(SkConstraintType.Fix, s);
        var p = m.AddPoint(new Vec2d(52, 4));
        m.AddConstraint(SkConstraintType.PointOnCurve, p, s);
        var r = m.Solve();
        Assert.True(r.Ok, r.ToString());
        var dist = DxfGeometry.DistanceTo(m.ToCurve2d(s), m.Point(p).Position);
        Assert.True(dist < 1e-7, $"point {dist:G3} off the spline");
        // A line sharing the spline's start becomes tangent to it.
        var m2 = new SketchModel();
        var s2 = m2.AddControlPointSpline(Cubic());
        var start = m2.Curve(s2).StartPointId;
        var line = m2.AddLine(start, m2.AddPoint(new Vec2d(-10, 3)));
        m2.AddConstraint(SkConstraintType.Tangent, line, s2);
        var r2 = m2.Solve();
        Assert.True(r2.Ok, r2.ToString());
        var sp = (SplineSeg2d)m2.ToCurve2d(s2);
        var l = (LineSeg2d)m2.ToCurve2d(line);
        var cross = Vec2d.Cross((l.B - l.A).Normalized(), sp.TangentAt(0));
        Assert.True(Math.Abs(cross) < 1e-6, $"not tangent: {cross}");
    }

    [Test]
    public static void BreakTrimAndMirrorKeepControlPointSplinesExact()
    {
        var m = new SketchModel();
        var s = m.AddControlPointSpline(Cubic());
        var original = (SplineSeg2d)m.ToCurve2d(s);
        m.AddLine(new Vec2d(20, -20), new Vec2d(20, 30));
        var pieces = m.Break(s, new Vec2d(10, 10));
        Assert.Equal(2, pieces.Count);
        foreach (var id in pieces)
        {
            var c = m.Curve(id);
            Assert.NotNull(c.Nurbs);
            var g = m.ToCurve2d(id);
            for (int i = 0; i <= 20; i++) Assert.True(DxfGeometry.DistanceTo(original, g.PointAt(i / 20.0)) < 1e-9, "piece lies on the original");
        }
        Assert.Near(original.Length, pieces.Sum(id => m.ToCurve2d(id).Length), 1e-3); // Length is polyline-approximated
        // The pieces share the cut point.
        Assert.Equal(m.Curve(pieces[0]).EndPointId, m.Curve(pieces[1]).StartPointId);
        // Mirror about a vertical line.
        var axis = m.AddLine(new Vec2d(100, -50), new Vec2d(100, 50), true);
        var copies = m.Mirror(pieces, axis);
        var mirrored = m.ToCurve2d(copies[0]);
        var src = m.ToCurve2d(pieces[0]);
        for (int i = 0; i <= 10; i++)
        {
            var q = src.PointAt(i / 10.0);
            Assert.True(mirrored.PointAt(i / 10.0).ApproxEquals(new Vec2d(200 - q.X, q.Y), 1e-9));
        }
        // Trim a closed rational spline at two crossings.
        var m3 = new SketchModel();
        var closed = DxfGeometry.Periodic(new List<Vec2d> { new(0, 0), new(20, 5), new(15, 25), new(-5, 20) }, 3, new double[] { 0, 1, 2, 3, 4 }, null);
        var cs = m3.AddControlPointSpline(closed);
        Assert.Equal(m3.Curve(cs).PointIds[0], m3.Curve(cs).PointIds[^1]);
        m3.AddLine(new Vec2d(7, -10), new Vec2d(7, 40));
        Assert.True(m3.Trim(cs, new Vec2d(15, 12)));
        var left = m3.Curves.Single(c => c.Type == SkCurveType.Spline);
        Assert.NotNull(left.Nurbs);
        var lg = m3.ToCurve2d(left);
        for (int i = 0; i <= 20; i++) Assert.True(DxfGeometry.DistanceTo(closed, lg.PointAt(i / 20.0)) < 1e-8);
        Assert.True(lg.Bounds().Max.X < 7 + 1e-6, "the right part was trimmed away");
    }

    // ------------------------------------------------------------------ importer

    private static SketchImportCurve C(Curve2d c, bool construction = false) => new() { Curve = c, Construction = construction };

    [Test]
    public static void ImportJoinsGapsAndClosesProfiles()
    {
        // Plate 100 × 60 with rounded corners as separate entities with small gaps, plus a hole.
        double g = 0.004, r = 5;
        var curves = new List<SketchImportCurve>
        {
            C(new LineSeg2d(new Vec2d(r, 0), new Vec2d(100 - r - g, 0))),
            C(new ArcSeg2d(new Vec2d(100 - r, r), r, -Math.PI / 2, Math.PI / 2)),
            C(new LineSeg2d(new Vec2d(100, r + g), new Vec2d(100, 60 - r))),
            C(new ArcSeg2d(new Vec2d(100 - r, 60 - r), r, 0, Math.PI / 2)),
            C(new LineSeg2d(new Vec2d(100 - r, 60), new Vec2d(r + g, 60))),
            C(new ArcSeg2d(new Vec2d(r, 60 - r), r, Math.PI, -Math.PI / 2)),          // clockwise in the file
            C(new LineSeg2d(new Vec2d(0, 60 - r - g), new Vec2d(0, r))),
            C(new ArcSeg2d(new Vec2d(r, r), r, Math.PI, Math.PI / 2)),
            C(new CircleSeg2d(new Vec2d(50, 30), 8)),
            C(new CircleSeg2d(new Vec2d(50, 30), 8)),                                   // duplicate
            C(new LineSeg2d(new Vec2d(0, 30), new Vec2d(100, 30)), construction: true),
        };
        var m = new SketchModel();
        var res = SketchImporter.Import(m, curves, new[] { new Vec2d(50, 30), new Vec2d(20, 20) }, new SketchImportOptions { JoinTolerance = 0.01 });
        Assert.Equal(10, res.CurveIds.Count, res.ToString());
        Assert.Equal(2, res.Duplicates, "duplicate circle and the point on its centre");
        Assert.Equal(16, res.JoinedEnds);
        Assert.Equal(2, res.OpenEnds, "only the construction line's ends");
        Assert.Equal(1, res.PointIds.Count);
        // Joined ends are shared points; arcs keep their radius and stay consistent.
        var solve = m.Solve();
        Assert.True(solve.Ok && solve.Residual < 1e-9, solve.ToString());
        foreach (var arc in m.Curves.Where(c => c.Type == SkCurveType.Arc)) Assert.Near(r, m.CurveRadius(arc), 1e-12);
        var regions = m.FindRegions();
        Assert.Equal(2, regions.Count);
        var plate = regions.Single(x => x.Holes.Count == 1);
        Assert.Near(100 * 60 - (4 - Math.PI) * r * r - Math.PI * 64, plate.Area(1e-5), 0.05);
        Assert.True(m.Curves.Single(c => c.Type == SkCurveType.Line && c.Construction).Construction);
    }

    [Test]
    public static void FineTessellationIsNotCollapsedByTheTolerance()
    {
        // A circle drawn as 2000 tiny segments (0.0157 mm each) imported with a 0.05 mm tolerance.
        var pts = Enumerable.Range(0, 2000).Select(i => Vec2d.FromAngle(i * MathX.TwoPi / 2000, 5)).ToList();
        var curves = Enumerable.Range(0, 2000).Select(i => C(new LineSeg2d(pts[i], pts[(i + 1) % 2000]))).ToList();
        var m = new SketchModel();
        var res = SketchImporter.Import(m, curves, null, new SketchImportOptions { JoinTolerance = 0.05 });
        Assert.Equal(2000, res.CurveIds.Count, res.ToString());
        Assert.Equal(0, res.Degenerate);
        Assert.Equal(2000, m.Points.Count);
        var regions = m.FindRegions();
        Assert.Equal(1, regions.Count);
        Assert.Near(Math.PI * 25, regions[0].Area(1e-4), 0.01);
    }

    [Test]
    public static void ConstrainModeAddsOneCoincidentPerJoinAndSolves()
    {
        var curves = new List<SketchImportCurve>
        {
            C(new LineSeg2d(new Vec2d(0, 0), new Vec2d(10, 0))),
            C(new LineSeg2d(new Vec2d(10.001, 0), new Vec2d(10, 10))),
            C(new LineSeg2d(new Vec2d(10, 10), new Vec2d(0, 0))),
            C(new LineSeg2d(new Vec2d(10, 10), new Vec2d(20, 10))),   // three ends meet at (10, 10)
        };
        var m = new SketchModel();
        var res = SketchImporter.Import(m, curves, null, new SketchImportOptions { Join = SketchJoinMode.Constrain });
        Assert.Equal(1 + 1 + 2, res.CoincidentConstraints);
        Assert.Equal(8, m.Points.Count);
        var s = m.Solve();
        Assert.True(s.Ok && s.ConflictingConstraints.Count == 0, s.ToString());
        Assert.False(m.WouldOverConstrain(SkConstraintType.Horizontal, res.CurveIds[0]));
        Assert.Equal(1, m.FindRegions().Count);
    }

    [Test]
    public static void SplinesBecomeFitControlArcOrLines()
    {
        var fit = new List<Vec2d> { new(0, 0), new(10, 8), new(20, 2), new(30, 9) };
        var ours = SplineSeg2d.Interpolate(fit);
        var quarter = new SplineSeg2d(new List<Vec2d> { new(10, 0), new(10, 10), new(0, 10) }, 2, new List<double> { 0, 0, 0, 1, 1, 1 }, new List<double> { 1, R2, 1 });
        var linear = new SplineSeg2d(new List<Vec2d> { new(0, 40), new(5, 45), new(10, 40) }, 1);
        var cad = DxfGeometry.CadFitSpline(fit);
        var m = new SketchModel();
        var res = SketchImporter.Import(m, new List<SketchImportCurve>
        {
            new() { Curve = ours, FitPoints = fit },                 // our own interpolation: stays a fit-point spline
            new() { Curve = cad.Transformed(p => p + new Vec2d(0, 20)), FitPoints = fit.Select(p => p + new Vec2d(0, 20)).ToList() },
            C(quarter), C(linear), C(Cubic().Transformed(p => p + new Vec2d(0, 60))),
        });
        Assert.Equal(1, res.FitPointSplines);
        Assert.Equal(2, res.ControlPointSplines, "CAD fit spline differs from the sketch interpolation → exact control points");
        Assert.Equal(2, res.SimplifiedSplines);
        Assert.Equal(1, m.Curves.Count(c => c.Type == SkCurveType.Arc));
        Assert.Equal(2, m.Curves.Count(c => c.Type == SkCurveType.Line));
        var fitCurve = m.Curves.Single(c => c.Type == SkCurveType.Spline && c.Nurbs == null);
        Assert.True(MaxDiff(ours, m.ToCurve2d(fitCurve)) < 1e-9);
        var cadCurve = m.ToCurve2d(m.Curves.First(c => c.Nurbs != null));
        Assert.True(DxfGeometry.Deviation(cad.Transformed(p => p + new Vec2d(0, 20)), cadCurve) < 1e-9);
    }

    [Test]
    public static void ThousandsOfEntitiesImportFast()
    {
        var curves = new List<SketchImportCurve>();
        for (int i = 0; i < 2500; i++)
        {
            var o = new Vec2d(i % 50 * 12, i / 50 * 12);
            curves.Add(C(new LineSeg2d(o, o + new Vec2d(8, 0))));
            curves.Add(C(new ArcSeg2d(o + new Vec2d(8, 2), 2, -Math.PI / 2, Math.PI)));
            curves.Add(C(new LineSeg2d(o + new Vec2d(8, 4), o)));
            curves.Add(C(new CircleSeg2d(o + new Vec2d(4, 8), 1.5)));
        }
        var m = new SketchModel();
        var sw = Stopwatch.StartNew();
        var res = SketchImporter.Import(m, curves);
        var import = sw.ElapsedMilliseconds;
        Assert.Equal(10000, res.CurveIds.Count);
        Assert.True(import < 2000, $"import took {import} ms");
        sw.Restart();
        var solve = m.Solve();
        var solveMs = sw.ElapsedMilliseconds;
        sw.Restart();
        var regions = m.FindRegions();
        var regionMs = sw.ElapsedMilliseconds;
        Assert.True(solve.Ok, solve.ToString());
        Assert.Equal(5000, regions.Count);
        Console.WriteLine($"       10000 curves: import {import} ms, solve {solveMs} ms, regions {regionMs} ms");
    }
}
