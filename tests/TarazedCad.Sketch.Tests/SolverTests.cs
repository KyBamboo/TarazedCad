using TarazedCad.Geometry;
using TarazedCad.Mathematics;
using TarazedCad.Sketching;
using TarazedCad.Testing;

public static class SolverTests
{
    private static Vec2d P(SketchModel m, int id) => m.Point(id).Position;
    private static (int A, int B) Ends(SketchModel m, int line) => (m.Curve(line).PointIds[0], m.Curve(line).PointIds[1]);

    [Test]
    public static void FreeLineHasFourDof()
    {
        var m = new SketchModel();
        m.AddLine(new Vec2d(0, 0), new Vec2d(10, 1));
        var r = m.Solve();
        Assert.Equal(SolveStatus.UnderConstrained, r.Status);
        Assert.Equal(4, r.DegreesOfFreedom);
    }

    [Test]
    public static void RectangleFullyConstrained()
    {
        var m = new SketchModel();
        var lines = m.AddRectangle(new Vec2d(1, 2), new Vec2d(31, 22));
        var p0 = m.Curve(lines[0]).PointIds[0];
        m.Point(p0).Fixed = true;
        m.AddDimension(SkConstraintType.Distance, "40 mm", lines[0]);
        m.AddDimension(SkConstraintType.Distance, "25 mm", lines[1]);
        var r = m.Solve();
        Assert.Equal(SolveStatus.Solved, r.Status, r.ToString());
        Assert.Equal(0, r.DegreesOfFreedom);
        var (a, b) = Ends(m, lines[0]);
        Assert.Near(40, Vec2d.Distance(P(m, a), P(m, b)), 1e-7);
        var (c, d) = Ends(m, lines[1]);
        Assert.Near(25, Vec2d.Distance(P(m, c), P(m, d)), 1e-7);
        foreach (var l in lines) Assert.True(r.FullyConstrainedEntities.Contains(l));
        var regions = m.FindRegions();
        Assert.Equal(1, regions.Count);
        Assert.Near(1000, regions[0].Area(), 1e-6);
    }

    [Test]
    public static void ExpressionCallbackDrivesDimension()
    {
        var m = new SketchModel();
        var l = m.AddLine(new Vec2d(0, 0), new Vec2d(10, 0));
        var dim = m.AddDimension(SkConstraintType.Distance, "width*2", l);
        m.Solve(c => c.Id == dim ? 37.5 : c.Value);
        var (a, b) = Ends(m, l);
        Assert.Near(37.5, Vec2d.Distance(P(m, a), P(m, b)), 1e-8);
        Assert.Near(37.5, m.Constraint(dim).Value, 1e-12);
    }

    [Test]
    public static void ConflictingDimensionsAreIsolated()
    {
        var m = new SketchModel();
        var l = m.AddLine(new Vec2d(0, 0), new Vec2d(10, 0));
        var d1 = m.AddDimension(SkConstraintType.Distance, "20 mm", l);
        var d2 = m.AddDimension(SkConstraintType.Distance, "30 mm", l);
        var r = m.Solve();
        Assert.Equal(SolveStatus.OverConstrained, r.Status, r.ToString());
        Assert.True(r.ConflictingConstraints.Contains(d2));
        Assert.True(r.ConflictingConstraints.Contains(d1));
        var (a, b) = Ends(m, l);
        Assert.Near(20, Vec2d.Distance(P(m, a), P(m, b)), 1e-7, "older dimension wins");
    }

    [Test]
    public static void ImpossibleTriangleIsInconsistent()
    {
        var m = new SketchModel();
        var p0 = m.AddPoint(new Vec2d(0, 0)); var p1 = m.AddPoint(new Vec2d(10, 0)); var p2 = m.AddPoint(new Vec2d(5, 5));
        var a = m.AddLine(p0, p1); var b = m.AddLine(p1, p2); var c = m.AddLine(p2, p0);
        m.AddDimension(SkConstraintType.Distance, "1 mm", a);
        m.AddDimension(SkConstraintType.Distance, "1 mm", b);
        var bad = m.AddDimension(SkConstraintType.Distance, "10 mm", c);
        var r = m.Solve();
        Assert.Equal(SolveStatus.Inconsistent, r.Status, r.ToString());
        Assert.True(r.ConflictingConstraints.Contains(bad), r.ToString());
    }

