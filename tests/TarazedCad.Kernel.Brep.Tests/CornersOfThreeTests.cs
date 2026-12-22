using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Kernel.Brep;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>
/// Corners where three chamfers meet, joined by the four-sided patch across the third (the rule since v158), on
/// bodies where the third chamfer ends on a wall that one of its faces touches (v190).
/// </summary>
public static class CornersOfThreeTests
{
    /// <summary>
    /// 165.4 of the list, a knob with a ring, every edge chamfered by 0.8. At four corners three inside chamfers
    /// meet, and the third one ends on the knob's wall, which one of its faces touches there. The kernel declined
    /// it until v190: looking for the face that chamfer runs out through, it took in the chamfer of another of
    /// the ring's edges, eleven millimetres away round the knob, and found no way out. Now only faces near the
    /// place count. The body is held to the list's own check (the patch's sides included) and to its volume.
    /// OpenCascade's body is 8586.7077 by its own measure.
    /// </summary>
    [Test]
    public static void AKnobWithARingHasItsPatches()
    {
        var b = K.Brep;
        var (body, edges, name) = BlendSurveyTests.Case(165, 4);
        var made = (BrepShape)b.Chamfer(body, edges, 0.8);
        Assert.True(b.IsValid(made, out string? problem), $"{name}: {problem}");
        Assert.Equal(1, b.Solids(made).Count, name + ": one solid");
        Assert.True(BlendSurveyTests.Fault(body, made, 0.8, false) == null, $"{name}: " + BlendSurveyTests.Fault(body, made, 0.8, false));
        Assert.Near(8586.718580, b.MassProperties(made).Volume, 1e-6, name + ": the body made in v190");
    }

    /// <summary>
    /// The corners of 100.4, 101.4 and 166.4 of the list (every edge chamfered by 0.8), where the third chamfer at
    /// a corner never comes out through the face across the end of its edge: that face wraps round the corner, and
    /// the third chamfer's far side runs on beside it. Declined until v192. Since the author's ruling of 20 Dec 2026
    /// (where two side lines never meet, the third edge is the one the patch is across) each corner is cut back to
    /// its patch first, or filled up to it (BrepKernel.PatchedCorners).
    /// Each is held to both checks, to its patch's four corners worked out from the side lines (CornerFacet.
    /// PatchCorners), and to the author's rule for the patch's side on the face the other two share: straight in
    /// that face's own measure. OpenCascade's bodies, read back, measure 5939.8929, 5053.9159 (by its own measure:
    /// its 101.4 does not read back right) and 7696.9662, and its patches have these areas to 0.0001 mm2.
    /// </summary>
    [Test]
    public static void AFaceThatWrapsRoundTheCornerGetsItsPatchAllTheSame()
    {
        var b = K.Brep;
        foreach (var (n, volume, count) in new[] { (100, 5939.893718872293, 2), (101, 5053.921419136552, 2), (166, 7696.967599458138, 4) })
        {
            var (body, edges, name) = BlendSurveyTests.Case(n, 4);
            var made = (BrepShape)b.Chamfer(body, edges, 0.8);
            Assert.True(b.IsValid(made, out string? problem), $"{name}: {problem}");
            Assert.Equal(1, b.Solids(made).Count, name + ": one solid");
            var fault = BlendSurveyTests.Fault(body, made, 0.8, false);
            Assert.True(fault == null, $"{name}: {fault}");
            Assert.Near(volume, b.MassProperties(made).Volume, 1e-6, name + ": the body made in v192");
            // Each corner: its patch, one face of four sides, at the four corners the side lines give.
            var all = body.Edges();
            var picked = edges.Select(i => all[i]).ToList();
            int patches = 0;
            foreach (var v in picked.SelectMany(e => new[] { e.V0, e.V1 }).Distinct().ToList())
            {
                var here = picked.Where(e => ReferenceEquals(e.V0, v) || ReferenceEquals(e.V1, v)).ToList();
                if (here.Count != 3) continue;
                List<bool> bends;
                try { bends = here.Select(e => Blend.Corner(e, Rolling.Between(body, e), ReferenceEquals(e.V0, v) ? e.T0 : e.T1).Convex).ToList(); }
                catch (KernelException) { continue; }
                int outer = bends.Count(x => x);
                // (The third edge: the odd one where the bends differ; where they do not, the one the kernel names.)
                Edge f = outer is 1 or 2 ? here[bends.IndexOf(outer == 1)] : CornerFacet.Feet(body, v, here, 0.8, true).First();
                var two = here.Where(e => !ReferenceEquals(e, f)).ToList();
                var c = CornerFacet.PatchCorners(body, v, f, two[0], two[1], 0.8)!.Value;
                var four = new[] { c.A, c.Qa, c.Qb, c.B };
                var face = made.Faces.Single(x => x.Loops.Count == 1 && x.Loops[0].Coedges.Count == 4 && four.All(q => x.Loops[0].Coedges.Any(co => Vec3d.Distance(co.Start.P, q) < 1e-6)));
                patches++;
                // Its side on the face the other two share, from A to B: straight in that face's own measure.
                var shared = Rolling.Between(body, two[0]).Select(u => u.F).First(x => Rolling.Between(body, two[1]).Any(u => ReferenceEquals(u.F, x))).Surface;
                bool Ends(Edge e, Vec3d p, Vec3d q) => (Vec3d.Distance(e.V0.P, p) < 1e-6 && Vec3d.Distance(e.V1.P, q) < 1e-6) || (Vec3d.Distance(e.V0.P, q) < 1e-6 && Vec3d.Distance(e.V1.P, p) < 1e-6);
                var side = face.Loops[0].Coedges.Select(co => co.Edge).Single(e => Ends(e, c.A, c.B));
                var none = new Vec2d(double.NaN, double.NaN);
                Vec2d Unwrapped(Vec2d uv, Vec2d near) => new(shared.UPeriod > 0 ? uv.X - shared.UPeriod * Math.Round((uv.X - near.X) / shared.UPeriod) : uv.X, shared.VPeriod > 0 ? uv.Y - shared.VPeriod * Math.Round((uv.Y - near.Y) / shared.VPeriod) : uv.Y);
                var uvA = shared.Inverse(c.A, none);
                var uvB = Unwrapped(shared.Inverse(c.B, uvA), uvA);
                Vec2d d = uvB - uvA;
                for (int k = 1; k <= 7; k++)
                {
                    var p = side.At(side.T0 + (side.T1 - side.T0) * k / 8);
                    var uv = Unwrapped(shared.Inverse(p, uvA), uvA);
                    Assert.True(Vec3d.Distance(shared.At(uv.X, uv.Y), p) < 1e-6, $"{name}: the patch's side lies on the shared face");
                    double part = ((uv.X - uvA.X) * d.X + (uv.Y - uvA.Y) * d.Y) / (d.X * d.X + d.Y * d.Y);
                    double off = Vec3d.Distance(p, shared.At(uvA.X + part * d.X, uvA.Y + part * d.Y));
                    Assert.True(off < 2e-5, $"{name}: the patch's side is straight on the shared face (off by {off:G3})");
                }
            }
            Assert.Equal(count, patches, name + ": its patches");
        }
    }

