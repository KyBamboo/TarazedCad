using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Kernel.Brep;
using TarazedCad.Kernel.Occt;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>
/// The free-form surfaces of the Tarazed kernel (the loft surface through curves and the B-spline surface) and the
/// lofts built on them: against their own formulas, against exact volumes, and against OpenCascade.
/// </summary>
public static class LoftTests
{
    private static Vec2d P(double x, double y) => new(x, y);
    private static PlanarProfile On(Frame3d plane, params Loop2d[] loops) => new(plane, new Region2d(loops[0], loops.Skip(1).ToList()));
    private static Frame3d At(double z) => Frame3d.XY.Offset(z);
    private static Loop2d Circle(double r, double cx = 0, double cy = 0) => Loop2d.Circle(P(cx, cy), r);
    /// <summary>A rectangle about the origin, turned by an angle, its outline starting at the given corner.</summary>
    private static Loop2d Rect(double hx, double hy, double turn = 0, int start = 0)
    {
        Vec2d R(double x, double y) => new(x * Math.Cos(turn) - y * Math.Sin(turn), x * Math.Sin(turn) + y * Math.Cos(turn));
        var c = new[] { R(-hx, -hy), R(hx, -hy), R(hx, hy), R(-hx, hy) };
        return new Loop2d(Enumerable.Range(0, 4).Select(i => (Curve2d)new LineSeg2d(c[(i + start) % 4], c[(i + start + 1) % 4])).ToArray());
    }
    /// <summary>An arc from −half to +half closed by its chord.</summary>
    private static Loop2d Dee(double r, double half) =>
        new(new ArcSeg2d(P(0, 0), r, -half, 2 * half), new LineSeg2d(P(r * Math.Cos(half), r * Math.Sin(half)), P(r * Math.Cos(half), -r * Math.Sin(half))));
    /// <summary>A slot: two straight sides and two half-round ends.</summary>
    private static Loop2d Slot(double half, double r) =>
        new(new LineSeg2d(P(-half, -r), P(half, -r)), new ArcSeg2d(P(half, 0), r, -Math.PI / 2, Math.PI), new LineSeg2d(P(half, r), P(-half, r)), new ArcSeg2d(P(-half, 0), r, Math.PI / 2, Math.PI));

    /// <summary>
    /// The exact volume of a ruled loft between two outlines on parallel planes a height apart, side matched with
    /// side: the outline half way up is the mean of matching points, the area at each height is a quadratic in the
    /// height, and Simpson's rule on the three areas is exact (the prismatoid formula).
    /// </summary>
    private static double Prismatoid(Loop2d a, Loop2d b, double height)
    {
        double Area(double t)
        {
            var (x, w) = Geo.GaussLegendre(8);
            double sum = 0;
            for (int i = 0; i < a.Segments.Count; i++)
                for (int panel = 0; panel < 64; panel++)
                    for (int g = 0; g < x.Length; g++)
                    {
                        double s = (panel + 0.5 + 0.5 * x[g]) / 64;
                        var p = a.Segments[i].PointAt(s) * (1 - t) + b.Segments[i].PointAt(s) * t;
                        var d = a.Segments[i].DerivativeAt(s) * (1 - t) + b.Segments[i].DerivativeAt(s) * t;
                        sum += 0.5 * w[g] / 64 * 0.5 * (p.X * d.Y - p.Y * d.X);
                    }
            return Math.Abs(sum);
        }
        return height / 6 * (Area(0) + 4 * Area(0.5) + Area(1));
    }

