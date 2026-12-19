using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Kernel.Brep;
using TarazedCad.Kernel.Occt;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>Sweeps by the Tarazed kernel: a profile along straight stretches and arcs that run smoothly into each other.</summary>
public static class PathSweepTests
{
    [Test]
    public static void SweepsAlongLinesAndArcs()
    {
        var b = K.Brep;
        OcctKernel.TryCreate(out var occ, out _);
        using var closing = occ;
        Vec2d P(double x, double y) => new(x, y);
        // Profiles in the XY plane at the origin; paths drawn in the XZ plane (x across, y up along world Z).
        var disc = new PlanarProfile(Frame3d.XY, new Region2d(new Loop2d(new Curve2d[] { new ArcSeg2d(P(0, 0), 2, 0, MathX.TwoPi) })));
        var tube = new PlanarProfile(Frame3d.XY, new Region2d(new Loop2d(new Curve2d[] { new ArcSeg2d(P(0, 0), 2, 0, MathX.TwoPi) }), new List<Loop2d> { new(new Curve2d[] { new ArcSeg2d(P(0, 0), 1.2, 0, MathX.TwoPi) }) }));
        var bar = new PlanarProfile(Frame3d.XY, new Region2d(new Loop2d(new Curve2d[] { new LineSeg2d(P(-2, -1), P(2, -1)), new LineSeg2d(P(2, -1), P(2, 1)), new LineSeg2d(P(2, 1), P(-2, 1)), new LineSeg2d(P(-2, 1), P(-2, -1)) })));
        var xz = new Frame3d(Vec3d.Zero, Vec3d.UnitX, Vec3d.UnitZ);
        Curve3d L(double x0, double y0, double x1, double y1) => new PlanarCurve3d(xz, new LineSeg2d(P(x0, y0), P(x1, y1)));
        Curve3d A(double cx, double cy, double sx, double sy, double ex, double ey, bool ccw) => new PlanarCurve3d(xz, ArcSeg2d.FromCenterStartEnd(P(cx, cy), P(sx, sy), P(ex, ey), ccw));
        var elbow = new Path3d(L(0, 0, 0, 10), A(8, 10, 0, 10, 8, 18, false), L(8, 18, 20, 18));
        var sBend = new Path3d(L(0, 0, 0, 6), A(6, 6, 0, 6, 6, 12, false), A(6, 18, 6, 12, 12, 18, true), L(12, 18, 12, 26));
        var straight = new Path3d(new Polyline3d(new List<Vec3d> { Vec3d.Zero, new Vec3d(0, 0, 15) }));
        var arcOnly = new Path3d(A(10, 0, 0, 0, 10, 10, false));
        var corner = new Path3d(new Polyline3d(new List<Vec3d> { Vec3d.Zero, new Vec3d(0, 0, 10), new Vec3d(10, 0, 10) }));
        // (Fewer: the flat sides of a bar that carry on in one plane from one stretch to the next are one face here.)
        var cases = new (string Name, PlanarProfile Pr, Path3d Path, double Volume, bool Fewer)[]
        {
            ("rod, straight", disc, straight, Math.PI * 4 * 15, false), ("rod, quarter turn", disc, arcOnly, Math.PI * 4 * 5 * Math.PI, false),
            ("rod, elbow", disc, elbow, Math.PI * 4 * (22 + 4 * Math.PI), false), ("tube, elbow", tube, elbow, Math.PI * (4 - 1.44) * (22 + 4 * Math.PI), false),
            ("bar, elbow", bar, elbow, 8 * (22 + 4 * Math.PI), true), ("rod, S bend", disc, sBend, Math.PI * 4 * (14 + 6 * Math.PI), false),
            ("tube, S bend", tube, sBend, Math.PI * (4 - 1.44) * (14 + 6 * Math.PI), false), ("bar, S bend", bar, sBend, 8 * (14 + 6 * Math.PI), true),
        };
        foreach (var (name, pr, path, volume, fewer) in cases)
        {
            // By Pappus: the profile's area times the length of the path (the profiles are centred on it).
            var made = b.Sweep(pr, path, new SweepOptions());
            foreach (var part in b.Solids(made)) K.Check(part, name, null, 0.015);
            Assert.RelNear(volume, b.MassProperties(made).Volume, 1e-11, name);
            if (occ == null) continue;
            Assert.True(occ.IsValid(occ.Deserialize(b.ToOpenCascade(made)), out var problem), $"{name}: OpenCascade finds fault with it ({problem})");
            var theirs = occ.Sweep(pr, path, new SweepOptions());
            Assert.RelNear(occ.MassProperties(theirs).Volume, b.MassProperties(made).Volume, 1e-7, name + ": volume against OpenCascade's own");
            if (fewer) Assert.True(b.FaceCount(made) < occ.FaceCount(theirs), name + ": fewer faces than OpenCascade's own");
            else Assert.Equal(occ.FaceCount(theirs), b.FaceCount(made), name + ": faces against OpenCascade's own");
        }
        // Refused once, made now (see SweepLoftSurveyTests for many more of each): a sharp corner in the path, which
        // is mitred; a twist; a profile that does not stand square to the path. Each to its exact volume: the
        // profile's area times the length of the path through its middle (a mitre and a twist change neither), and
        // for the disc that leans, its area times how far the path gets along its normal.
        var mitre = b.Sweep(disc, corner, new SweepOptions());
        K.Check(mitre, "rod round a sharp corner");
        Assert.RelNear(Math.PI * 4 * 20, b.MassProperties(mitre).Volume, 1e-11, "rod round a sharp corner");
        Assert.Equal(4, b.FaceCount(mitre), "rod round a sharp corner: two cylinders meeting at the mitre, and the two ends");
        var twisted = b.Sweep(bar, straight, new SweepOptions { TwistAngle = 1 });
        K.Check(twisted, "bar, twisted");
        Assert.RelNear(8 * 15, b.MassProperties(twisted).Volume, 1e-7, "bar, twisted");
        var leaning = b.Sweep(disc, new Path3d(new Polyline3d(new List<Vec3d> { Vec3d.Zero, new Vec3d(5, 0, 15) })), new SweepOptions());
        K.Check(leaning, "rod, leaning");
        Assert.RelNear(Math.PI * 4 * 15, b.MassProperties(leaning).Volume, 1e-11, "rod, leaning");
        // A corner next to an arc, where no mitre can be cut: a line up 10, then an arc of radius 10 that sets out
        // 53 degrees off the line. The two bars are each carried on straight to the plane that halves the corner,
        // cut off on it and joined. For a bar that is so in the path's own plane, and its volume is the area of a
        // flat outline times the bar's thickness: worked out apart from this kernel (the line's strip and the
        // arc's ring, each with its straight length added, clipped on the cut and added up), 257.0999274930 for
        // the bar lying 4 across the bend and 257.1343325409 for the bar standing 2 across it. A mitre, if there
        // were one, would leave the 8 × 32.14 = 257.1438 of the path's length; what is short is the step on the
        // inside of the bend.
        var kinked = new Path3d(L(0, 0, 0, 10), A(6, 2, 0, 10, 16, 2, false));
        var upright = new PlanarProfile(Frame3d.XY, new Region2d(new Loop2d(new Curve2d[] { new LineSeg2d(P(-1, -2), P(1, -2)), new LineSeg2d(P(1, -2), P(1, 2)), new LineSeg2d(P(1, 2), P(-1, 2)), new LineSeg2d(P(-1, 2), P(-1, -2)) })));
        foreach (var (what, pr, volume) in new[] { ("bar round a corner next to an arc", bar, 257.0999274930), ("bar on edge round a corner next to an arc", upright, 257.1343325409) })
        {
            var joined = b.Sweep(pr, kinked, new SweepOptions());
            K.Check(joined, what);
            Assert.Equal(1, b.Solids(joined).Count, what + ": one body");
            Assert.RelNear(volume, b.MassProperties(joined).Volume, 1e-9, what);
            if (occ != null) Assert.True(occ.IsValid(occ.Deserialize(b.ToOpenCascade(joined)), out var fault), $"{what}: OpenCascade finds fault with it ({fault})");
        }
        // A round profile there: a cylinder and a ring carried on straight, each cut aslant and the two joined. The
        // cylinder ends on the cut through a point of its own middle line, and so keeps the volume of its 10 of
        // length. The ring's bar gains, outside the bend, the wedge of its straight length that lies before the
        // cut (a third of the radius cubed, the cut leaning 1 in 2), and loses inside the bend the wedge of the
        // ring the cut takes off: worked out apart from this kernel (the angle the cut takes off at each distance
        // from the ring's centre, added up across the round section), 403.8703025150 for the rod of radius 2 and
        // 258.4647622864 for the tube, against the 403.9205 and 258.4971 of the path's length.
        foreach (var (what, pr, volume, faces) in new[] { ("rod round a corner next to an arc", disc, 403.8703025150, 6), ("tube round a corner next to an arc", tube, 258.4647622864, 10) })
        {
            var joined = b.Sweep(pr, kinked, new SweepOptions());
            K.Check(joined, what);
            Assert.Equal(1, b.Solids(joined).Count, what + ": one body");
            Assert.Equal(faces, b.FaceCount(joined), what + ": faces");
            Assert.Equal(0, K.OpenEdges(b.Tessellate(joined, TessellationOptions.Default)), what + ": open edges in the mesh");
            Assert.RelNear(volume, b.MassProperties(joined).Volume, 1e-9, what);
            if (occ != null) Assert.True(occ.IsValid(occ.Deserialize(b.ToOpenCascade(joined)), out var fault), $"{what}: OpenCascade finds fault with it ({fault})");
        }
        if (occ == null) return;
        // The combined kernel: an elbow, a mitred corner and a corner next to an arc are all the Tarazed kernel's own shapes.
        using var k = new HybridKernel(occ);
        Assert.True(((HybridShape)k.Sweep(tube, elbow, new SweepOptions())).IsNative);
        Assert.True(((HybridShape)k.Sweep(disc, corner, new SweepOptions())).IsNative);
        Assert.True(((HybridShape)k.Sweep(disc, kinked, new SweepOptions())).IsNative, "the rod round a corner next to an arc is the Tarazed kernel's own now");
        Assert.True(((HybridShape)k.Sweep(bar, kinked, new SweepOptions())).IsNative, "the bar there is the Tarazed kernel's own");
    }

