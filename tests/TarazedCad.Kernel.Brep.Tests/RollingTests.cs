using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Kernel.Brep;
using TarazedCad.Kernel.Occt;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>
/// Rounds along curved edges that have no exact form, made by rolling a ball along the edge (Rolling.cs): against
/// what a rolled ball must do, and against OpenCascade.
/// </summary>
public static class RollingTests
{
    private sealed record Case(string Name, Shape Body, Func<Vec3d, bool> Edge, double Radius, bool Outside);

    private static Shape Post => K.Brep.Cylinder(Frame3d.XY, 6, 20);
    /// <summary>The post cut off at a slant: its top rim is an ellipse.</summary>
    private static Shape Slanted => K.Brep.Split(Post, new Plane3d(new Vec3d(0, 0, 12), new Vec3d(0.4, 0, 1).Normalized())).Negative!;

    /// <summary>A round bar along x with a hole drilled across it along z; the bar turned about its own axis, which moves its seam.</summary>
    private static Shape Drilled(double turn)
    {
        var b = K.Brep;
        var bar = b.Transform(b.Cylinder(Frame3d.XY.Offset(-20), 8, 40), Mat4d.Rotate(Vec3d.UnitX, turn) * Mat4d.Rotate(Vec3d.UnitY, Math.PI / 2));
        return b.Boolean(BooleanOp.Subtract, bar, new[] { b.Cylinder(Frame3d.XY.Offset(-20), 3, 40) });
    }

    private static IEnumerable<Case> Cases()
    {
        var b = K.Brep;
        PlanarProfile Disc(double z, double r, double cx = 0) => new(Frame3d.XY.Offset(z), new Region2d(Loop2d.Circle(new Vec2d(cx, 0), r)));
        var ball = b.Boolean(BooleanOp.Subtract, b.Sphere(Vec3d.Zero, 8), new[] { b.Box(new Frame3d(new Vec3d(-20, -20, 4), Vec3d.UnitX, Vec3d.UnitY), 40, 40, 20) });
        var oblique = b.Loft(new[] { Disc(0, 5), Disc(10, 3, 2) }, new LoftOptions());
        var block = b.Box(new Frame3d(new Vec3d(-20, -15, -10), Vec3d.UnitX, Vec3d.UnitY), 40, 30, 10);
        var leaning = b.Boolean(BooleanOp.Union, block, new[] { b.Transform(b.Cylinder(Frame3d.XY.Offset(-5), 5, 20), Mat4d.Rotate(Vec3d.UnitY, 0.35)) });
        yield return new("post cut at a slant, its rim", Slanted, m => m.Z > 8, 1.5, true);
        yield return new("ball cut flat, its rim", ball, m => Math.Abs(m.Z - 4) < 1e-6, 1.0, true);
        yield return new("lofted cone off centre, top rim", oblique, m => Math.Abs(m.Z - 10) < 1e-6, 0.8, true);
        yield return new("lofted cone off centre, bottom rim", oblique, m => Math.Abs(m.Z) < 1e-6, 1.0, true);
        yield return new("leaning post on a block, its foot", leaning, m => Math.Abs(m.Z) < 1e-6 && m.Length < 8, 1.5, false);
        // The saddle where a hole crosses a round bar: one closed edge, or (where the bar's own seam runs through
        // the hole's mouth) a run of two.
        yield return new("hole across a bar, a mouth in one edge", Drilled(0.7), m => m.Z > 6 && Math.Abs(m.X) < 3.5 && Math.Abs(m.Y) < 3.5, 1.0, true);
        yield return new("hole across a bar, a mouth in two edges", Drilled(0), m => m.Z < -6 && Math.Abs(m.X) < 3.5 && Math.Abs(m.Y) < 3.5, 1.0, true);
        // Edges that end at corners where a third face comes in: the round runs out through that face.
        var lengthwise = new Plane3d(Vec3d.Zero, Vec3d.UnitY);
        yield return new("half the slanted post, its rim", b.Split(Slanted, lengthwise).Positive!, m => m.Z > 8 && m.Y > 1, 1.5, true);
        yield return new("the slanted post cut askew, its rim", b.Split(Slanted, new Plane3d(new Vec3d(1, 2, 0), new Vec3d(0.3, 1, 0.2).Normalized())).Positive!, m => m.Z > 8 && Math.Abs(Math.Sqrt(m.X * m.X + m.Y * m.Y) - 6) < 1e-6, 1.5, true);
        yield return new("half the drilled bar, a mouth", b.Split(Drilled(0.7), lengthwise).Positive!, m => m.Z > 6 && Math.Abs(m.X) < 3.5 && m.Y > 0.5 && m.Y < 3.5, 1.0, true);
        yield return new("half the leaning post, its foot", b.Split(leaning, lengthwise).Positive!, m => Math.Abs(m.Z) < 1e-6 && m.Length < 8 && m.Y > 0.5, 1.5, false);
        // A straight edge between a flat face and a round one (a flat milled down the side of a post).
        yield return new("a flat on a post, its long edge", b.Split(Post, new Plane3d(new Vec3d(3, 0, 0), Vec3d.UnitX)).Negative!, m => Math.Abs(m.X - 3) < 1e-6 && Math.Abs(m.Z - 10) < 1e-6 && m.Y > 1, 1.0, true);
    }