    [Test]
    public static void FreeFormSurfacesObeyTheirFormulas()
    {
        var circle = new Ellipse3(new Vec3d(1, 2, 0), Vec3d.UnitX * 5, Vec3d.UnitY * 5);
        var higher = new Ellipse3(new Vec3d(2, 2, 10), Vec3d.UnitX * 3, Vec3d.UnitY * 3);
        var top = new Ellipse3(new Vec3d(1, 3, 20), Vec3d.UnitX * 6, Vec3d.UnitY * 4);
        double turn = MathX.TwoPi;
        var vase = new LoftSurface(new Curve3[] { circle, higher, top }, new double[] { 0, 0, 0 }, new[] { turn, turn, turn }, new[] { 0, 0.45, 1 }, 2);
        var strip = new LoftSurface(new Curve3[] { new Line3(new Vec3d(0, 0, 0), new Vec3d(8, 0, 0)), new Ellipse3(new Vec3d(4, 0, 6), new Vec3d(-4, 0, 0), new Vec3d(0, 5, 0)) }, new double[] { 0, 0 }, new[] { 1, Math.PI }, new double[] { 0, 1 }, 1);
        var surfaces = new (string Name, FreeSurface S)[]
        {
            ("loft through three circles", vase), ("ruled, line to half circle", strip),
            ("B-spline, exact arcs", vase.ToSpline(1e-9, true, out _)), ("B-spline, fitted", strip.ToSpline(1e-9, false, out _)),
        };
        foreach (var (name, s) in surfaces)
        {
            // It passes through its curves; derivatives agree with differences of the surface itself.
            for (int i = 0; i <= 6; i++)
                for (int j = 0; j <= 4; j++)
                {
                    // (Not at a knot of the B-spline forms, where the second derivative jumps and differences straddle the jump.)
                    double u = 0.07 + 0.83 * i / 6, v = 0.06 + 0.87 * j / 4, h = 1e-5;
                    s.Eval(u, v, true, out var p, out var su, out var sv, out var suu, out var suv, out var svv);
                    Assert.True(Vec3d.Distance(su, (s.At(u + h, v) - s.At(u - h, v)) / (2 * h)) < 1e-6 * (1 + su.Length), $"{name}: ∂u at {u}, {v}");
                    Assert.True(Vec3d.Distance(sv, (s.At(u, v + h) - s.At(u, v - h)) / (2 * h)) < 1e-6 * (1 + sv.Length), $"{name}: ∂v at {u}, {v}");
                    s.Eval(u + h, v, out _, out var sup, out var svp); s.Eval(u - h, v, out _, out var sum, out var svm);
                    Assert.True(Vec3d.Distance(suu, (sup - sum) / (2 * h)) < 1e-5 * (1 + suu.Length), $"{name}: ∂²u at {u}, {v}");
                    Assert.True(Vec3d.Distance(suv, (svp - svm) / (2 * h)) < 1e-5 * (1 + suv.Length), $"{name}: ∂u∂v at {u}, {v}");
                    s.Eval(u, v + h, out _, out _, out svp); s.Eval(u, v - h, out _, out _, out svm);
                    Assert.True(Vec3d.Distance(svv, (svp - svm) / (2 * h)) < 1e-5 * (1 + svv.Length), $"{name}: ∂²v at {u}, {v}");
                    // The (u, v) of a point on the surface, found from far off; and of a point lifted off it: the
                    // same (u, v), at the lift's distance.
                    var found = s.Inverse(p, new Vec2d(0.5, 0.5));
                    Assert.True(Vec3d.Distance(s.At(found.X, found.Y), p) < 1e-10, $"{name}: the point at {u}, {v} is found again");
                    var n = s.Normal(u, v);
                    var lifted = s.Inverse(p + n * 0.3, new Vec2d(double.NaN, double.NaN));
                    Assert.True(Vec3d.Distance(s.At(lifted.X, lifted.Y), p) < 1e-8, $"{name}: the foot of a lifted point at {u}, {v}");
                    Assert.Near(0.3, s.Offset(p + n * 0.3, new Vec2d(u, v)), 1e-9, $"{name}: height of a lifted point");
                }
            // Mapping the surface maps its points.
            var m = Mat4d.Translate(3, -2, 5) * Mat4d.Rotate(new Vec3d(1, 2, 3).Normalized(), 0.7) * Mat4d.Scale(new Vec3d(1.5, 0.8, 1.1));
            var mapped = s.Transformed(m);
            Assert.True(Vec3d.Distance(mapped.At(0.3, 0.6), m.TransformPoint(s.At(0.3, 0.6))) < 1e-11, $"{name}: mapped");
        }
        // A surface through closed curves closes on itself: the same place a whole turn of u on.
        Assert.True(vase.UClosed && !strip.UClosed);
        Assert.Equal(1.0, vase.UPeriod);
        Assert.True(Vec3d.Distance(vase.At(0.2, 0.3), vase.At(1.2, 0.3)) < 1e-12 && Vec3d.Distance(vase.At(0.2, 0.3), vase.At(-0.8, 0.3)) < 1e-12);
        Assert.Near(1.3, vase.Inverse(vase.At(0.3, 0.5), new Vec2d(1.25, 0.5)).X, 1e-10, "the turn nearest to the one asked for");
        // It is each of its curves at that curve's station, at the curve's own even rate.
        Assert.True(Vec3d.Distance(vase.At(0.25, 0.45), higher.At(turn / 4)) < 1e-12);
        Assert.True(Vec3d.Distance(strip.At(0.25, 1), new Vec3d(4 - 4 * Math.Cos(Math.PI / 4), 5 * Math.Sin(Math.PI / 4), 6)) < 1e-12);
        // The B-spline forms: exact for arcs of one sweep, u re-measured by the arc's rate; within the tolerance
        // asked for otherwise, same u.
        var exact = vase.ToSpline(1e-9, true, out double sweep);
        var fitted = vase.ToSpline(1e-9, false, out double none);
        Assert.Near(turn, sweep, 1e-12); Assert.Equal(0.0, none);
        Assert.True(exact.Weights != null && fitted.Weights == null && exact.UClosed && fitted.UClosed);
        for (int i = 0; i <= 40; i++)
            for (int j = 0; j <= 8; j++)
            {
                double u = i / 40.0, v = j / 8.0;
                Assert.True(Vec3d.Distance(vase.At(u, v), exact.At(Nurbs.ArcRate(sweep, u), v)) < 1e-12, "exact B-spline form");
                Assert.True(Vec3d.Distance(vase.At(u, v), fitted.At(u, v)) < 3e-9, "fitted B-spline form");
            }
        // A fitted spline runs smoothly through its joints: no jump in direction or bend where its pieces meet.
        var round = Nurbs.Fitted(circle, 0, turn, 1e-9);
        var asCurve = new BSpline3(round.Degree, round.Knots, round.Poles.Select(q => q.Point).ToArray());
        foreach (double knot in asCurve.Breaks(0, 1))
        {
            Assert.True(Vec3d.Distance(asCurve.Deriv(knot - 1e-9), asCurve.Deriv(knot + 1e-9)) < 1e-6, "fitted spline: direction across a joint");
            Assert.True(Vec3d.Distance(asCurve.Deriv2(knot - 1e-9), asCurve.Deriv2(knot + 1e-9)) < 1e-4, "fitted spline: bend across a joint");
            Assert.Near(5, Vec3d.Distance(asCurve.At(knot), circle.O), 1e-9);
        }
    }