    /// <summary>
    /// Round a path that comes back to its start, with corners next to an arc: a D, a line 20 long closed by half
    /// a circle of radius 10, which meets the line square at both ends. Begun at one of its two corners (the first
    /// piece is then cut off before it begins and the last after it ends, on one plane), in the middle of its line,
    /// and in the middle of its arc (the first piece begins and the last ends flat, and those ends are joined as
    /// well): one body, the same whichever way.
    /// </summary>
    /// <remarks>
    /// What a rod holds there was worked out apart from this kernel. The line's bar is cut at each end through a
    /// point of its own middle line and keeps the volume of its length. The arc's bar, at each end, gains outside
    /// the bend the wedge of its straight length that lies before the cut (two thirds of the radius cubed, the cut
    /// leaning 1 in 1) and loses inside the bend the wedge of the ring the cut takes off (the angle taken off at
    /// each distance from the ring's centre, added up across the round section): 363.1734535331 for a rod of
    /// radius 1.5 and 232.3660176601 for a tube of 1.5 and 0.9, against the 363.4378 and 232.6002 of the path's
    /// length.
    /// </remarks>
    [Test]
    public static void SweepsRoundAClosedPathWithCornersNextToAnArc()
    {
        var b = K.Brep;
        OcctKernel.TryCreate(out var occ, out _);
        using var closing = occ;
        Vec2d P(double x, double y) => new(x, y);
        var rod = new PlanarProfile(Frame3d.XY, new Region2d(new Loop2d(new Curve2d[] { new ArcSeg2d(P(0, 0), 1.5, 0, MathX.TwoPi) })));
        var tube = new PlanarProfile(Frame3d.XY, new Region2d(new Loop2d(new Curve2d[] { new ArcSeg2d(P(0, 0), 1.5, 0, MathX.TwoPi) }), new List<Loop2d> { new(new Curve2d[] { new ArcSeg2d(P(0, 0), 0.9, 0, MathX.TwoPi) }) }));
        var bar = new PlanarProfile(Frame3d.XY, new Region2d(new Loop2d(new Curve2d[] { new LineSeg2d(P(-1.5, -1), P(1.5, -1)), new LineSeg2d(P(1.5, -1), P(1.5, 1)), new LineSeg2d(P(1.5, 1), P(-1.5, 1)), new LineSeg2d(P(-1.5, 1), P(-1.5, -1)) })));
        var xz = new Frame3d(Vec3d.Zero, Vec3d.UnitX, Vec3d.UnitZ);
        Curve3d L(double x0, double y0, double x1, double y1) => new PlanarCurve3d(xz, new LineSeg2d(P(x0, y0), P(x1, y1)));
        Curve3d A(double cx, double cy, double sx, double sy, double ex, double ey, bool ccw) => new PlanarCurve3d(xz, ArcSeg2d.FromCenterStartEnd(P(cx, cy), P(sx, sy), P(ex, ey), ccw));
        var paths = new (string Name, Path3d Path)[]
        {
            ("from its corner", new Path3d(L(0, 0, 0, 20), A(0, 10, 0, 20, 0, 0, false))),
            ("from the middle of its line", new Path3d(L(0, 0, 0, 10), A(0, 0, 0, 10, 0, -10, false), L(0, -10, 0, 0))),
            // (This one sets out downwards, against the profile's own normal: the outline is then taken as seen
            // from its other side, and an outline given as an arc of a whole turn used to come out of that as a
            // line of no length.)
            ("from the middle of its arc", new Path3d(A(-10, 0, 0, 0, -10, -10, false), L(-10, -10, -10, 10), A(-10, 0, -10, 10, 0, 0, false))),
        };
        double? barHolds = null;
        foreach (var (where, path) in paths)
            foreach (var (what, pr, volume, faces) in new (string, PlanarProfile, double?, int)[] { ("rod", rod, 363.1734535331, 6), ("tube", tube, 232.3660176601, 12), ("bar", bar, null, 10) })
            {
                string name = $"{what} round a D {where}";
                var made = b.Sweep(pr, path, new SweepOptions());
                K.Check(made, name);
                Assert.Equal(1, b.Solids(made).Count, name + ": one body");
                Assert.Equal(faces, b.FaceCount(made), name + ": faces");
                Assert.Equal(0, K.OpenEdges(b.Tessellate(made, TessellationOptions.Default)), name + ": open edges in the mesh");
                double holds = b.MassProperties(made).Volume;
                if (volume is { } v) Assert.RelNear(v, holds, 1e-9, name);
                else
                {
                    // The bar: the same from every start, and a little short of its 6 times the path's length.
                    barHolds ??= holds;
                    Assert.RelNear(barHolds.Value, holds, 1e-9, name + ": as from the other starts");
                    Assert.True(holds < 6 * (20 + 10 * Math.PI) && holds > 0.995 * 6 * (20 + 10 * Math.PI), $"{name}: {holds}");
                }
                if (occ != null) Assert.True(occ.IsValid(occ.Deserialize(b.ToOpenCascade(made)), out var fault), $"{name}: OpenCascade finds fault with it ({fault})");
            }
        // A rod along a quarter turn that sets out against the profile's normal, by itself.
        var down = b.Sweep(rod, new Path3d(A(-10, 0, 0, 0, -10, -10, false)), new SweepOptions());
        K.Check(down, "rod, a quarter turn downwards");
        Assert.RelNear(Math.PI * 2.25 * 5 * Math.PI, b.MassProperties(down).Volume, 1e-11, "rod, a quarter turn downwards");
        // With a mitred corner on the way as well (two lines that meet square, and an arc from the end of the
        // second back to the start, meeting both at an angle): the mitre is inside one of the pieces.
        var cornered = new Path3d(L(0, 0, 0, 12), L(0, 12, 12, 12), A(6, 6, 12, 12, 0, 0, false));
        foreach (var (what, pr) in new[] { ("rod", rod), ("bar", bar) })
        {
            var made = b.Sweep(pr, cornered, new SweepOptions());
            K.Check(made, what + " round a closed path with a mitre and two corners next to an arc");
            Assert.Equal(1, b.Solids(made).Count, what + " round a closed path with a mitre: one body");
            Assert.Equal(0, K.OpenEdges(b.Tessellate(made, TessellationOptions.Default)), what + " round a closed path with a mitre: open edges in the mesh");
        }
        // And on a closed path that itself begins at a mitred corner (a quarter of a pie: up one radius, round the
        // arc, back along the other radius to the corner it began at), refused until v107: a body made in pieces
        // is cut and joined at the mitre too, where two straight bars have one and the same section. The rod, by
        // the reckoning above with a radius of 12 and a quarter turn: 302.6773611253.
        var mitred = new Path3d(L(0, 0, 0, 12), A(0, 0, 0, 12, 12, 0, false), L(12, 0, 0, 0));
        foreach (var (what, pr, volume) in new (string, PlanarProfile, double?)[] { ("rod", rod, 302.6773611253), ("bar", bar, null) })
        {
            var made = b.Sweep(pr, mitred, new SweepOptions());
            K.Check(made, what + " round a quarter of a pie");
            Assert.Equal(1, b.Solids(made).Count, what + " round a quarter of a pie: one body");
            Assert.Equal(0, K.OpenEdges(b.Tessellate(made, TessellationOptions.Default)), what + " round a quarter of a pie: open edges in the mesh");
            if (volume is { } v) Assert.RelNear(v, b.MassProperties(made).Volume, 1e-9, what + " round a quarter of a pie");
            if (occ != null) Assert.True(occ.IsValid(occ.Deserialize(b.ToOpenCascade(made)), out var fault), $"{what} round a quarter of a pie: OpenCascade finds fault with it ({fault})");
        }
        if (occ == null) return;
        using var k = new HybridKernel(occ);
        Assert.True(((HybridShape)k.Sweep(rod, paths[0].Path, new SweepOptions())).IsNative, "a rod round a closed path with corners next to an arc is the Tarazed kernel's own");
    }