    [Test]
    public static void ARolledRoundTouchesBothFacesAllTheWay()
    {
        var b = K.Brep;
        OcctKernel.TryCreate(out var occ, out _);
        using var closing = occ;
        int compared = 0;
        foreach (var c in Cases())
        {
            var edges = BlendCases.Pick(c.Body, c.Edge);
            Assert.Equal(c.Name.EndsWith("two edges") ? 2 : 1, edges.Count, c.Name + ": the edges picked");
            var body = (BrepShape)c.Body;
            var edge = body.Edges()[edges[0]];
            var beside = body.Faces.Where(f => f.Loops.SelectMany(l => l.Coedges).Any(x => ReferenceEquals(x.Edge, edge))).ToList();
            Assert.Equal(2, beside.Count);
            var made = (BrepShape)b.Fillet(c.Body, edges, c.Radius);
            double before = b.MassProperties(c.Body).Volume, after = K.Check(made, c.Name, null, 0.02).Volume;
            Assert.True(c.Outside ? after < before : after > before, c.Name + ": an outside edge loses material, an inside one gains it");
            // The faces are all still there; the round is new, in one piece (a run with ends), two or three.
            var round = made.Faces.Where(f => f.Surface is LoftSurface l && l.Curves.Count > 8).ToList();
            // (Along a straight edge the ball's centre goes straight, and the round is a piece of a cylinder, exactly.)
            bool straight = edge.Curve is Line3;
            if (straight) round = made.Faces.Where(f => f.Surface is CylinderSurface rod && Math.Abs(rod.A.Length - c.Radius) < 1e-12 && Vec3d.Cross(rod.C, ((Line3)edge.Curve!).D).Length < 1e-12).ToList();
            Assert.Equal(straight, !made.Faces.Any(f => f.Surface is LoftSurface), c.Name + ": a cylinder along a straight edge, a surface through the ball's arcs along any other");
            Assert.True(round.Count is >= 1 and <= 3 && b.FaceCount(made) == b.FaceCount(c.Body) + round.Count, c.Name + ": the faces of the round");
            // Every point of the round lies on a ball of the radius that touches both faces: step the radius back
            // along the round's own normal (into the body from an outside edge's round, out of it from an inside
            // one's) and the point reached is the radius away from each face's surface.
            double worst = 0;
            foreach (var f in round)
            {
                // (The surface through the arcs is addressed 0 … 1 both ways; the cylinder by its own angle and
                // length, over the rectangle the face takes up.)
                var corners = f.Loops.SelectMany(l => l.Coedges).SelectMany(x => new[] { x.UvStart, x.UvEnd }).ToList();
                double u0 = straight ? corners.Min(q => q.X) : 0, u1 = straight ? corners.Max(q => q.X) : 1, v0 = straight ? corners.Min(q => q.Y) : 0, v1 = straight ? corners.Max(q => q.Y) : 1;
                for (int i = 0; i <= 12; i++)
                    for (int j = 0; j <= 60; j++)
                    {
                        double u = u0 + (u1 - u0) * i / 12.0, v = v0 + (v1 - v0) * (j + 0.37) / 61.0;
                        var centre = f.Surface.At(u, v) - f.Outward(u, v).Normalized() * (c.Outside ? c.Radius : -c.Radius);
                        foreach (var face in beside)
                            worst = Math.Max(worst, Math.Abs(Math.Abs(face.Surface.Offset(centre, new Vec2d(double.NaN, double.NaN))) - c.Radius));
                    }
            }
            Assert.True(worst < 2e-6, $"{c.Name}: the round is that of a rolled ball (off by {worst:E2})");
            // Saved and loaded: the same body.
            Assert.RelNear(after, b.MassProperties(b.Deserialize(b.Serialize(made))).Volume, 1e-12, c.Name + ": saved and loaded");
            if (occ == null) continue;
            // OpenCascade takes it as a sound body of the same volume,
            var handed = occ.Deserialize(b.ToOpenCascade(made));
            Assert.True(occ.IsValid(handed, out var problem), $"{c.Name}: OpenCascade finds fault with the result ({problem})");
            Assert.RelNear(after, occ.MassProperties(handed).Volume, 1e-6, c.Name + ": volume as OpenCascade measures it");
            // and its own round of the same edge is the same to within what its fitted surface allows (a few
            // thousandths of a millimetre off the rolled ball's; on the ball cut flat, where its round is an exact
            // piece of a ring, the two agree to a part in ten million).
            var theirs = occ.Fillet(occ.Deserialize(b.ToOpenCascade(c.Body)), edges, c.Radius);
            Assert.RelNear(occ.MassProperties(theirs).Volume, after, c.Name.StartsWith("ball") ? 1e-7 : 1e-4, c.Name + ": volume against OpenCascade's own");
            compared++;
        }
        Assert.True(occ == null || compared == 12);
    }