    private sealed record Case(string Name, PlanarProfile[] Sections, bool Ruled, double? Volume, string Kinds);

    private static IEnumerable<Case> Cases()
    {
        PlanarProfile[] S(params (double Z, Loop2d Outline)[] s) => s.Select(x => On(At(x.Z), x.Outline)).ToArray();
        double cone = Math.PI * 10 * (25 + 15 + 9) / 3;
        yield return new("cone", S((0, Circle(5)), (10, Circle(3))), true, cone, "Cone");
        yield return new("cylinder", S((0, Circle(4)), (7, Circle(4))), true, Math.PI * 16 * 7, "Cylinder");
        // (A circle to a circle off to one side: every level is a circle still, so the volume is the cone's.)
        yield return new("oblique cone", S((0, Circle(5)), (10, Circle(3, 2, 0))), true, cone, "BSpline");
        yield return new("pyramid stump", S((0, Rect(5, 5)), (10, Rect(3, 3))), true, 10.0 / 3 * (100 + 60 + 36), "Plane");
        yield return new("twisted stump", S((0, Rect(5, 5)), (10, Rect(3, 3, 0.5))), true, Prismatoid(Rect(5, 5), Rect(3, 3, 0.5), 10), "BSpline");
        yield return new("arcs of different sweep", S((0, Dee(5, 1.5)), (10, Dee(4, 0.8))), true, Prismatoid(Dee(5, 1.5), Dee(4, 0.8), 10), "BSpline,Plane");
        yield return new("slot to wider slot", S((0, Slot(6, 2)), (8, Slot(4, 3.5))), true, Prismatoid(Slot(6, 2), Slot(4, 3.5), 8), "Plane,BSpline");
        yield return new("slot, same ends", S((0, Slot(6, 2)), (8, Slot(3, 2))), true, Prismatoid(Slot(6, 2), Slot(3, 2), 8), "Plane,BSpline");
        yield return new("three circles, ruled", S((0, Circle(5)), (10, Circle(3)), (20, Circle(6))), true, cone + Math.PI * 10 * (9 + 18 + 36) / 3, "Cone");
        yield return new("three rectangles, ruled", S((0, Rect(5, 5)), (10, Rect(3, 3)), (20, Rect(6, 4))), true, 10.0 / 3 * (100 + 60 + 36) + Prismatoid(Rect(3, 3), Rect(6, 4), 10), "Plane");
        yield return new("three circles, smooth", S((0, Circle(5)), (10, Circle(3)), (20, Circle(6))), false, null, "BSpline");
        yield return new("three rectangles, smooth", S((0, Rect(5, 5)), (10, Rect(3, 3)), (20, Rect(6, 4))), false, null, "BSpline");
        yield return new("five sections, smooth", S((0, Slot(6, 2)), (6, Slot(4, 3)), (13, Slot(5, 2.5)), (19, Slot(3, 3.5)), (26, Slot(4, 2))), false, null, "BSpline");
        yield return new("two sections, smooth asked", S((0, Circle(5)), (10, Circle(3))), false, cone, "Cone");
    }

