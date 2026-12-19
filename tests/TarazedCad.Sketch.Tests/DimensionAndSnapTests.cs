using TarazedCad.Geometry;
using TarazedCad.Mathematics;
using TarazedCad.Sketching;
using TarazedCad.Testing;

/// <summary>
/// Sketch-origin and origin-axis snapping through <see cref="SketchModel.Snap"/> / <see cref="SketchModel.Attach"/> (the
/// path every drawing tool takes), dimension label placement (stored in the dimension's frame, display only) and the
/// dimension graphics of <see cref="SketchModel.LayoutDimension"/>: radial arrowheads on the measured arc for 3-point arcs
/// of any orientation, diameters through the centre, linear and angular dimensions following their label.
/// </summary>
public static class DimensionAndSnapTests
{
    // ------------------------------------------------------------------ sketch origin

    [Test]
    public static void OriginSnapAttachesNewPointCoincidentToFixedOrigin()
    {
        var m = new SketchModel();
        var snap = m.Snap(new Vec2d(0.3, -0.2), 1);
        Assert.True(snap.Origin && snap.IsPoint && snap.PointId < 0, $"snap {snap}");
        Assert.True(snap.Position == Vec2d.Zero);
        Assert.Equal(-1, m.FindOriginPoint(), "hovering the origin creates nothing");
        // The line tool: a new start point attached to its snap, a free end point.
        var a = m.AddPoint(snap.Position);
        var con = m.Constraint(m.Attach(a, snap));
        var b = m.AddPoint(new Vec2d(20, 7));
        var line = m.AddLine(a, b);
        var origin = m.FindOriginPoint();
        Assert.Equal(SkConstraintType.Coincident, con.Type);
        Assert.True(origin >= 0 && con.Refs.Contains(a) && con.Refs.Contains(origin), con.ToString());
        var op = m.Point(origin);
        Assert.True(op.Fixed && op.IsReference && op.Position == Vec2d.Zero && m.IsOriginPoint(origin));
        Assert.True(m.Solve().Ok);
        // Dragging the line cannot pull its start off the origin; the free end moves.
        Assert.True(m.Drag(line, new Vec2d(10, 3.5), new Vec2d(25, 20)).Ok);
        Assert.True(m.Point(a).Position.ApproxEquals(Vec2d.Zero, 1e-6), $"start {m.Point(a).Position}");
        Assert.False(m.Point(b).Position.ApproxEquals(new Vec2d(20, 7), 1e-3), "end should have moved");
        Assert.True(m.AnalyzeStatus().FullyConstrainedEntities.Contains(a), "the start is fixed by the origin");
    }

    [Test]
    public static void OriginSnapPrefersARealPointThereAndNeverSharesTheOriginPoint()
    {
        var m = new SketchModel();
        var s0 = m.Snap(new Vec2d(0.1, 0.1), 1);
        var a = m.AddPoint(s0.Position); m.Attach(a, s0);
        var line = m.AddLine(a, m.AddPoint(new Vec2d(10, 0)));
        // A line end now sits on the origin: a chain can close on it (shared point).
        var s1 = m.Snap(new Vec2d(-0.2, 0.1), 1);
        Assert.Equal(a, s1.PointId); Assert.False(s1.Origin);
        // With the line deleted only the origin point is left there: reported as the origin, never as a point to share.
        m.Delete(line);
        var origin = m.FindOriginPoint();
        Assert.True(origin >= 0);
        var s2 = m.Snap(new Vec2d(0.2, 0.2), 1);
        Assert.True(s2.Origin && s2.PointId < 0, $"snap {s2}");
        var p = m.AddPoint(s2.Position); m.Attach(p, s2);
        Assert.Equal(1, m.Points.Count(q => q.IsReference && q.Position == Vec2d.Zero), "the origin point is reused");
        // A window round the origin selects the new point but not the origin.
        var box = Box2d.Empty; box.Add(new Vec2d(-1, -1)); box.Add(new Vec2d(1, 1));
        var picked = m.EntitiesInBox(box, crossing: true).ToList();
        Assert.True(picked.Contains(p) && !picked.Contains(origin), string.Join(",", picked));
        // Away from the origin and from geometry: a free click.
        var free = m.Snap(new Vec2d(30, 30), 1);
        Assert.False(free.IsPoint); Assert.Equal(-1, free.CurveId);
    }