    /// <summary>
    /// Round a path that comes back to its start, with a twist that is no whole turn or a change of size: the
    /// profile does not come back as it set out, and the body has a seam there. One body all the same, holding
    /// what the profile's area holds along the path (the profile sits on the path and square to it, so its area at
    /// each place times the way gone is the volume: a twist changes nothing, and a size that changes evenly from 1
    /// to k makes it 1 + (k − 1) + (k − 1)²/3 times the area by the length).
    /// </summary>
    /// <remarks>
    /// Where the two outlines at the seam are one outline (a square turned a quarter, a circle turned at all) the
    /// two ends cancel and no face is left there; where they are not (a square turned an eighth, a rod grown
    /// thinner) what one has and the other has not is left as a step. Round a rectangle the twist rests round each
    /// mitre, and the same body comes of beginning in the middle of a side and at a corner.
    /// </remarks>
    [Test]
    public static void ASweepRoundAClosedPathThatBringsTheProfileBackChangedHasASeam()
    {
        var b = K.Brep;
        OcctKernel.TryCreate(out var occ, out _);
        using var closing = occ;
        Vec2d P(double x, double y) => new(x, y);
        PlanarProfile Poly(params (double X, double Y)[] p) => new(Frame3d.XY, new Region2d(new Loop2d(Enumerable.Range(0, p.Length).Select(i => (Curve2d)new LineSeg2d(P(p[i].X, p[i].Y), P(p[(i + 1) % p.Length].X, p[(i + 1) % p.Length].Y))).ToArray())));
        var square = Poly((-1, -1), (1, -1), (1, 1), (-1, 1));
        var oblong = Poly((-1.5, -1), (1.5, -1), (1.5, 1), (-1.5, 1));
        var rod = new PlanarProfile(Frame3d.XY, new Region2d(new Loop2d(new Curve2d[] { new CircleSeg2d(P(0, 0), 1.5, 0, false) })));
        var xz = new Frame3d(Vec3d.Zero, Vec3d.UnitX, Vec3d.UnitZ);
        Curve3d L(double x0, double y0, double x1, double y1) => new PlanarCurve3d(xz, new LineSeg2d(P(x0, y0), P(x1, y1)));
        // A circle of radius 10 through the origin, setting out upwards; a rectangle 16 by 20 from the middle of a
        // side and from a corner.
        var ring = new Path3d(new PlanarCurve3d(xz, new ArcSeg2d(P(10, 0), 10, Math.PI, -MathX.TwoPi)));
        var sides = new Path3d(L(0, 0, 0, 10), L(0, 10, 16, 10), L(16, 10, 16, -10), L(16, -10, 0, -10), L(0, -10, 0, 0));
        var cornered = new Path3d(L(0, 0, 0, 20), L(0, 20, 16, 20), L(16, 20, 16, 0), L(16, 0, 0, 0));
        double deg = Math.PI / 180, round = MathX.TwoPi * 10;
        double Grown(double k) => 1 + (k - 1) + (k - 1) * (k - 1) / 3;
        foreach (var (what, pr, path, options, volume, faces) in new (string, PlanarProfile, Path3d, SweepOptions, double, int)[]
        {
            ("a square round a circle, twisted a quarter turn", square, ring, new SweepOptions { TwistAngle = 90 * deg }, 4 * round, 8),
            ("a square round a circle, twisted an eighth", square, ring, new SweepOptions { TwistAngle = 45 * deg }, 4 * round, 16),
            ("an oblong round a circle, twisted half a turn", oblong, ring, new SweepOptions { TwistAngle = 180 * deg }, 6 * round, 8),
            ("an oblong round a circle, twisted 30 degrees", oblong, ring, new SweepOptions { TwistAngle = 30 * deg }, 6 * round, 16),
            ("a rod round a circle, twisted 30 degrees", rod, ring, new SweepOptions { TwistAngle = 30 * deg }, Math.PI * 2.25 * round, 2),
            ("a rod round a circle, shrinking to 0.6", rod, ring, new SweepOptions { EndScale = 0.6 }, Math.PI * 2.25 * round * Grown(0.6), 3),
            ("a square round a circle, growing to 1.5", square, ring, new SweepOptions { EndScale = 1.5 }, 4 * round * Grown(1.5), 9),
            ("an oblong round a circle, twisted a quarter turn and shrinking to 0.7", oblong, ring, new SweepOptions { TwistAngle = 90 * deg, EndScale = 0.7 }, 6 * round * Grown(0.7), 12),
            ("an oblong round a rectangle from the middle of a side, twisted a quarter turn", oblong, sides, new SweepOptions { TwistAngle = 90 * deg }, 6 * 72.0, 56),
            ("an oblong round a rectangle from a corner, twisted a quarter turn", oblong, cornered, new SweepOptions { TwistAngle = 90 * deg }, 6 * 72.0, 52),
        })
        {
            var made = b.Sweep(pr, path, options);
            K.Check(made, what);
            Assert.Equal(1, b.Solids(made).Count, what + ": one body");
            Assert.Equal(faces, b.FaceCount(made), what + ": faces");
            Assert.Equal(0, K.OpenEdges(b.Tessellate(made, TessellationOptions.Default)), what + ": open edges in the mesh");
            // (To 1e-8: the twisted and the growing sides are fitted surfaces, good to a few parts in a thousand million.)
            Assert.RelNear(volume, b.MassProperties(made).Volume, 1e-8, what);
            if (occ != null) Assert.True(occ.IsValid(occ.Deserialize(b.ToOpenCascade(made)), out var fault), $"{what}: OpenCascade finds fault with it ({fault})");
        }
        // Refused, and for good: a profile that leans against the path, twisted about it, comes back leaning another
        // way, and the end of the bar would run through its beginning. (OpenCascade makes just that and calls it
        // valid: 425.40 mm³, the overlap counted twice, where 424.4 are filled.) Leaning and not twisted, it is made.
        var leaning = new PlanarProfile(new Frame3d(Vec3d.Zero, Vec3d.UnitX, new Vec3d(0, 1, 0.3).Normalized()), new Region2d(new Loop2d(new Curve2d[] { new CircleSeg2d(P(0, 0), 1.5, 0, false) })));
        try { b.Sweep(leaning, ring, new SweepOptions { TwistAngle = 90 * deg }); Assert.True(false, "a leaning rod twisted a quarter turn round a circle was made"); }
        catch (KernelException e) { Assert.True(e.Message.Contains("leaning another way"), e.Message); }
        K.Check(b.Sweep(leaning, ring, new SweepOptions()), "a leaning rod round a circle");
        // And where the two ends stand clear of each other it is a ring that does not close, with two ends of its
        // own: the same leaning rod of radius 1 set 3 to one side, which a quarter turn of twist carries round the
        // path to another place. What it holds, apart from the kernel: a flat shape carried along sweeps its area
        // times how fast its middle goes through its own plane, added up along the path.
        {
            var frame = new Frame3d(Vec3d.Zero, Vec3d.UnitX, new Vec3d(0, 1, 0.3).Normalized());
            var aside = new PlanarProfile(frame, new Region2d(new Loop2d(new Curve2d[] { new CircleSeg2d(P(3, 0), 1, 0, false) })));
            var made = b.Sweep(aside, ring, new SweepOptions { TwistAngle = 90 * deg });
            K.Check(made, "a leaning rod to one side, twisted a quarter turn round a circle");
            Assert.Equal(1, b.Solids(made).Count, "a leaning rod to one side: one body");
            Assert.Equal(2, b.Tessellate(made, TessellationOptions.Default).Faces.Count(f => f.Kind == SurfaceKind.Plane), "a leaning rod to one side: two flat ends");
            Vec3d middle = frame.PointAt(P(3, 0)), normal = frame.ZDir.Normalized();
            Mat4d Turned(double t) => Mat4d.Rotate(Vec3d.UnitY, MathX.TwoPi * t) * Mat4d.Rotate(Vec3d.UnitZ, 90 * deg * t);
            Vec3d On(double t) { double a = Math.PI - MathX.TwoPi * t; return new Vec3d(10 + 10 * Math.Cos(a), 0, 10 * Math.Sin(a)); }
            Vec3d Middle(double t) => On(t) + Turned(t).TransformVector(middle);
            double Rate(double t) { double h = 1e-6; return Vec3d.Dot((Middle(t + h) - Middle(t - h)) / (2 * h), Turned(t).TransformVector(normal)); }
            const int steps = 4000;
            double held = 0;
            for (int i = 0; i <= steps; i++) held += (i == 0 || i == steps ? 1 : i % 2 == 1 ? 4 : 2) * Rate((double)i / steps);
            held *= Math.PI / (3.0 * steps);
            Assert.RelNear(held, b.MassProperties(made).Volume, 1e-7, "a leaning rod to one side, twisted a quarter turn round a circle");
            if (occ != null) Assert.True(occ.IsValid(occ.Deserialize(b.ToOpenCascade(made)), out var fault), $"a leaning rod to one side: OpenCascade finds fault with it ({fault})");
        }
        if (occ == null) return;
        using var k = new HybridKernel(occ);
        try { k.Sweep(leaning, ring, new SweepOptions { TwistAngle = 90 * deg }); Assert.True(false, "the combined kernel made a leaning rod twisted a quarter turn round a circle"); }
        catch (KernelException e) { Assert.True(e.Message.Contains("leaning another way"), e.Message); }
        Assert.True(((HybridShape)k.Sweep(square, ring, new SweepOptions { TwistAngle = 45 * deg })).IsNative, "a square twisted an eighth round a circle is the Tarazed kernel's own");
    }