    [Test]
    public static void LoftsAreExactAndAgreeWithOpenCascade()
    {
        var b = K.Brep;
        OcctKernel.TryCreate(out var occ, out _);
        using var closing = occ;
        int compared = 0;
        foreach (var c in Cases())
        {
            var made = b.Loft(c.Sections, new LoftOptions { Ruled = c.Ruled });
            var mp = K.Check(made, c.Name, null, 0.02);
            if (c.Volume is { } volume) Assert.RelNear(volume, mp.Volume, 1e-10, c.Name + ": volume");
            // The faces between the sections are of the kinds expected (flat and round ones where they can be).
            var mesh = b.Tessellate(made, TessellationOptions.Default);
            var kinds = string.Join(",", mesh.Faces.Take(mesh.Faces.Count - 2).Select(f => f.Kind.ToString()).Distinct());
            Assert.Equal(c.Kinds, kinds, c.Name + ": kinds of faces");
            Assert.True(mesh.Faces.TakeLast(2).All(f => f.Kind == SurfaceKind.Plane), c.Name + ": flat ends");
            // Saved and loaded: the same body. Mapped: its volume by the map's own factor.
            var again = b.Deserialize(b.Serialize(made));
            Assert.RelNear(mp.Volume, b.MassProperties(again).Volume, 1e-13, c.Name + ": saved and loaded");
            Assert.Equal(b.FaceCount(made), b.FaceCount(again));
            var map = Mat4d.Translate(3, -2, 5) * Mat4d.Rotate(new Vec3d(1, 2, 3).Normalized(), 0.7) * Mat4d.Scale(new Vec3d(1.5, 0.8, -1.1));
            var mapped = b.Transform(made, map);
            Assert.True(b.IsValid(mapped, out var whyNot), $"{c.Name}: mapped ({whyNot})");
            Assert.RelNear(mp.Volume * 1.5 * 0.8 * 1.1, b.MassProperties(mapped).Volume, 1e-10, c.Name + ": mapped volume");
            // The same body with every loft surface replaced by its B-spline form (the form the exchange formats
            // get): a valid body of the same volume and area, by the kernel's own measure.
            var splined = Splined(b, (BrepShape)made);
            Assert.True(b.IsValid(splined, out whyNot), $"{c.Name}: in B-spline form ({whyNot})");
            Assert.RelNear(mp.Volume, b.MassProperties(splined).Volume, 1e-9, c.Name + ": volume in B-spline form");
            Assert.RelNear(mp.SurfaceArea, b.MassProperties(splined).SurfaceArea, 1e-9, c.Name + ": area in B-spline form");
            if (occ == null) continue;
            // Handed to OpenCascade: valid there, and measured there to the same volume and area.
            var handed = occ.Deserialize(b.ToOpenCascade(made));
            Assert.True(occ.IsValid(handed, out var problem), $"{c.Name}: OpenCascade finds fault with it ({problem})");
            // (To a part in a hundred thousand only where a smooth surface has a knot between its sections, five
            // sections here: OpenCascade's integral takes the surface in one sweep across the knot. The Tarazed
            // kernel's own measure of the same B-spline body, above, agrees to a part in a thousand million.)
            double asMeasuredThere = c.Sections.Length > 4 && !c.Ruled ? 1e-5 : 1e-7;
            Assert.RelNear(mp.Volume, occ.MassProperties(handed).Volume, asMeasuredThere, c.Name + ": volume as OpenCascade measures the body handed over");
            Assert.RelNear(mp.SurfaceArea, occ.MassProperties(handed).SurfaceArea, asMeasuredThere, c.Name + ": area as OpenCascade measures it");
            Assert.Equal(b.FaceCount(made), occ.FaceCount(handed)); Assert.Equal(b.EdgeCount(made), occ.EdgeCount(handed));
            // OpenCascade's own loft of the same sections: the same faces; the same body where the loft is ruled
            // (the surfaces are then fixed by the sections alone). A smooth surface through three or more
            // sections is each kernel's own choice among many (OpenCascade's is a smoothed fit, this kernel's passes
            // through every section exactly): those agree to within a part in a hundred only.
            var theirs = occ.Loft(c.Sections, new LoftOptions { Ruled = c.Ruled });
            Assert.Equal(occ.FaceCount(theirs), b.FaceCount(made), c.Name + ": faces against OpenCascade's own");
            Assert.Equal(occ.EdgeCount(theirs), b.EdgeCount(made), c.Name + ": edges against OpenCascade's own");
            bool fixedBySections = c.Ruled || c.Sections.Length == 2;
            Assert.RelNear(occ.MassProperties(theirs).Volume, mp.Volume, fixedBySections ? 1e-7 : 1e-2, c.Name + ": volume against OpenCascade's own");
            compared++;
        }
        Assert.True(occ == null || compared >= 14, "compared with OpenCascade");
    }