    [Test]
    public static void RolledAndExactRoundsGoTogether()
    {
        var b = K.Brep;
        // The slanted post's rim (rolled) and its foot (an exact piece of a ring), picked together.
        var both = BlendCases.Pick(Slanted, m => m.Z > 8 || Math.Abs(m.Z) < 1e-6);
        Assert.Equal(2, both.Count);
        var made = (BrepShape)b.Fillet(Slanted, both, 1.5);
        double rimOnly = b.MassProperties(b.Fillet(Slanted, BlendCases.Pick(Slanted, m => m.Z > 8), 1.5)).Volume;
        double footOnly = b.MassProperties(b.Fillet(Slanted, BlendCases.Pick(Slanted, m => Math.Abs(m.Z) < 1e-6), 1.5)).Volume;
        double whole = b.MassProperties(Slanted).Volume;
        Assert.RelNear(rimOnly + footOnly - whole, K.Check(made, "rim and foot", null, 0.02).Volume, 1e-9, "each round takes off what it does alone");
        Assert.True(made.Faces.Any(f => f.Surface is TorusSurface) && made.Faces.Any(f => f.Surface is LoftSurface));
        if (!OcctKernel.TryCreate(out var occ, out _)) return;
        // The combined kernel: a rolled round is the Tarazed kernel's own.
        using var k = new HybridKernel(occ!);
        var post = k.Cylinder(Frame3d.XY, 6, 20);
        var cut = k.Split(post, new Plane3d(new Vec3d(0, 0, 12), new Vec3d(0.4, 0, 1).Normalized())).Negative!;
        var rounded = k.Fillet(cut, both, 1.5);
        Assert.True(((HybridShape)rounded).IsNative);
    }

    [Test]
    public static void ARunOfEdgesIsRoundedWhole()
    {
        var b = K.Brep;
        // The bar's seam cuts the hole's lower mouth into two edges. Picking either one, or both, rounds the whole
        // mouth; and the round is the same as that of the upper mouth, which is one edge: the bar is the same
        // above and below.
        var body = Drilled(0);
        var lower = BlendCases.Pick(body, m => m.Z < -6 && Math.Abs(m.X) < 3.5 && Math.Abs(m.Y) < 3.5);
        var upper = BlendCases.Pick(body, m => m.Z > 6 && Math.Abs(m.X) < 3.5 && Math.Abs(m.Y) < 3.5);
        Assert.Equal(2, lower.Count); Assert.Equal(1, upper.Count);
        double both = K.Check(b.Fillet(body, lower, 1), "both edges of the mouth", null, 0.02).Volume;
        // (The same round, to within its fit: the ball's arcs are put where the surface needs them, counted from
        // the edge that was picked, and the last few fall a little differently.)
        Assert.RelNear(both, b.MassProperties(b.Fillet(body, new[] { lower[0] }, 1)).Volume, 1e-9, "the first edge alone");
        Assert.RelNear(both, b.MassProperties(b.Fillet(body, new[] { lower[1] }, 1)).Volume, 1e-9, "the second edge alone");
        Assert.RelNear(both, b.MassProperties(b.Fillet(body, upper, 1)).Volume, 1e-9, "the other mouth, in one edge");
        // Both mouths at once, and with the bar turned so that its seam misses the hole: the same again.
        double whole = b.MassProperties(body).Volume;
        Assert.RelNear(2 * both - whole, K.Check(b.Fillet(body, lower.Concat(upper).ToList(), 1), "both mouths", null, 0.02).Volume, 1e-9);
        var turned = Drilled(0.7);
        Assert.RelNear(both, b.MassProperties(b.Fillet(turned, BlendCases.Pick(turned, m => m.Z > 6 && Math.Abs(m.X) < 3.5 && Math.Abs(m.Y) < 3.5), 1)).Volume, 1e-9, "the bar turned");
    }