    [Test]
    public static void RedundantConstraintIsDetected()
    {
        var m = new SketchModel();
        var lines = m.AddRectangle(new Vec2d(0, 0), new Vec2d(10, 5));
        // Bottom and top are horizontal already, the sides vertical ⇒ the top is parallel to the bottom.
        Assert.True(m.WouldOverConstrain(SkConstraintType.Parallel, lines[0], lines[2]));
        Assert.False(m.WouldOverConstrain(SkConstraintType.Distance, lines[0]));
        m.AddDimension(SkConstraintType.Distance, "10 mm", lines[0]);
        Assert.True(m.WouldOverConstrain(SkConstraintType.Distance, lines[2]), "equal opposite side is implied");
    }

    [Test]
    public static void TangentArcAndLineKeepsSide()
    {
        var m = new SketchModel();
        var l = m.AddLine(new Vec2d(0, 0), new Vec2d(20, 0));
        var circ = m.AddCircle(new Vec2d(10, 6), 4);
        m.AddConstraint(SkConstraintType.Tangent, l, circ);
        var r = m.Solve();
        Assert.True(r.Ok, r.ToString());
        var c = m.Curve(circ);
        var line = (LineSeg2d)m.ToCurve2d(l);
        var sd = Vec2d.Cross((line.B - line.A).Normalized(), P(m, c.PointIds[0]) - line.A);
        Assert.Near(c.Radius, sd, 1e-7, "centre stays on the left of the line at distance r");
    }

    [Test]
    public static void SlotHasFiveDof()
    {
        var m = new SketchModel();
        m.AddSlot(new Vec2d(0, 0), new Vec2d(30, 0), 10);
        var r = m.Solve();
        Assert.True(r.Ok, r.ToString());
        Assert.Equal(5, r.DegreesOfFreedom);
        var regions = m.FindRegions();
        Assert.Equal(1, regions.Count);
        Assert.Near(30 * 10 + Math.PI * 25, regions[0].Area(1e-4), 0.05);
    }

    [Test]
    public static void PolygonSolvesWithFourDof()
    {
        var m = new SketchModel();
        m.AddPolygon(new Vec2d(0, 0), new Vec2d(10, 0), 6);
        var r = m.Solve();
        Assert.True(r.Ok, r.ToString());
        Assert.Equal(4, r.DegreesOfFreedom);
        var m2 = new SketchModel();
        m2.AddPolygon(new Vec2d(0, 0), new Vec2d(10, 0), 5, inscribed: false);
        var r2 = m2.Solve();
        Assert.True(r2.Ok, r2.ToString());
        Assert.Equal(4, r2.DegreesOfFreedom);
    }

    [Test]
    public static void DragMovesUnconstrainedPoint()
    {
        var m = new SketchModel();
        var l = m.AddLine(new Vec2d(0, 0), new Vec2d(10, 0));
        m.AddConstraint(SkConstraintType.Horizontal, l);
        var (a, b) = Ends(m, l);
        m.Point(a).Fixed = true;
        var r = m.Drag(b, new Vec2d(10, 0), new Vec2d(15, 3));
        Assert.True(r.Ok, r.ToString());
        Assert.Near(15, P(m, b).X, 1e-6);
        Assert.Near(0, P(m, b).Y, 1e-7, "horizontal kept");
    }

    [Test]
    public static void DragFullyConstrainedPointDoesNotMove()
    {
        var m = new SketchModel();
        var l = m.AddLine(new Vec2d(0, 0), new Vec2d(10, 0));
        var (a, b) = Ends(m, l);
        m.Point(a).Fixed = true;
        m.AddConstraint(SkConstraintType.Horizontal, l);
        m.AddDimension(SkConstraintType.Distance, "10 mm", l);
        m.Drag(b, new Vec2d(10, 0), new Vec2d(14, 4));
        Assert.True(P(m, b).ApproxEquals(new Vec2d(10, 0), 1e-6), P(m, b).ToString());
        Assert.True(m.AnalyzeStatus().FullyConstrainedEntities.Contains(l));
    }