    /// <summary>
    /// A profile that keeps its direction along a path that turns back through the profile's own plane has no
    /// proper body: where the path runs along that plane the profile moves edge on and sweeps nothing, and beyond
    /// it comes back through what it has swept. Refused by the Tarazed kernel, and by the combined one as well, which
    /// used to hand it on: OpenCascade gives back a skin that passes through itself and calls it valid. (A rod of
    /// radius 1.5 taken that way round half a circle of radius 10 fills 141.17 mm³; OpenCascade's holds none.)
    /// Short of that turn, the sweep is made as before.
    /// </summary>
    [Test]
    public static void AProfileThatKeepsItsDirectionIsNotTakenBackThroughItsOwnPlane()
    {
        var b = K.Brep;
        OcctKernel.TryCreate(out var occ, out _);
        using var closing = occ;
        var rod = new PlanarProfile(Frame3d.XY, new Region2d(new Loop2d(new Curve2d[] { new CircleSeg2d(new Vec2d(0, 0), 1.5, 0, false) })));
        var xz = new Frame3d(Vec3d.Zero, Vec3d.UnitX, Vec3d.UnitZ);
        Path3d Arc(double degrees) => new(new PlanarCurve3d(xz, new ArcSeg2d(new Vec2d(10, 0), 10, Math.PI, -degrees * Math.PI / 180)));
        var keeps = new SweepOptions { Orientation = SweepOrientation.Parallel };
        // 81 degrees of arc: every slice of it is the rod's own outline, so it holds the outline's area times its rise.
        var made = b.Sweep(rod, Arc(81), keeps);
        K.Check(made, "a rod keeping its direction along 81 degrees of arc");
        Assert.RelNear(Math.PI * 2.25 * 10 * Math.Sin(81 * Math.PI / 180), b.MassProperties(made).Volume, 1e-9, "a rod keeping its direction along 81 degrees of arc");
        foreach (double degrees in new[] { 120.0, 180, 360 })
        {
            try { b.Sweep(rod, Arc(degrees), keeps); Assert.True(false, $"a rod keeping its direction along {degrees} degrees of arc was made"); }
            catch (KernelException e) { Assert.True(e.Message.Contains("turns back through the profile's own plane"), e.Message); }
            if (occ == null) continue;
            using var k = new HybridKernel(occ);
            try { k.Sweep(rod, Arc(degrees), keeps); Assert.True(false, $"the combined kernel made a rod keeping its direction along {degrees} degrees of arc"); }
            catch (KernelException e) { Assert.True(e.Message.Contains("turns back through the profile's own plane"), e.Message); }
        }
    }