    /// <summary>A copy of a body in which every face on a loft surface lies on that surface's B-spline form instead (same edges, same (u, v)).</summary>
    private static Shape Splined(BrepKernel b, BrepShape shape) =>
        new BrepShape(b, shape.Solids.Select(s => new Solid(s.Faces.Select(f => f.Surface is LoftSurface loft ? new Face(loft.ToSpline(1e-10, false, out _), f.Sense, f.Loops) : f))));

    [Test]
    public static void SectionsAreMatchedHoweverTheyWereDrawn()
    {
        var b = K.Brep;
        double want = b.MassProperties(b.Loft(new[] { On(At(0), Rect(5, 3)), On(At(10), Rect(3, 2)) }, new LoftOptions())).Volume;
        Assert.RelNear(10.0 / 3 * (60 + (10 * 4 + 6 * 6) / 2.0 + 24), want, 1e-11);
        // The second outline started at another corner, or drawn on a plane that faces the other way (its outline
        // then runs the other way round as seen along the loft): the same body.
        var flipped = new Frame3d(new Vec3d(0, 0, 10), Vec3d.UnitX, -Vec3d.UnitY);
        Assert.Near(-1, flipped.ZDir.Z, 1e-12);
        var drawn = new (string Name, PlanarProfile Second)[]
        {
            ("started at the third corner", On(At(10), Rect(3, 2, 0, 2))), ("started at the fourth corner", On(At(10), Rect(3, 2, 0, 3))),
            ("on a plane facing back", On(flipped, Rect(3, 2))), ("facing back and started elsewhere", On(flipped, Rect(3, 2, 0, 1))),
        };
        foreach (var (name, second) in drawn)
        {
            var made = b.Loft(new[] { On(At(0), Rect(5, 3)), second }, new LoftOptions());
            Assert.RelNear(want, K.Check(made, name).Volume, 1e-11, name);
            Assert.Equal(6, b.FaceCount(made), name + ": flat faces all round");
        }
        // Lofted downwards (the second section below the first), and between tilted planes.
        var down = b.Loft(new[] { On(At(0), Rect(5, 3)), On(At(-10), Rect(3, 2)) }, new LoftOptions());
        Assert.RelNear(want, K.Check(down, "downwards").Volume, 1e-11);
        var tilted = new Frame3d(new Vec3d(2, 0, 9), new Vec3d(1, 0, 0.3), Vec3d.UnitY);
        var lean = b.Loft(new[] { On(At(0), Circle(5)), On(tilted, Circle(3)), On(new Frame3d(new Vec3d(7, 0, 16), new Vec3d(1, 0, 0.8), Vec3d.UnitY), Circle(4)) }, new LoftOptions());
        K.Check(lean, "through tilted planes", null, 0.02);
        Assert.Equal(3, b.FaceCount(lean));
        // Holes run through: a tube that narrows. Its volume is the outer loft's less the hole's.
        var pipe = b.Loft(new[] { On(At(0), Circle(5), Circle(3)), On(At(10), Circle(3, 1, 0), Circle(1.5, 1, 0)) }, new LoftOptions());
        double cone(double r0, double r1) => Math.PI * 10 * (r0 * r0 + r0 * r1 + r1 * r1) / 3;
        Assert.RelNear(cone(5, 3) - cone(3, 1.5), K.Check(pipe, "narrowing tube", null, 0.02).Volume, 1e-10);
        Assert.Equal(4, b.FaceCount(pipe));
        // Two regions in every section: two solids.
        PlanarProfile Two(double z, double r) => new(At(z), new Region2d(Circle(r, -8, 0)), new Region2d(Circle(r, 8, 0)));
        var pair = b.Loft(new[] { Two(0, 3), Two(6, 2) }, new LoftOptions());
        Assert.Equal(2, b.Solids(pair).Count);
        Assert.RelNear(2 * Math.PI * 6 * (9 + 6 + 4) / 3, b.MassProperties(pair).Volume, 1e-11);
    }