    [Test]
    public static void AngleAndPerpendicular()
    {
        var m = new SketchModel();
        var o = m.AddPoint(new Vec2d(0, 0), true);
        var pa = m.AddPoint(new Vec2d(10, 1)); var pb = m.AddPoint(new Vec2d(2, 9));
        var a = m.AddLine(o, pa); var b = m.AddLine(o, pb);
        m.AddConstraint(SkConstraintType.Horizontal, a);
        m.AddDimension(SkConstraintType.Angle, "60 deg", a, b);
        var r = m.Solve();
        Assert.True(r.Ok, r.ToString());
        var d = P(m, pb);
        Assert.Near(60, MathX.Deg(Math.Atan2(d.Y, d.X)), 1e-6);
        var m2 = new SketchModel();
        var l1 = m2.AddLine(new Vec2d(0, 0), new Vec2d(10, 1));
        var l2 = m2.AddLine(new Vec2d(0, 0), new Vec2d(1, 10));
        m2.AddConstraint(SkConstraintType.Perpendicular, l1, l2);
        Assert.True(m2.Solve().Ok);
        var c1 = m2.ToCurve2d(l1) as LineSeg2d; var c2 = m2.ToCurve2d(l2) as LineSeg2d;
        Assert.Near(0, Vec2d.Dot((c1!.B - c1.A).Normalized(), (c2!.B - c2.A).Normalized()), 1e-9);
    }

    [Test]
    public static void SymmetricMidpointConcentricEqual()
    {
        var m = new SketchModel();
        var axis = m.AddLine(new Vec2d(0, -10), new Vec2d(0.5, 10), true);
        var p1 = m.AddPoint(new Vec2d(-5, 2)); var p2 = m.AddPoint(new Vec2d(6, 3));
        m.AddConstraint(SkConstraintType.Symmetric, p1, p2, axis);
        var c1 = m.AddCircle(new Vec2d(20, 0), 3); var c2 = m.AddCircle(new Vec2d(21, 1), 5);
        m.AddConstraint(SkConstraintType.Concentric, c1, c2);
        var c3 = m.AddCircle(new Vec2d(40, 0), 2);
        m.AddConstraint(SkConstraintType.Equal, c1, c3);
        var l = m.AddLine(new Vec2d(0, 20), new Vec2d(10, 22));
        var mp = m.AddPoint(new Vec2d(4, 23));
        m.AddConstraint(SkConstraintType.Midpoint, mp, l);
        var r = m.Solve();
        Assert.True(r.Ok, r.ToString());
        var ax = (LineSeg2d)m.ToCurve2d(axis);
        var mid = (P(m, p1) + P(m, p2)) * 0.5;
        Assert.Near(0, CurveMath.Distance(new LineSeg2d(ax.A - (ax.B - ax.A) * 10, ax.B + (ax.B - ax.A) * 10), mid), 1e-7);
        Assert.True(P(m, m.Curve(c1).PointIds[0]).ApproxEquals(P(m, m.Curve(c2).PointIds[0]), 1e-7));
        Assert.Near(m.Curve(c1).Radius, m.Curve(c3).Radius, 1e-8);
        var (la, lb) = Ends(m, l);
        Assert.True(P(m, mp).ApproxEquals((P(m, la) + P(m, lb)) * 0.5, 1e-7));
    }

    [Test]
    public static void PointOnSplineAndSplineTangent()
    {
        var m = new SketchModel();
        var sp = m.AddSpline(new[] { new Vec2d(0, 0), new Vec2d(10, 5), new Vec2d(20, 0), new Vec2d(30, 4) });
        var p = m.AddPoint(new Vec2d(15, 6));
        m.AddConstraint(SkConstraintType.PointOnCurve, p, sp);
        var start = m.Curve(sp).PointIds[0];
        var ln = m.AddLine(start, m.AddPoint(new Vec2d(-10, 3)));
        m.AddConstraint(SkConstraintType.Tangent, sp, ln);
        var r = m.Solve();
        Assert.True(r.Ok, r.ToString());
        var curve = m.ToCurve2d(sp);
        Assert.True(CurveMath.Distance(curve, P(m, p)) < 1e-6, $"distance {CurveMath.Distance(curve, P(m, p))}");
        var t0 = CurveMath.Deriv(curve, 0).Normalized();
        var line = (LineSeg2d)m.ToCurve2d(ln);
        Assert.Near(0, Vec2d.Cross(t0, (line.B - line.A).Normalized()), 1e-6);
    }