    /// <summary>
    /// Sweeps that have no proper body are refused, and the refusal is the answer: the combined kernel does not
    /// hand them to OpenCascade, which returns a skin that passes through itself (and mostly calls it valid).
    /// What OpenCascade 7.6 gave for each of these is in the comment at each; "counted" is the volume of every
    /// place the profile comes to, from twenty million points.
    /// </summary>
    [Test]
    public static void SweepsThatHaveNoBodyAreRefusedForGood()
    {
        var b = K.Brep;
        OcctKernel.TryCreate(out var occ, out _);
        // (The combined kernel closes the OpenCascade one with itself.)
        using var both = occ != null ? new HybridKernel(occ) : null;
        Vec2d P(double x, double y) => new(x, y);
        PlanarProfile Rod(double r) => new(Frame3d.XY, new Region2d(new Loop2d(new Curve2d[] { new CircleSeg2d(P(0, 0), r, 0, false) })));
        var oblong = new PlanarProfile(Frame3d.XY, new Region2d(new Loop2d(new Curve2d[] { new LineSeg2d(P(-3, -1), P(3, -1)), new LineSeg2d(P(3, -1), P(3, 1)), new LineSeg2d(P(3, 1), P(-3, 1)), new LineSeg2d(P(-3, 1), P(-3, -1)) })));
        var xz = new Frame3d(Vec3d.Zero, Vec3d.UnitX, Vec3d.UnitZ);
        Curve3d L(double x0, double y0, double x1, double y1) => new PlanarCurve3d(xz, new LineSeg2d(P(x0, y0), P(x1, y1)));
        Curve3d A(double cx, double cy, double r, double from, double sweep) => new PlanarCurve3d(xz, new ArcSeg2d(P(cx, cy), r, from, sweep));
        var plain = new SweepOptions();
        foreach (var (what, profile, path, says) in new (string, PlanarProfile, Path3d, string)[]
        {
            // OpenCascade: 177.65 mm³, "valid" (the part that went backwards counted off); counted 185.6.
            ("a rod of radius 3 round half a circle of radius 2", Rod(3), new Path3d(A(2, 0, 2, Math.PI, -Math.PI)), "would fold over itself"),
            // OpenCascade: 37.70 mm³, a body its own check rejects; counted 40.9.
            ("an oblong 6 wide round a quarter circle of radius 2", oblong, new Path3d(A(2, 0, 2, Math.PI, -Math.PI / 2)), "would fold over itself"),
            // OpenCascade: 22.21 mm³, "valid"; counted 22.71.
            ("a rod of radius 1.5 along an S of two arcs of radius 1", Rod(1.5), new Path3d(A(1, 0, 1, Math.PI, -Math.PI / 2), A(1, 2, 1, -Math.PI / 2, Math.PI / 2)), "would fold over itself"),
            // OpenCascade: -22.83 mm³, "valid"; counted 86.0. (The profile lies wholly beyond the arc's middle and comes back through the straight part.)
            ("a square set 20 to the side along a line and round a quarter circle of radius 10", new PlanarProfile(Frame3d.XY, new Region2d(new Loop2d(new Curve2d[] { new LineSeg2d(P(19, -1), P(21, -1)), new LineSeg2d(P(21, -1), P(21, 1)), new LineSeg2d(P(21, 1), P(19, 1)), new LineSeg2d(P(19, 1), P(19, -1)) }))),
                new Path3d(L(0, 0, 0, 10), A(10, 10, 10, Math.PI, -Math.PI / 2)), "would fold over itself"),
            // OpenCascade: 344.02 mm³, invalid; counted 182.1.
            ("an oblong 6 wide up 10, across 1 and down again", oblong, new Path3d(L(0, 0, 0, 10), L(0, 10, 1, 10), L(1, 10, 1, 0)), "would cross the cut at the next corner"),
            // OpenCascade: 2927.66 mm³, invalid. (The mitre of a bar 6 wide bent back to 5 degrees of itself is 69 long, the bars 10.)
            ("an oblong 6 wide up 10 and back down at 175 degrees", oblong, new Path3d(L(0, 0, 0, 10), L(0, 10, 0.8, 0.5)), "would cross the cut at the next corner"),
            ("a rod up 10 and straight back down", Rod(1), new Path3d(L(0, 0, 0, 10), L(0, 10, 0, 2)), "turns straight back on itself"),
            // OpenCascade: a body of no volume, invalid.
            ("an oblong along a line in its own plane", oblong, new Path3d(L(0, 0, 10, 0).Reversed().Reversed(), new Polyline3d(new List<Vec3d> { new(10, 0, 0), new(20, 0, 0) })), "lies along the path"),
            // OpenCascade: 104.10 mm³, "valid" (where the rod crosses itself counted twice); counted 98.79.
            ("a rod up 10, round a loop and back across itself", Rod(1), new Path3d(L(0, 0, 0, 10), A(3, 10, 3, Math.PI, -1.5 * Math.PI), L(3, 7, -6, 7)), "would pass through itself"),
        })
        {
            try { b.Sweep(profile, path, plain); Assert.True(false, what + " was made"); }
            catch (KernelException e) { Assert.True(e.Message.Contains(says), what + ": " + e.Message); }
            if (both == null) continue;
            try { both.Sweep(profile, path, plain); Assert.True(false, "the combined kernel made " + what); }
            catch (KernelException e) { Assert.True(e.Message.Contains(says), what + ", the combined kernel: " + e.Message); }
        }
        if (both == null) return;
        // Not of that kind, and handed on as before: a twist between two corners too close together for it to
        // rest at both. (OpenCascade twists through the corners; its body is valid.)
        var handed = (HybridShape)both.Sweep(oblong, new Path3d(L(0, 0, 0, 10), L(0, 10, 1, 10), L(1, 10, 1, 0)), new SweepOptions { TwistAngle = Math.PI / 2 });
        Assert.True(!handed.IsNative, "a twist between corners too close together is still OpenCascade's");
    }