    [Test]
    public static void AxisSnapKeepsPointsOnTheOriginAxes()
    {
        Assert.Null(SketchModel.SnapToAxis(new Vec2d(5, 3), 1));
        Assert.Null(SketchModel.SnapToAxis(new Vec2d(12, 0.4), 1, allowX: false));
        var sx = SketchModel.SnapToAxis(new Vec2d(12, 0.4), 1)!.Value;
        var sy = SketchModel.SnapToAxis(new Vec2d(-0.3, 8), 1)!.Value;
        Assert.True(sx.Axis == SketchAxis.X && sx.Position == new Vec2d(12, 0), sx.ToString());
        Assert.True(sy.Axis == SketchAxis.Y && sy.Position == new Vec2d(0, 8), sy.ToString());
        var m = new SketchModel();
        var p = m.AddPoint(sx.Position); m.Attach(p, sx);
        var q = m.AddPoint(sy.Position); m.Attach(q, sy);
        var line = m.AddLine(p, q);
        Assert.True(m.Drag(line, new Vec2d(6, 4), new Vec2d(20, 25)).Ok);
        Assert.Near(0, m.Point(p).Y, 1e-6, "on the X axis");
        Assert.Near(0, m.Point(q).X, 1e-6, "on the Y axis");
        Assert.True(m.Point(p).X > 12 && m.Point(q).Y > 8, "both slid along their axes");
    }

    // ------------------------------------------------------------------ radial dimensions

    /// <summary>Three-point arcs (start, a point on the arc, end) in every orientation.</summary>
    private static IEnumerable<(string Name, Vec2d Start, Vec2d Mid, Vec2d End)> ThreePointArcs()
    {
        Vec2d P(Vec2d c, double deg, double r) => c + Vec2d.FromAngle(MathX.Rad(deg), r);
        var c1 = new Vec2d(60, 20); var c2 = new Vec2d(-30, 10); var c3 = new Vec2d(5, -5);
        yield return ("CCW left half (bug report)", new Vec2d(60, 65), new Vec2d(15, 20), new Vec2d(60, -25));
        yield return ("CW left half", new Vec2d(60, -25), new Vec2d(15, 20), new Vec2d(60, 65));
        yield return ("CCW across the ±180° seam", P(c2, 150, 25), P(c2, 180, 25), P(c2, 210, 25));
        yield return ("CW across the ±180° seam", P(c2, 210, 25), P(c2, 180, 25), P(c2, 150, 25));
        yield return ("CCW 300°", P(c1, -60, 18), P(c1, 90, 18), P(c1, 240, 18));
        yield return ("CW 300°", P(c1, 240, 18), P(c1, 90, 18), P(c1, -60, 18));
        yield return ("CCW across 0°", P(c3, -40, 12), P(c3, 0, 12), P(c3, 40, 12));
        yield return ("CW small, third quadrant", P(c3, 250, 12), P(c3, 225, 12), P(c3, 200, 12));
    }

    private static bool InSpan(ArcSeg2d arc, double angle, double tol = 1e-9)
    {
        var a0 = arc.Sweep >= 0 ? arc.StartAngle : arc.StartAngle + arc.Sweep;
        var rel = MathX.WrapAngle(angle - a0);
        return rel <= Math.Abs(arc.Sweep) + tol || rel >= MathX.TwoPi - tol;
    }

    private static void AssertOnArc(ArcSeg2d arc, Vec2d tip, string what)
    {
        Assert.Near(arc.Radius, Vec2d.Distance(tip, arc.Center), 1e-9 * Math.Max(1, arc.Radius), $"{what}: arrow tip off the circle");
        Assert.True(InSpan(arc, (tip - arc.Center).Angle), $"{what}: arrow at {MathX.Deg((tip - arc.Center).Angle):F1}° is outside {arc}");
    }