    [Test]
    public static void WhatLoftDoesNotCoverIsRefused()
    {
        var b = K.Brep;
        var square = On(At(0), Rect(5, 5)); var disc = On(At(10), Circle(3));
        // (Refused once, made now: a square to a disc, see SweepLoftSurveyTests. A ring needs sections that go round:
        // three in a row, closed, would pass back through itself.)
        K.Check(b.Loft(new[] { square, disc }, new LoftOptions()), "square to disc");
        Assert.Throws<KernelException>(() => b.Loft(new[] { square, On(At(10), Rect(3, 3)), On(At(20), Rect(4, 4)) }, new LoftOptions { Closed = true }), "three in a row closed into a ring");
        Assert.Throws<KernelException>(() => b.Loft(new[] { square }, new LoftOptions()), "one section");
        Assert.Throws<KernelException>(() => b.Loft(new[] { square, On(new Frame3d(new Vec3d(0, 0, 10), Vec3d.UnitX, Vec3d.UnitZ), Rect(3, 3)) }, new LoftOptions()), "a section edge-on to the loft");
        // A loft that passes through itself (the second section tilted so far that it dips through the first).
        var steep = new Frame3d(new Vec3d(0, 0, 3), new Vec3d(1, 0, Math.Tan(1.05)), Vec3d.UnitY);
        Assert.Throws<KernelException>(() => b.Loft(new[] { On(At(0), Circle(5)), On(steep, Circle(5)) }, new LoftOptions()), "passing through itself");
        if (!OcctKernel.TryCreate(out var occ, out _)) return;
        // The combined kernel: lofts between like outlines and unlike ones are the Tarazed kernel's own bodies; one it
        // refuses (a section edge-on) is handed to OpenCascade, which refuses it too or makes what it can.
        using var k = new HybridKernel(occ!);
        var own = k.Loft(new[] { On(At(0), Circle(5)), On(At(10), Circle(3, 2, 0)), On(At(20), Circle(6)) }, new LoftOptions());
        Assert.True(((HybridShape)own).IsNative);
        Assert.True(((HybridShape)k.Loft(new[] { square, disc }, new LoftOptions())).IsNative);
        string? fault;
        // An Tarazed loft goes on through the operations the Tarazed kernel does not have for it (a round on its rim):
        // handed to OpenCascade, valid there.
        var rounded = k.Fillet(own, new[] { 0 }, 0.5);
        Assert.True(k.IsValid(rounded, out fault), fault);
        Assert.True(k.MassProperties(rounded).Volume < k.MassProperties(own).Volume);
    }