    /// <summary>
    /// What looks like such a sweep and is not. A wire bent back to within five degrees of itself has its mitre
    /// like any corner (a spike 23 times the wire's radius long), and holds the wire's area times the path's
    /// length; corners were refused past 170 degrees, and are mitred now up to 179. And a profile that lies wholly
    /// beyond the middle of an arc that is all of the path goes round it backwards, which is no fold: it is the
    /// turned body of that profile, its two ends facing the other way.
    /// </summary>
    [Test]
    public static void AHairpinHasItsMitreAndAProfileBeyondTheMiddleOfAnArcGoesRoundIt()
    {
        var b = K.Brep;
        OcctKernel.TryCreate(out var occ, out _);
        using var closing = occ;
        Vec2d P(double x, double y) => new(x, y);
        var wire = new PlanarProfile(Frame3d.XY, new Region2d(new Loop2d(new Curve2d[] { new CircleSeg2d(P(0, 0), 0.5, 0, false) })));
        var xz = new Frame3d(Vec3d.Zero, Vec3d.UnitX, Vec3d.UnitZ);
        foreach (double degrees in new[] { 172.0, 175, 178 })
        {
            double back = (180 - degrees) * Math.PI / 180;
            var hairpin = new Path3d(new PlanarCurve3d(xz, new LineSeg2d(P(0, 0), P(0, 100))), new PlanarCurve3d(xz, new LineSeg2d(P(0, 100), P(100 * Math.Sin(back), 100 - 100 * Math.Cos(back)))));
            var made = b.Sweep(wire, hairpin, new SweepOptions());
            string what = $"a wire bent back at {degrees} degrees";
            K.Check(made, what);
            Assert.Equal(1, b.Solids(made).Count, what + ": one body");
            Assert.RelNear(Math.PI * 0.25 * 200, b.MassProperties(made).Volume, 1e-9, what);
            Assert.Equal(0, K.OpenEdges(b.Tessellate(made, TessellationOptions.Default)), what + ": open edges in the mesh");
            if (occ != null) Assert.True(occ.IsValid(occ.Deserialize(b.ToOpenCascade(made)), out var fault), $"{what}: OpenCascade finds fault with it ({fault})");
        }
        // A square 2 x 2 standing 20 from where the path starts, on the far side of the middle of an arc of radius
        // 10: it goes round the same middle at radius 10 the other way. Half a circle, and the whole of one.
        var far = new PlanarProfile(Frame3d.XY, new Region2d(new Loop2d(new Curve2d[] { new LineSeg2d(P(19, -1), P(21, -1)), new LineSeg2d(P(21, -1), P(21, 1)), new LineSeg2d(P(21, 1), P(19, 1)), new LineSeg2d(P(19, 1), P(19, -1)) })));
        foreach (var (what, turn, faces) in new[] { ("half a circle", Math.PI, 6), ("a whole circle", MathX.TwoPi, 4) })
        {
            var made = b.Sweep(far, new Path3d(new PlanarCurve3d(xz, new ArcSeg2d(P(10, 0), 10, Math.PI, -turn))), new SweepOptions());
            K.Check(made, "a square beyond the middle of " + what);
            Assert.Equal(faces, b.FaceCount(made), what + ": faces");
            Assert.RelNear(4 * 10 * turn, b.MassProperties(made).Volume, 1e-12, "a square beyond the middle of " + what);
            if (occ != null) Assert.True(occ.IsValid(occ.Deserialize(b.ToOpenCascade(made)), out var fault), $"a square beyond the middle of {what}: OpenCascade finds fault with it ({fault})");
        }
    }