    [Test]
    public static void RadiusArrowLandsOnThreePointArcs()
    {
        foreach (var (name, s, mid, e) in ThreePointArcs())
        {
            var m = new SketchModel();
            var arcId = m.AddArcThreePoint(s, mid, e);
            var arc = (ArcSeg2d)m.ToCurve2d(arcId);
            Assert.True(InSpan(arc, (mid - arc.Center).Angle), $"{name}: the arc must pass through its middle click");
            var dim = m.Constraint(m.AddConstraint(SkConstraintType.Radius, arcId));
            var labels = new List<(string, Vec2d?)> { ("automatic", null) };
            foreach (var t in new[] { 0.05, 0.5, 0.95 })
                foreach (var k in new[] { 1.6, 0.45 })
                    labels.Add(($"t={t} k={k}", arc.Center + (arc.PointAt(t) - arc.Center) * k));
            foreach (var (what, label) in labels)
            {
                if (label is { } at) m.SetDimensionLabel(dim, at); else dim.LabelPlacement = null;
                var lay = m.LayoutDimension(dim, 0.05);
                var tag = $"{name}, label {what}";
                Assert.Equal(1, lay.Lines.Count, tag + ": one leader");
                Assert.Equal(1, lay.Arrows.Count, tag);
                Assert.Equal(0, lay.ExtensionArcs.Count, tag);
                var tip = lay.Arrows[0].Tip;
                AssertOnArc(arc, tip, tag);
                // The leader runs along the radius through the label: label, tip and centre are collinear.
                var u = (tip - arc.Center).Normalized(); var w = lay.Label - arc.Center;
                Assert.Near(0, Vec2d.Cross(u, w), 1e-9 * Math.Max(1, w.Length), tag + ": leader not radial");
                Assert.True(Vec2d.Dot(u, w) > 0, tag + ": leader on the far side of the centre");
                var (a, b) = lay.Lines[0];
                Assert.True(a.ApproxEquals(tip, 1e-9) || b.ApproxEquals(tip, 1e-9), tag + ": leader must end at the arrow");
            }
            // A label beyond the arc's ends: the arrow lands on the arc's circle in the label's direction, and an arc
            // extension line joins it to the nearer end of the arc.
            var gap = MathX.TwoPi - Math.Abs(arc.Sweep);
            var beyond = arc.EndAngle + Math.Sign(arc.Sweep) * gap * 0.25;
            m.SetDimensionLabel(dim, arc.Center + Vec2d.FromAngle(beyond, arc.Radius * 1.5));
            var lx = m.LayoutDimension(dim, 0.05);
            Assert.Equal(1, lx.ExtensionArcs.Count, name + ": arc extension");
            var tipX = lx.Arrows[0].Tip;
            Assert.Near(arc.Radius, Vec2d.Distance(tipX, arc.Center), 1e-9 * arc.Radius, name);
            Assert.Near(0, MathX.WrapAngleSigned((tipX - arc.Center).Angle - beyond), 1e-9, name + ": arrow in the label's direction");
            var ext = lx.ExtensionArcs[0];
            Assert.True(ext.Start.ApproxEquals(arc.End, 1e-9), $"{name}: extension starts at the nearer end {arc.End}, not {ext.Start}");
            Assert.True(Math.Abs(ext.Sweep) >= gap * 0.25 - 1e-9 && Math.Sign(ext.Sweep) == Math.Sign(arc.Sweep), $"{name}: extension {ext} must reach the arrow");
        }
    }