    [Test]
    public static void LoftedBodiesCanBeCutAndJoined()
    {
        var b = K.Brep;
        OcctKernel.TryCreate(out var occ, out _);
        using var closing = occ;
        var bodies = new (string Name, Shape Body)[]
        {
            ("oblique cone", b.Loft(new[] { On(At(0), Circle(5)), On(At(10), Circle(3, 2, 0)) }, new LoftOptions())),
            ("twisted stump", b.Loft(new[] { On(At(0), Rect(5, 5)), On(At(10), Rect(3, 3, 0.5)) }, new LoftOptions())),
            ("vase", b.Loft(new[] { On(At(0), Circle(5)), On(At(10), Circle(3)), On(At(20), Circle(6)) }, new LoftOptions())),
        };
        var tools = new (string Name, Shape Tool)[]
        {
            ("drilled down", b.Cylinder(new Frame3d(new Vec3d(0.5, 0.3, -5), Vec3d.UnitX, Vec3d.UnitY), 1.2, 40)),
            ("drilled across", b.Transform(b.Cylinder(Frame3d.XY, 1.0, 40), Mat4d.Translate(new Vec3d(0.2, 0, 5)) * Mat4d.RotateAbout(Vec3d.Zero, Vec3d.UnitY, Math.PI / 2) * Mat4d.Translate(new Vec3d(0, 0, -20)))),
            ("a slab across", b.Box(new Frame3d(new Vec3d(-20, -20, 4), Vec3d.UnitX, Vec3d.UnitY), 40, 40, 3)),
            ("a block at a corner", b.Box(new Frame3d(new Vec3d(1, 1, 2), Vec3d.UnitX, Vec3d.UnitY), 20, 20, 5)),
            ("a ball in its side", b.Sphere(new Vec3d(4, 0, 5), 2.5)),
        };
        int compared = 0;
        foreach (var (bodyName, body) in bodies)
            foreach (var (toolName, tool) in tools)
            {
                string name = $"{bodyName}, {toolName}";
                double whole = b.MassProperties(body).Volume, other = b.MassProperties(tool).Volume;
                var cut = b.Boolean(BooleanOp.Subtract, body, new[] { tool });
                var common = b.Boolean(BooleanOp.Intersect, body, new[] { tool });
                var joined = b.Boolean(BooleanOp.Union, body, new[] { tool });
                double vCut = K.Check(cut, name + ": cut", null, 0.03).Volume, vCommon = K.Check(common, name + ": common", null, 0.03).Volume, vJoined = K.Check(joined, name + ": joined", null, 0.03).Volume;
                // What is cut away and what is left make up the body; joined, the two bodies less what they share.
                Assert.RelNear(whole, vCut + vCommon, 1e-7, name + ": the parts add up");
                Assert.RelNear(whole + other, vJoined + vCommon, 1e-7, name + ": joined and common add up");
                if (occ == null) continue;
                var theirs = occ.Boolean(BooleanOp.Subtract, occ.Deserialize(b.ToOpenCascade(body)), new[] { occ.Deserialize(b.ToOpenCascade(tool)) });
                Assert.RelNear(occ.MassProperties(theirs).Volume, vCut, 1e-5, name + ": against OpenCascade's cut");
                Assert.True(b.FaceCount(cut) <= occ.FaceCount(theirs), name + ": no more faces than OpenCascade's cut");
                Assert.True(occ.IsValid(occ.Deserialize(b.ToOpenCascade(cut)), out var problem), $"{name}: OpenCascade finds fault with the cut ({problem})");
                compared++;
            }
        Assert.True(occ == null || compared == 15);
        // A flat face across a ruled face along one of its lines leaves a true straight edge, and a plane square to
        // a loft of circles a true circle: exact edges, not splines that follow them.
        var slabbed = (BrepShape)b.Boolean(BooleanOp.Intersect, bodies[1].Body, new[] { tools[2].Tool });
        Assert.True(slabbed.Edges().All(e => e.Curve is Line3), "a slab of a twisted stump has straight edges only");
        var ring = (BrepShape)b.Boolean(BooleanOp.Intersect, bodies[2].Body, new[] { tools[2].Tool });
        Assert.Equal(2, ring.Edges().Count(e => e.Curve is Ellipse3 c && c.IsCircle(out _) && ReferenceEquals(e.V0, e.V1)), "a slab of a vase has two whole circles");
    }