    /// <summary>
    /// The last two kinds of sweep that went to OpenCascade for want of a way to make them. Between two corners too
    /// close together for the profile to be twisted or to change its size on the way from one to the other, it
    /// does neither: the whole stretch rests, like the ends of a longer one, and the twist is made along the rest
    /// of the path. (A jog of 1.5 in a path of 21.5, an oblong 6 x 2 twisted a quarter turn: the oblong's area
    /// times the path's length, 258 mm³. OpenCascade's body for it holds -259.29 and is called valid.) And a
    /// profile wholly beyond the middle of a bend that is all of the path goes round it backwards, twisted or
    /// changing its size like any other: what it holds is its area times how fast its middle goes through its own
    /// plane, added up along the path.
    /// </summary>
    [Test]
    public static void ATwistRestsBetweenCloseCornersAndGoesRoundABendFromBeyondItsMiddle()
    {
        var b = K.Brep;
        OcctKernel.TryCreate(out var occ, out _);
        using var both = occ != null ? new HybridKernel(occ) : null;
        Vec2d P(double x, double y) => new(x, y);
        var xz = new Frame3d(Vec3d.Zero, Vec3d.UnitX, Vec3d.UnitZ);
        Curve3d L(double x0, double y0, double x1, double y1) => new PlanarCurve3d(xz, new LineSeg2d(P(x0, y0), P(x1, y1)));
        PlanarProfile Rect(double x0, double x1, double y0, double y1) => new(Frame3d.XY, new Region2d(new Loop2d(new Curve2d[] { new LineSeg2d(P(x0, y0), P(x1, y0)), new LineSeg2d(P(x1, y0), P(x1, y1)), new LineSeg2d(P(x1, y1), P(x0, y1)), new LineSeg2d(P(x0, y1), P(x0, y0)) })));
        var oblong = Rect(-3, 3, -1, 1);
        var quarter = new SweepOptions { TwistAngle = Math.PI / 2 };
        void Made(string what, PlanarProfile profile, Path3d path, SweepOptions options, double holds, double within)
        {
            var made = b.Sweep(profile, path, options);
            K.Check(made, what);
            Assert.Equal(1, b.Solids(made).Count, what + ": one body");
            if (holds > 0) Assert.RelNear(holds, b.MassProperties(made).Volume, within, what);
            if (occ != null) Assert.True(occ.IsValid(occ.Deserialize(b.ToOpenCascade(made)), out var fault), $"{what}: OpenCascade finds fault with it ({fault})");
            if (both != null) Assert.True(both.Sweep(profile, path, options) is HybridShape { IsNative: true }, what + ": the Tarazed kernel's own with OpenCascade behind it");
        }
        var jog = new Path3d(L(0, 0, 0, 10), L(0, 10, 1.5, 10), L(1.5, 10, 1.5, 20));
        Made("an oblong along a jog of 1.5, twisted a quarter turn", oblong, jog, quarter, 12 * 21.5, 1e-8);
        Made("an oblong along a jog of 1.5, growing by half", oblong, jog, new SweepOptions { EndScale = 1.5 }, 0, 0);
        // (Corners the same way round: across 6.3 there is room for the two cuts not to cross, and none between them.)
        Made("an oblong up 10, across 6.3 and down, twisted a quarter turn", oblong, new Path3d(L(0, 0, 0, 10), L(0, 10, 6.3, 10), L(6.3, 10, 6.3, 0)), quarter, 12 * 26.3, 1e-8);
        // Still not made this way, and still handed on, not refused for good: across 1 the two cuts cross inside the
        // oblong (OpenCascade twists through the corners instead: 249.14 mm³, valid), and along three stretches of 2
        // there is nowhere left to twist.
        foreach (var (what, path) in new[] { ("across 1", new Path3d(L(0, 0, 0, 10), L(0, 10, 1, 10), L(1, 10, 1, 0))), ("three stretches of 2", new Path3d(L(0, 0, 0, 2), L(0, 2, 2, 2), L(2, 2, 2, 4))) })
        {
            try { b.Sweep(oblong, path, quarter); Assert.True(false, "twisted " + what + " was made"); }
            catch (KernelException e) { Assert.True(e.Message.Contains("too close together") && !PathSweeps.HasNoBody(e), what + ": " + e.Message); }
            if (both != null) Assert.True(both.Sweep(oblong, path, quarter) is HybridShape { IsNative: false }, "twisted " + what + " is still OpenCascade's");
        }

        // A square 2 x 2 standing 20 from where the path starts, beyond the middle of an arc of radius 10. Twisted
        // about the direction the path sets out in and grown about the path's start, as every profile is.
        var far = Rect(19, 21, -1, 1);
        foreach (var (what, turn, twist, size) in new[]
        {
            ("round half a circle, twisted an eighth of a turn", Math.PI, Math.PI / 4, 1.0),
            ("round half a circle, growing by a fifth", Math.PI, 0.0, 1.2),
            ("round a quarter circle, twisted a twelfth of a turn and shrinking by a fifth", Math.PI / 2, Math.PI / 6, 0.8),
            ("round a whole circle, twisted an eighth of a turn", MathX.TwoPi, Math.PI / 4, 1.0),
        })
        {
            Mat4d Turned(double t) => Mat4d.Rotate(Vec3d.UnitY, turn * t) * Mat4d.Rotate(Vec3d.UnitZ, twist * t);
            Vec3d On(double t) { double a = Math.PI - turn * t; return new Vec3d(10 + 10 * Math.Cos(a), 0, 10 * Math.Sin(a)); }
            double Size(double t) => 1 + (size - 1) * t;
            Vec3d Middle(double t) => On(t) + Turned(t).TransformVector(new Vec3d(20, 0, 0)) * Size(t);
            double Rate(double t) { double h = 1e-6; return Size(t) * Size(t) * Vec3d.Dot((Middle(t + h) - Middle(t - h)) / (2 * h), Turned(t).TransformVector(Vec3d.UnitZ)); }
            const int steps = 4000;
            double held = 0;
            for (int i = 0; i <= steps; i++) held += (i == 0 || i == steps ? 1 : i % 2 == 1 ? 4 : 2) * Rate((double)i / steps);
            held = Math.Abs(held * 4 / (3.0 * steps));
            Made("a square beyond the middle of an arc, " + what, far, new Path3d(new PlanarCurve3d(xz, new ArcSeg2d(P(10, 0), 10, Math.PI, -turn))), new SweepOptions { TwistAngle = twist, EndScale = size }, held, 1e-7);
        }
    }