    [Test]
    public static void RadiusLabelLeftOfArcPointsAtTheArc()
    {
        // The reported case: arc left of its centre, "R45" placed left of the arc. The arrow used to sit on the circle at
        // a fixed 45° (up and right, in empty space) with a second line from the centre.
        var m = new SketchModel();
        var arcId = m.AddArcThreePoint(new Vec2d(60, 65), new Vec2d(15, 20), new Vec2d(60, -25));
        var dim = m.Constraint(m.AddDimension(SkConstraintType.Radius, "45 mm", arcId));
        m.SetDimensionLabel(dim, new Vec2d(-5, 14));
        var lay = m.LayoutDimension(dim, 0.2);
        Assert.Equal(1, lay.Lines.Count);
        var tip = lay.Arrows.Single().Tip;
        Assert.Near(45, Vec2d.Distance(tip, new Vec2d(60, 20)), 1e-9);
        Assert.True(tip.X < 20, $"arrow {tip} should be on the left of the arc");
        Assert.True(lay.Lines[0].A.ApproxEquals(new Vec2d(-5, 14), 1e-9) && lay.Lines[0].B.ApproxEquals(tip, 1e-9), "leader from the label to the arc");
        // Pointing inward, along the leader.
        Assert.True(Vec2d.Dot(lay.Arrows[0].Dir, new Vec2d(60, 20) - tip) > 0);
    }

    [Test]
    public static void DiameterRunsThroughTheCentreWithArrowsOnTheCircle()
    {
        var m = new SketchModel();
        var center = new Vec2d(10, -4);
        var circ = m.AddCircle(center, 7);
        var dim = m.Constraint(m.AddConstraint(SkConstraintType.Diameter, circ));
        foreach (var label in new[] { new Vec2d(30, 1), new Vec2d(8, -3), new Vec2d(10, -34), new Vec2d(-20, 26) })
        {
            m.SetDimensionLabel(dim, label);
            var lay = m.LayoutDimension(dim, 0.1);
            Assert.Equal(2, lay.Arrows.Count);
            var (t0, t1) = (lay.Arrows[0].Tip, lay.Arrows[1].Tip);
            Assert.Near(7, Vec2d.Distance(t0, center), 1e-9); Assert.Near(7, Vec2d.Distance(t1, center), 1e-9);
            Assert.True((t0 + t1).ApproxEquals(center * 2, 1e-9), "arrow tips diametrically opposite");
            Assert.Near(0, Vec2d.Cross((t0 - center).Normalized(), label - center), 1e-9, $"label {label} on the diameter line");
            Assert.True(Vec2d.Dot(t0 - center, label - center) > 0, "first arrow on the label's side");
            // A label outside the circle is reached by the dimension line.
            if (Vec2d.Distance(label, center) > 7) Assert.True(lay.Lines.Any(l => l.B.ApproxEquals(label, 1e-9)), "line out to the label");
        }
        Assert.Near(14, dim.Value, 1e-12, "moving the label never changes the value");
    }

    // ------------------------------------------------------------------ linear and angular dimensions

    [Test]
    public static void LinearLabelSlidesAlongAndOffsetsTheDimensionLine()
    {
        var m = new SketchModel();
        var line = m.AddLine(new Vec2d(0, 0), new Vec2d(30, 0));
        var pts = m.Curve(line).PointIds;
        var dim = m.Constraint(m.AddDimension(SkConstraintType.Distance, "30 mm", pts[0], pts[1]));
        m.SetDimensionLabel(dim, new Vec2d(10, 8));
        Assert.True(dim.LabelPlacement is { } lp && lp.ApproxEquals(new Vec2d(-5, 8), 1e-12), $"placement {dim.LabelPlacement}: along −5 from the midpoint, 8 off");
        var lay = m.LayoutDimension(dim, 0.1);
        Assert.Equal(1, lay.Lines.Count);
        Assert.True(lay.Lines[0].A.ApproxEquals(new Vec2d(0, 8), 1e-9) && lay.Lines[0].B.ApproxEquals(new Vec2d(30, 8), 1e-9), "dimension line at the label's offset");
        Assert.Equal(2, lay.Extensions.Count);
        var tips = lay.Arrows.Select(a => a.Tip).OrderBy(t => t.X).ToList();
        Assert.True(tips.Count == 2 && tips[0].ApproxEquals(new Vec2d(0, 8), 1e-9) && tips[1].ApproxEquals(new Vec2d(30, 8), 1e-9), "arrows on the extension lines");
        // Dragged past the right extension line: the dimension line reaches out to the label.
        m.SetDimensionLabel(dim, new Vec2d(45, -6));
        lay = m.LayoutDimension(dim, 0.1);
        Assert.True(lay.Lines[0].A.ApproxEquals(new Vec2d(0, -6), 1e-9) && lay.Lines[0].B.ApproxEquals(new Vec2d(45, -6), 1e-9), "extended to the label");
        // The label frame turns with the line (aligned dimension): turn the line 90° about its start.
        m.Point(pts[1]).MoveTo(new Vec2d(0, 30));
        Assert.True(m.DimensionLabel(dim, 0.1).ApproxEquals(new Vec2d(6, 45), 1e-9), $"label {m.DimensionLabel(dim, 0.1)}");
        Assert.Near(30, dim.Value, 1e-12);
    }

