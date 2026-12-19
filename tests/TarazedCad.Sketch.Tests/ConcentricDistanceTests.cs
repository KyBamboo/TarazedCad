using TarazedCad.Geometry;
using TarazedCad.Mathematics;
using TarazedCad.Sketching;
using TarazedCad.Testing;

/// <summary>
/// A distance dimension between two concentric circles or arcs (a ring, a tube wall) is the radial gap between them,
/// as in Fusion; non-concentric circles keep the centre-to-centre distance.
/// </summary>
public static class ConcentricDistanceTests
{
    [Test]
    public static void GapBetweenConcentricCirclesDrivesTheOuterOne()
    {
        var m = new SketchModel();
        var centre = m.AddPoint(new Vec2d(5, 5));
        var inner = m.AddCircle(centre, 10);
        var outer = m.AddCircle(centre, 18);
        Assert.Near(8, m.MeasureNew(SkConstraintType.Distance, inner, outer), 1e-12, "measured as the gap");
        Assert.True(m.AreConcentric(inner, outer));
        m.AddConstraint(SkConstraintType.Diameter, inner);
        var gap = m.AddDimension(SkConstraintType.Distance, "3 mm", inner, outer);
        Assert.True(m.Solve().Ok);
        Assert.Near(10, m.Curve(inner).Radius, 1e-7, "the dimensioned inner circle stays");
        Assert.Near(13, m.Curve(outer).Radius, 1e-7, "outer = inner + gap");
        // Changing the gap again, and picking the circles the other way round, keeps the larger one outside.
        m.Constraint(gap).Expression = "5 mm";
        Assert.True(m.Solve().Ok);
        Assert.Near(15, m.Curve(outer).Radius, 1e-7);
        var m2 = new SketchModel();
        var c2 = m2.AddPoint(Vec2d.Zero);
        var a = m2.AddCircle(c2, 4); var b = m2.AddCircle(c2, 9);
        m2.AddConstraint(SkConstraintType.Diameter, b);
        m2.AddDimension(SkConstraintType.Distance, "2 mm", b, a);
        Assert.True(m2.Solve().Ok);
        Assert.Near(7, m2.Curve(a).Radius, 1e-7, "outer fixed: inner = outer − gap");
    }

    [Test]
    public static void SeparateCentresThatCoincideCountAsConcentric()
    {
        // Two circles drawn about the same spot without sharing a centre point (e.g. made coincident by a constraint).
        var m = new SketchModel();
        var a = m.AddCircle(new Vec2d(0, 0), 6);
        var b = m.AddCircle(new Vec2d(0, 0), 10);
        Assert.True(m.AreConcentric(a, b));
        Assert.Near(4, m.MeasureNew(SkConstraintType.Distance, a, b), 1e-12);
        // Concentric arcs work too (arc radius = centre to start point).
        var arcs = new SketchModel();
        var ctr = arcs.AddPoint(Vec2d.Zero);
        var s1 = arcs.AddPoint(new Vec2d(5, 0)); var e1 = arcs.AddPoint(new Vec2d(0, 5));
        var s2 = arcs.AddPoint(new Vec2d(8, 0)); var e2 = arcs.AddPoint(new Vec2d(0, 8));
        var arc1 = arcs.AddArc(ctr, s1, e1); var arc2 = arcs.AddArc(ctr, s2, e2);
        Assert.Near(3, arcs.MeasureNew(SkConstraintType.Distance, arc1, arc2), 1e-12);
        arcs.AddDimension(SkConstraintType.Distance, "4 mm", arc1, arc2);
        arcs.AddConstraint(SkConstraintType.Radius, arc1);
        Assert.True(arcs.Solve().Ok);
        Assert.Near(9, arcs.CurveRadius(arcs.Curve(arc2)), 1e-7);
    }

    [Test]
    public static void NonConcentricCirclesMeasureCentreToCentre()
    {
        var m = new SketchModel();
        var a = m.AddCircle(new Vec2d(0, 0), 5);
        var b = m.AddCircle(new Vec2d(30, 40), 12);
        Assert.False(m.AreConcentric(a, b));
        Assert.Near(50, m.MeasureNew(SkConstraintType.Distance, a, b), 1e-12);
        m.AddDimension(SkConstraintType.Distance, "60 mm", a, b);
        Assert.True(m.Solve().Ok);
        Assert.Near(60, Vec2d.Distance(m.Point(m.Curve(a).PointIds[0]).Position, m.Point(m.Curve(b).PointIds[0]).Position), 1e-7);
        Assert.Near(5, m.Curve(a).Radius, 1e-9); Assert.Near(12, m.Curve(b).Radius, 1e-9);
    }

    [Test]
    public static void TheGapIsDrawnBetweenTheTwoCircles()
    {
        var m = new SketchModel();
        var centre = m.AddPoint(new Vec2d(0, 0));
        var inner = m.AddCircle(centre, 10);
        var outer = m.AddCircle(centre, 15);
        var dim = m.Constraint(m.AddDimension(SkConstraintType.Distance, "5 mm", inner, outer));
        var lay = m.LayoutDimension(dim, 0.1);
        Assert.Equal(2, lay.Arrows.Count);
        var r = lay.Arrows.Select(t => t.Tip.Length).OrderBy(x => x).ToArray();
        Assert.Near(10, r[0], 1e-9, "one arrow on the inner circle");
        Assert.Near(15, r[1], 1e-9, "one on the outer circle");
    }
}