    /// <summary>
    /// A twist or a changing size along a path with a corner. A mitre is one flat cut on which both bars end in
    /// the same outline, which only bars that are the same all along where the cut passes can do; so the twist
    /// rests round the corner, for as far along each bar as the profile's widest point reaches when laid onto the
    /// cut and a twentieth more, and is shared out over the rest of the path. A bar 4 × 2 up 10 and across 10 with
    /// a twist of one radian: the bar's widest point is √5 from the path and the corner is square, so 1.05·√5 of
    /// each bar rests; its sides there are flat, and between them it twists half a radian on each bar. Its volume
    /// is its area times the path's length whatever the twist, and all of the twist is there at the end.
    /// (Refused before, and made by OpenCascade, whose bars go on twisting through the cut and so do not end on
    /// it in one outline on the inside of the bend.)
    /// </summary>
    [Test]
    public static void ATwistOrAChangingSizeRestsRoundACorner()
    {
        var b = K.Brep;
        OcctKernel.TryCreate(out var occ, out _);
        using var closing = occ;
        Vec2d P(double x, double y) => new(x, y);
        var disc = new PlanarProfile(Frame3d.XY, new Region2d(new Loop2d(new Curve2d[] { new ArcSeg2d(P(0, 0), 2, 0, MathX.TwoPi) })));
        var bar = new PlanarProfile(Frame3d.XY, new Region2d(new Loop2d(new Curve2d[] { new LineSeg2d(P(-2, -1), P(2, -1)), new LineSeg2d(P(2, -1), P(2, 1)), new LineSeg2d(P(2, 1), P(-2, 1)), new LineSeg2d(P(-2, 1), P(-2, -1)) })));
        var corner = new Path3d(new Polyline3d(new List<Vec3d> { Vec3d.Zero, new Vec3d(0, 0, 10), new Vec3d(10, 0, 10) }));
        void Handed(Shape made, double volume, string what)
        {
            if (occ == null) return;
            var theirs = occ.Deserialize(b.ToOpenCascade(made));
            Assert.True(occ.IsValid(theirs, out var problem), $"{what}: OpenCascade finds fault with it ({problem})");
            Assert.RelNear(volume, occ.MassProperties(theirs).Volume, 1e-6, what + ": volume as OpenCascade measures it");
        }

        const double twist = 1;
        var twisted = b.Sweep(bar, corner, new SweepOptions { TwistAngle = twist });
        K.Check(twisted, "bar twisted round a corner");
        Assert.RelNear(8 * 20, b.MassProperties(twisted).Volume, 1e-7, "bar twisted round a corner: its area times the path");
        var faces = ((BrepShape)twisted).Solids[0].Faces;
        Assert.Equal(2 + 2 * 4, faces.Count(f => f.Surface is PlaneSurface), "flat: the two ends, and four sides of each bar where it rests at the corner");
        Assert.Equal(2 * 4, faces.Count(f => f.Surface is not PlaneSurface), "twisting: four sides of each bar away from the corner");
        // The far end: the profile turned as the path turned (a quarter turn about Y at the corner: x to −z) after
        // the whole twist about the way it set out. Its corner (2, 1) is at (10, y′, 10 − x′).
        double x = 2 * Math.Cos(twist) - Math.Sin(twist), y = 2 * Math.Sin(twist) + Math.Cos(twist);
        Assert.True(((BrepShape)twisted).Edges().Any(e => Vec3d.Distance(e.V0.P, new Vec3d(10, y, 10 - x)) < 1e-9), "all of the twist is there at the end");
        // Where the twist rests: at the corner the bars are as they were 1.05·√5 before it, half the twist made.
        double rest = 1.05 * Math.Sqrt(5), xh = 2 * Math.Cos(twist / 2) - Math.Sin(twist / 2), yh = 2 * Math.Sin(twist / 2) + Math.Cos(twist / 2);
        Assert.True(((BrepShape)twisted).Edges().Any(e => Vec3d.Distance(e.V0.P, new Vec3d(xh, yh, 10 - rest)) < 1e-9), "half the twist made where the first bar comes to rest");
        Handed(twisted, 160, "bar twisted round a corner");

        // A rod of radius 2 growing to one and a half times its size: 1.05·1.5·2 of each bar rests (the reach is
        // taken at the largest size), at 1.25 times, and each bar grows evenly over the 6.85 before and after.
        var growing = b.Sweep(disc, corner, new SweepOptions { EndScale = 1.5 });
        K.Check(growing, "rod growing round a corner");
        double still = 1.05 * 1.5 * 2, moving = 10 - still;
        double want = Math.PI * 4 * (moving * (1 + 1.25 + 1.25 * 1.25) / 3 + 2 * still * 1.25 * 1.25 + moving * (1.25 * 1.25 + 1.25 * 1.5 + 1.5 * 1.5) / 3);
        Assert.RelNear(want, b.MassProperties(growing).Volume, 1e-9, "rod growing round a corner");
        Assert.Equal(2, ((BrepShape)growing).Solids[0].Faces.Count(f => f.Surface is CylinderSurface), "round and straight where it rests");
        Handed(growing, want, "rod growing round a corner");

        // Both at once, and two corners.
        var zigzag = new Path3d(new Polyline3d(new List<Vec3d> { Vec3d.Zero, new Vec3d(0, 0, 12), new Vec3d(14, 0, 12), new Vec3d(14, 10, 20) }));
        var both = b.Sweep(bar, zigzag, new SweepOptions { TwistAngle = -2, EndScale = 0.6 });
        K.Check(both, "bar twisted and shrinking round two corners");
        Handed(both, b.MassProperties(both).Volume, "bar twisted and shrinking round two corners");

        // Corners closer together than the profile can come to rest between them. A jog of 3: the stretch between
        // rests as a whole and the twist is made along the others (since v109; it was refused). Up, 1 across and
        // down again: there the cuts at the two corners cross inside the bar, which is said, not made.
        var jogged = new Path3d(new Polyline3d(new List<Vec3d> { Vec3d.Zero, new Vec3d(0, 0, 10), new Vec3d(3, 0, 10), new Vec3d(3, 0, 20) }));
        var along = b.Sweep(bar, jogged, new SweepOptions { TwistAngle = twist });
        K.Check(along, "bar twisted along a jog of 3");
        Assert.RelNear(8 * 23.0, b.MassProperties(along).Volume, 1e-8, "bar twisted along a jog of 3");
        var cramped = new Path3d(new Polyline3d(new List<Vec3d> { Vec3d.Zero, new Vec3d(0, 0, 10), new Vec3d(1, 0, 10), new Vec3d(1, 0, 0) }));
        try { b.Sweep(bar, cramped, new SweepOptions { TwistAngle = twist }); Assert.True(false, "made up, 1 across and down"); }
        catch (KernelException e) { Assert.True(e.Message.Contains("too close together"), e.Message); }
        if (occ == null) return;
        using var k = new HybridKernel(occ);
        Assert.True(((HybridShape)k.Sweep(bar, corner, new SweepOptions { TwistAngle = twist })).IsNative, "the combined kernel: the Tarazed kernel's own shape now");
    }
}