    [Test]
    public static void HorizontalDimensionLineFollowsTheLabel()
    {
        var m = new SketchModel();
        var a = m.AddPoint(new Vec2d(0, 0)); var b = m.AddPoint(new Vec2d(20, 10));
        var dim = m.Constraint(m.AddConstraint(SkConstraintType.HorizontalDistance, a, b));
        m.SetDimensionLabel(dim, new Vec2d(12, 25));
        var lay = m.LayoutDimension(dim, 0.1);
        Assert.True(lay.Lines[0].A.ApproxEquals(new Vec2d(0, 25), 1e-9) && lay.Lines[0].B.ApproxEquals(new Vec2d(20, 25), 1e-9), "horizontal line at the label's height");
        Assert.True(lay.Extensions.All(e => Math.Abs(e.A.X - e.B.X) < 1e-12), "vertical extension lines");
        Assert.Near(20, dim.Value, 1e-12);
    }

    [Test]
    public static void AngleArcPassesThroughTheLabel()
    {
        var m = new SketchModel();
        var l1 = m.AddLine(new Vec2d(0, 0), new Vec2d(40, 0));
        var l2 = m.AddLine(new Vec2d(0, 0), new Vec2d(20, 20));
        var dim = m.Constraint(m.AddConstraint(SkConstraintType.Angle, l1, l2));
        Assert.Near(Math.PI / 4, dim.Value, 1e-12);
        m.SetDimensionLabel(dim, Vec2d.FromAngle(Math.PI / 8, 15));
        var lay = m.LayoutDimension(dim, 0.1);
        var arc = lay.Arcs.Single();
        Assert.True(arc.Center.ApproxEquals(Vec2d.Zero, 1e-9)); Assert.Near(15, arc.Radius, 1e-9);
        Assert.Near(Math.PI / 4, Math.Abs(arc.Sweep), 1e-9);
        Assert.Equal(0, lay.Extensions.Count, "the arc lies on both segments");
        var tips = lay.Arrows.Select(x => x.Tip).ToList();
        Assert.True(tips.Any(t => t.ApproxEquals(new Vec2d(15, 0), 1e-9)) && tips.Any(t => t.ApproxEquals(Vec2d.FromAngle(Math.PI / 4, 15), 1e-9)), "arrows at the arc ends");
        // Further out, in the vertical angle: the arc moves to that sector and extension lines run out to it.
        m.SetDimensionLabel(dim, Vec2d.FromAngle(Math.PI + Math.PI / 8, 50));
        lay = m.LayoutDimension(dim, 0.1);
        arc = lay.Arcs.Single();
        Assert.Near(50, arc.Radius, 1e-9);
        Assert.True(InSpan(arc, Math.PI + Math.PI / 8), "label inside the drawn sector");
        Assert.Equal(2, lay.Extensions.Count);
        Assert.Near(Math.PI / 4, dim.Value, 1e-12, "the value does not change");
    }

    // ------------------------------------------------------------------ midpoints