    [Test]
    public static void LoftsGoIntoStepFiles()
    {
        if (!OcctKernel.TryCreate(out var occ, out _)) return;
        using var closing = occ;
        var b = K.Brep;
        foreach (var c in Cases().Where(c => c.Name is "oblique cone" or "twisted stump" or "arcs of different sweep" or "three circles, smooth" or "five sections, smooth"))
        {
            var made = b.Loft(c.Sections, new LoftOptions { Ruled = c.Ruled });
            string path = Path.Combine(Path.GetTempPath(), $"tarazed-loft-{Guid.NewGuid():N}.step");
            try
            {
                b.ExportStep(path, new[] { new ExportItem(c.Name, made, null, Mat4d.Identity) });
                var bodies = occ!.ImportStep(path, TessellationOptions.Default).Walk().SelectMany(n => n.Node.Bodies).ToList();
                Assert.Equal(1, bodies.Count, c.Name);
                var read = bodies[0].Shape!;
                Assert.True(occ.IsValid(read, out var problem), $"{c.Name}: the STEP file read back is not valid ({problem})");
                Assert.Equal(b.FaceCount(made), occ.FaceCount(read), c.Name + ": faces read back");
                // (To a part in a thousand only: the file holds the exact weighted form of a surface through arcs,
                // which OpenCascade's volume integral is that far off on; its mesh says the same.)
                // (Smooth through five sections: to a part in a hundred thousand, as far as OpenCascade's integral
                // goes across a knot between sections.)
                Assert.RelNear(b.MassProperties(made).Volume, occ.MassProperties(read).Volume, c.Sections.Length > 4 ? 1e-5 : 1e-7, c.Name + ": volume read back");
                var mesh = occ.Tessellate(read, TessellationOptions.Fine);
                Assert.RelNear(b.MassProperties(made).Volume, mesh.Volume(), 1e-2, c.Name + ": mesh of the body read back");
            }
            finally { File.Delete(path); }
        }
    }
}