    /// <summary>
    /// 70.4 of the list (a slot plate with a ball standing through the slot, every edge chamfered by 0.8): the same
    /// kind of corner, four times, at the ball's foot in the slot: the ball meets the top (or bottom) face and the
    /// slot's wall at two inside edges, and the slot's rim, an outside edge, runs between them. The face the two
    /// inside edges' chamfers share is the ball. Declined until v192: the author's ruling of 21 Dec 2026 is that
    /// the patch's side on the ball is straight in the ball's own measure, its longitude and latitude round the axis
    /// it was built with changing in step (the rule of cylinders, cones and rings; the great circle ruled the day
    /// before was not what was asked).
    /// Held to both checks; to the patch's four corners worked out from the side lines (OpenCascade's agree with
    /// them to 0.0001 mm); to the patch's side on the ball, straight in the ball's measure; and to its side on the
    /// slot's rim chamfer, straight in that chamfer's measure (along the rim, and across). OpenCascade's body, read
    /// back, measures 11393.3262: its patches have the same four sides (to 0.00003 mm), but its straight lines
    /// across join the two long sides by a like part of their lengths, where this kernel's (Rolling.Bridge's) join
    /// them by a like part of each face's own measure. Built the other way, as an experiment, this body came to
    /// 11393.326173, OpenCascade's to 4e-7 mm3: the whole difference is that.
    /// </summary>
    [Test]
    public static void OnABallThePatchsSideIsStraightInTheBallsOwnMeasure()
    {
        var b = K.Brep;
        var (body, edges, name) = BlendSurveyTests.Case(70, 4);
        var made = (BrepShape)b.Chamfer(body, edges, 0.8);
        Assert.True(b.IsValid(made, out string? problem), $"{name}: {problem}");
        Assert.Equal(1, b.Solids(made).Count, name + ": one solid");
        var fault = BlendSurveyTests.Fault(body, made, 0.8, false);
        Assert.True(fault == null, $"{name}: {fault}");
        Assert.Near(11393.397504731418, b.MassProperties(made).Volume, 1e-6, name + ": the body made in v192");
        var all = body.Edges();
        var picked = edges.Select(i => all[i]).ToList();
        int patches = 0;
        foreach (var v in picked.SelectMany(e => new[] { e.V0, e.V1 }).Distinct().ToList())
        {
            var here = picked.Where(e => ReferenceEquals(e.V0, v) || ReferenceEquals(e.V1, v)).ToList();
            if (here.Count != 3) continue;
            List<bool> bends;
            try { bends = here.Select(e => Blend.Corner(e, Rolling.Between(body, e), ReferenceEquals(e.V0, v) ? e.T0 : e.T1).Convex).ToList(); }
            catch (KernelException) { continue; }
            int outer = bends.Count(x => x);
            if (outer is not (1 or 2)) continue;
            // (The third edge: the odd one, the slot's rim.)
            var f = here[bends.IndexOf(outer == 1)];
            var two = here.Where(e => !ReferenceEquals(e, f)).ToList();
            var c = CornerFacet.PatchCorners(body, v, f, two[0], two[1], 0.8)!.Value;
            var four = new[] { c.A, c.Qa, c.Qb, c.B };
            // Its patch: one face of four sides, at the four corners the side lines give.
            var face = made.Faces.Single(x => x.Loops.Count == 1 && x.Loops[0].Coedges.Count == 4 && four.All(q => x.Loops[0].Coedges.Any(co => Vec3d.Distance(co.Start.P, q) < 1e-6)));
            patches++;
            bool Ends(Edge e, Vec3d p, Vec3d q) => (Vec3d.Distance(e.V0.P, p) < 1e-6 && Vec3d.Distance(e.V1.P, q) < 1e-6) || (Vec3d.Distance(e.V0.P, q) < 1e-6 && Vec3d.Distance(e.V1.P, p) < 1e-6);
            // Its side on the ball, from A to B: on the ball, its longitude and latitude changing in step.
            var ball = Rolling.Between(body, two[0]).Select(u => u.F).First(x => Rolling.Between(body, two[1]).Any(u => ReferenceEquals(u.F, x))).Surface;
            Assert.True(ball is SphereSurface, name + ": the shared face is the ball");
            var none = new Vec2d(double.NaN, double.NaN);
            Vec2d Unwrapped(Surface s, Vec2d uv, Vec2d near) => new(s.UPeriod > 0 ? uv.X - s.UPeriod * Math.Round((uv.X - near.X) / s.UPeriod) : uv.X, s.VPeriod > 0 ? uv.Y - s.VPeriod * Math.Round((uv.Y - near.Y) / s.VPeriod) : uv.Y);
            void Straight(Surface s, Edge side, Vec3d from, Vec3d to, double within, string what)
            {
                var uvFrom = s.Inverse(from, none);
                var uvTo = Unwrapped(s, s.Inverse(to, uvFrom), uvFrom);
                Vec2d d = uvTo - uvFrom;
                for (int k = 1; k <= 15; k++)
                {
                    var p = side.At(side.T0 + (side.T1 - side.T0) * k / 16);
                    var uv = Unwrapped(s, s.Inverse(p, uvFrom), uvFrom);
                    Assert.True(Vec3d.Distance(s.At(uv.X, uv.Y), p) < within, $"{name}: {what} lies on its face (off by {Vec3d.Distance(s.At(uv.X, uv.Y), p):G3})");
                    double part = ((uv.X - uvFrom.X) * d.X + (uv.Y - uvFrom.Y) * d.Y) / (d.X * d.X + d.Y * d.Y);
                    double off = Vec3d.Distance(p, s.At(uvFrom.X + part * d.X, uvFrom.Y + part * d.Y));
                    Assert.True(off < within, $"{name}: {what} is straight in its face's measure (off by {off:G3})");
                }
            }
            Straight(ball, face.Loops[0].Coedges.Select(co => co.Edge).Single(e => Ends(e, c.A, c.B)), c.A, c.B, 1e-6, "the patch's side on the ball");
            // Its side on the rim's chamfer, from Qa to Qb: along the rim and across the chamfer, each a like part of the way.
            var onRim = face.Loops[0].Coedges.Select(co => co.Edge).Single(e => Ends(e, c.Qa, c.Qb));
            var chamfer = made.Faces.Single(x => !ReferenceEquals(x, face) && x.Loops.SelectMany(l => l.Coedges).Any(co => ReferenceEquals(co.Edge, onRim)));
            // (The rim's chamfer is the rolled one, a loft through its cross-sections: its measure along goes with the
            // rim's angle to about a millionth of a millimetre here, so the side is held to ten times that.)
            Straight(chamfer.Surface, onRim, c.Qa, c.Qb, 1e-5, $"the patch's side on the rim's chamfer ({chamfer.Surface.GetType().Name})");
        }
        Assert.Equal(4, patches, name + ": its patches");
    }
}