    [Test]
    public static void MidpointSnapMakesAMidpointConstraint()
    {
        var m = new SketchModel();
        var edge = m.AddLine(new Vec2d(10, 10), new Vec2d(50, 30));
        var snap = m.Snap(new Vec2d(30.4, 19.7), 1);
        Assert.True(snap.MidCurveId == edge && snap.IsPoint, $"snap {snap}");
        Assert.True(snap.Position.ApproxEquals(new Vec2d(30, 20), 1e-12));
        // A line from the midpoint stays on it when the edge moves.
        var start = m.AddPoint(snap.Position);
        var con = m.Constraint(m.Attach(start, snap));
        Assert.Equal(SkConstraintType.Midpoint, con.Type);
        m.AddLine(start, m.AddPoint(new Vec2d(30, 60)));
        Assert.True(m.Solve().Ok);
        Assert.True(m.Drag(m.Curve(edge).PointIds[1], new Vec2d(50, 30), new Vec2d(70, 30)).Ok);
        var a = m.Point(m.Curve(edge).PointIds[0]).Position; var b = m.Point(m.Curve(edge).PointIds[1]).Position;
        Assert.True(m.Point(start).Position.ApproxEquals((a + b) * 0.5, 1e-6), $"start {m.Point(start).Position} vs mid {(a + b) * 0.5}");
        // An end point beats the midpoint; away from the middle the line itself is the snap.
        Assert.Equal(m.Curve(edge).PointIds[0], m.Snap(a + new Vec2d(0.3, 0.2), 1).PointId);
        var on = m.Snap(a + (b - a) * 0.25 + new Vec2d(0, 0.2), 1);
        Assert.True(on.CurveId == edge && on.MidCurveId < 0, $"snap {on}");
    }

    // ------------------------------------------------------------------ persistence

    [Test]
    public static void LabelPlacementRoundTripsAndLegacyOffsetsAreConverted()
    {
        var m = new SketchModel();
        var line = m.AddLine(new Vec2d(0, 0), new Vec2d(0, 40));
        var pts = m.Curve(line).PointIds;
        var d1 = m.AddDimension(SkConstraintType.Distance, "40 mm", pts[0], pts[1]);
        var arc = m.AddArcThreePoint(new Vec2d(60, 65), new Vec2d(15, 20), new Vec2d(60, -25));
        var d2 = m.AddConstraint(SkConstraintType.Radius, arc);
        var d3 = m.AddConstraint(SkConstraintType.Diameter, m.AddCircle(new Vec2d(-50, 0), 8));
        m.SetDimensionLabel(m.Constraint(d3), new Vec2d(-70, 12));
        // Old files: LabelOffset in sketch axes from the old anchor (the line's midpoint; halfway to the arc's rim at 45°).
        m.Constraint(d1).LabelOffset = new Vec2d(-12, 3);
        m.Constraint(d2).LabelOffset = new Vec2d(-50, 0);
        var json = m.ToJson();
        Assert.True(json.Contains("LabelOffset") && json.Contains("LabelPlacement"));
        var back = SketchModel.FromJson(json);
        Assert.True(back.DimensionLabel(back.Constraint(d1), 1).ApproxEquals(new Vec2d(-12, 23), 1e-9), "legacy linear label kept its place");
        var oldRadiusAnchor = new Vec2d(60, 20) + Vec2d.FromAngle(Math.PI / 4, 22.5);
        Assert.True(back.DimensionLabel(back.Constraint(d2), 1).ApproxEquals(oldRadiusAnchor + new Vec2d(-50, 0), 1e-9), "legacy radius label kept its place");
        Assert.True(back.DimensionLabel(back.Constraint(d3), 1).ApproxEquals(new Vec2d(-70, 12), 1e-9), "placement round trip");
        Assert.True(back.Constraints.All(c => c.LabelOffset == Vec2d.Zero) && !back.ToJson().Contains("LabelOffset"), "legacy field dropped");
        var clone = back.Clone();
        Assert.True(clone.DimensionLabel(clone.Constraint(d3), 1).ApproxEquals(new Vec2d(-70, 12), 1e-9), "clone keeps the placement");
        foreach (var id in new[] { d1, d2, d3 }) Assert.Near(m.Constraint(id).Value, back.Constraint(id).Value, 1e-12);
    }
}