    [Test]
    public static void EllipseTangentToLineAndCircle()
    {
        var m = new SketchModel();
        var e = m.AddEllipse(new Vec2d(0, 0), new Vec2d(10, 0), 5);
        var l = m.AddLine(new Vec2d(-20, 7), new Vec2d(20, 8));
        m.AddConstraint(SkConstraintType.Tangent, l, e);
        var c = m.AddCircle(new Vec2d(18, 0), 4);
        m.AddConstraint(SkConstraintType.Tangent, c, e);
        var r = m.Solve();
        Assert.True(r.Ok, r.ToString());
        var ell = (EllipseSeg2d)m.ToCurve2d(e);
        var line = (LineSeg2d)m.ToCurve2d(l);
        // Tangent line touches: min distance from ellipse samples to the line ≈ 0 and all samples on one side.
        double minD = double.MaxValue; int pos = 0, neg = 0;
        var n = (line.B - line.A).Normalized().Perp();
        for (int i = 0; i < 2000; i++) { var q = ell.PointAt(i / 2000.0); var sd = Vec2d.Dot(q - line.A, n); minD = Math.Min(minD, Math.Abs(sd)); if (sd > 1e-6) pos++; else if (sd < -1e-6) neg++; }
        Assert.True(minD < 1e-3 && (pos == 0 || neg == 0), $"minD={minD} pos={pos} neg={neg}");
        var circ = (CircleSeg2d)m.ToCurve2d(c);
        double minC = double.MaxValue;
        for (int i = 0; i < 4000; i++) minC = Math.Min(minC, Vec2d.Distance(ell.PointAt(i / 4000.0), circ.Center) - circ.Radius);
        Assert.True(Math.Abs(minC) < 1e-3, $"circle gap {minC}");
    }

    [Test]
    public static void ReferenceDimensionMeasures()
    {
        var m = new SketchModel();
        var l = m.AddLine(new Vec2d(0, 0), new Vec2d(3, 4));
        var d = m.AddConstraint(SkConstraintType.Distance, l);
        m.Constraint(d).Driving = false;
        m.Point(m.Curve(l).PointIds[1]).MoveTo(new Vec2d(6, 8));
        m.Solve();
        Assert.Near(10, m.Constraint(d).Value, 1e-12);
    }

    [Test]
    public static void JsonRoundTripPreservesSolve()
    {
        var m = new SketchModel();
        var lines = m.AddRectangle(new Vec2d(0, 0), new Vec2d(10, 5));
        m.AddDimension(SkConstraintType.Distance, "12 mm", lines[0]);
        m.Solve();
        var copy = SketchModel.FromJson(m.ToJson());
        Assert.Equal(m.Points.Count, copy.Points.Count);
        Assert.Equal(m.Constraints.Count, copy.Constraints.Count);
        var r = copy.Solve();
        Assert.True(r.Ok);
        Assert.Equal(m.AnalyzeStatus().DegreesOfFreedom, r.DegreesOfFreedom);
        Assert.True(copy.NextId >= m.NextId);
    }

    [Test]
    public static void LargeSketchSolvesQuickly()
    {
        var m = new SketchModel();
        for (int i = 0; i < 25; i++)
        {
            var lines = m.AddRectangle(new Vec2d(i * 20, 0), new Vec2d(i * 20 + 10 + i * 0.1, 7));
            m.AddDimension(SkConstraintType.Distance, "9 mm", lines[0]);
            m.AddDimension(SkConstraintType.Distance, "6 mm", lines[1]);
        }
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var r = m.Solve();
        Assert.True(r.Ok, r.ToString());
        Assert.Equal(50, r.DegreesOfFreedom);
        Assert.True(sw.ElapsedMilliseconds < 2000, $"{sw.ElapsedMilliseconds} ms");
    }
}