    [Test]
    public static void WhatARolledRoundDoesNotCoverIsRefused()
    {
        var b = K.Brep;
        var rim = BlendCases.Pick(Slanted, m => m.Z > 8);
        // Larger than the faces beside the edge can take.
        Assert.Throws<KernelException>(() => b.Fillet(Slanted, rim, 7), "a ball larger than the post");
        // (A chamfer along the ellipse is made the rolled way too: see ChainTests. One too large is refused like the round.)
        Assert.Throws<KernelException>(() => b.Chamfer(Slanted, rim, 7), "a chamfer larger than the post");
        // On half the post too, where the round would have to run out through the cut face.
        var half = b.Split(Slanted, new Plane3d(Vec3d.Zero, Vec3d.UnitY)).Positive!;
        Assert.Throws<KernelException>(() => b.Fillet(half, BlendCases.Pick(half, m => m.Z > 8 && m.Y > 1), 7), "a ball larger than the half post");
    }

    [Test]
    public static void ARoundRunsOutThroughTheFaceAtItsEnd()
    {
        var b = K.Brep;
        var lengthwise = new Plane3d(Vec3d.Zero, Vec3d.UnitY);
        // Half of a body that is the same on both sides of the cut: the round along the half edge takes off half
        // of what the round along the whole edge does, and ends on the cut face in the ball's own arc.
        foreach (var (name, whole, edge, radius) in new (string, Shape, Func<Vec3d, bool>, double)[]
        {
            ("slanted post", Slanted, m => m.Z > 8, 1.5),
            ("drilled bar", Drilled(0.7), m => m.Z > 6 && Math.Abs(m.X) < 3.5 && Math.Abs(m.Y) < 3.5, 1.0),
        })
        {
            var half = b.Split(whole, lengthwise).Positive!;
            // (On the half, the curved edge and not the straight ones the cut made.)
            var picked = BlendCases.Pick(half, m => edge(m) && m.Y > 0.4);
            Assert.Equal(1, picked.Count, name);
            var made = (BrepShape)b.Fillet(half, picked, radius);
            var all = BlendCases.Pick(whole, edge);
            Assert.Equal(1, all.Count, name + ": the whole edge");
            double full = b.MassProperties(b.Fillet(whole, all, radius)).Volume;
            Assert.RelNear(full / 2, K.Check(made, name + ", half", null, 0.02).Volume, 1e-8, name + ": half of the whole body's round");
            var ends = made.Edges().Where(e => e.Curve is Ellipse3 c && c.IsCircle(out double r) && Math.Abs(r - radius) < 1e-9 && Math.Abs(e.At(0.5 * (e.T0 + e.T1)).Y) < 1e-9).ToList();
            Assert.Equal(2, ends.Count, name + ": the round ends on the cut face in two arcs of the ball's radius");
            // The cut face (two faces, where the hole divides it) has those arcs in its outline in place of corners.
            var cutFaces = made.Faces.Where(f => f.Surface is PlaneSurface && Math.Abs(Math.Abs(f.Outward(0, 0).Normalized().Y) - 1) < 1e-9).ToList();
            Assert.True(ends.All(e => cutFaces.Any(f => f.Loops.SelectMany(l => l.Coedges).Any(c => ReferenceEquals(c.Edge, e)))), name + ": the cut face's outline");
        }
        // Cut askew, the end is no arc of a circle: a curve followed on both the round and the cut face.
        var askew = b.Split(Slanted, new Plane3d(new Vec3d(1, 2, 0), new Vec3d(0.3, 1, 0.2).Normalized())).Positive!;
        var rounded = (BrepShape)b.Fillet(askew, BlendCases.Pick(askew, m => m.Z > 8 && Math.Abs(Math.Sqrt(m.X * m.X + m.Y * m.Y) - 6) < 1e-6), 1.5);
        K.Check(rounded, "cut askew", null, 0.02);
        var roundFace = rounded.Faces.Single(f => f.Surface is LoftSurface);
        var endCurves = roundFace.Loops.SelectMany(l => l.Coedges).Where(c => c.Edge.Curve is BSpline3 && c.Pcurve is not Line2).Select(c => c.Edge).ToList();
        Assert.Equal(2, endCurves.Count, "two end curves");
        Vec3d on = new(1, 2, 0), normal = new Vec3d(0.3, 1, 0.2).Normalized();
        foreach (var e in endCurves)
            for (int i = 0; i <= 20; i++)
            {
                var p = e.At(e.T0 + (e.T1 - e.T0) * i / 20);
                Assert.True(Math.Abs(Vec3d.Dot(p - on, normal)) < 1e-7, "the end curve lies on the cut face");
                Assert.True(Math.Abs(roundFace.Surface.Offset(p, new Vec2d(double.NaN, double.NaN))) < 1e-7, "the end curve lies on the round");
            }
    }
}
