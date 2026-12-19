using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Kernel.Brep;
using TarazedCad.Kernel.Occt;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>
/// The Tarazed kernel's own split by a plane: against formulas, and (every sample shape, eight planes each) against
/// OpenCascade's split of the same shape.
/// </summary>
public static class SplitTests
{
    private static double V(Shape? s) => s == null ? 0 : K.Brep.MassProperties(s).Volume;

    [Test]
    public static void BlocksAndWhatMissesThem()
    {
        var b = K.Brep;
        var box = b.Box(Frame3d.XY, 10, 20, 10);
        var (up, down) = b.Split(box, new Plane3d(new Vec3d(0, 0, 4), Vec3d.UnitZ));
        Assert.RelNear(1200, V(up), 1e-12); Assert.RelNear(800, V(down), 1e-12);
        K.Check(up!, "upper block"); K.Check(down!, "lower block");
        Assert.Equal(6, b.FaceCount(up!)); Assert.Equal(6, b.FaceCount(down!));
        Assert.Near(4, b.Bounds(up!).Min.Z, 1e-12); Assert.Near(4, b.Bounds(down!).Max.Z, 1e-12);

        // A slanted cut through four sides: two wedges.
        var (a, c) = b.Split(box, new Plane3d(new Vec3d(5, 10, 5), new Vec3d(1, 0, 1)));
        Assert.RelNear(1000, V(a), 1e-12); Assert.RelNear(1000, V(c), 1e-12);
        Assert.Equal(5, b.FaceCount(a!));

        // Clear of the body: the body itself on one side, nothing on the other.
        var (p, q) = b.Split(box, new Plane3d(new Vec3d(0, 0, 50), Vec3d.UnitZ));
        Assert.Null(p); Assert.True(ReferenceEquals(q, box));
        (p, q) = b.Split(box, new Plane3d(new Vec3d(0, 0, -50), Vec3d.UnitZ));
        Assert.True(ReferenceEquals(p, box)); Assert.Null(q);
        // Lying in the body's own top or bottom face: nothing is cut off either.
        (p, q) = b.Split(box, new Plane3d(new Vec3d(0, 0, 10), Vec3d.UnitZ));
        Assert.Null(p); Assert.RelNear(2000, V(q), 1e-12);
        (p, q) = b.Split(box, new Plane3d(Vec3d.Zero, Vec3d.UnitZ));
        Assert.RelNear(2000, V(p), 1e-12); Assert.Null(q);

        // An L-shaped block cut level with its lower step: the plane lies in one face and cuts the rest.
        var l = new Region2d(new Loop2d(
            new LineSeg2d(new Vec2d(0, 0), new Vec2d(10, 0)), new LineSeg2d(new Vec2d(10, 0), new Vec2d(10, 4)), new LineSeg2d(new Vec2d(10, 4), new Vec2d(4, 4)),
            new LineSeg2d(new Vec2d(4, 4), new Vec2d(4, 9)), new LineSeg2d(new Vec2d(4, 9), new Vec2d(0, 9)), new LineSeg2d(new Vec2d(0, 9), new Vec2d(0, 0))));
        var step = b.Extrude(new PlanarProfile(new Frame3d(Vec3d.Zero, Vec3d.UnitX, Vec3d.UnitZ), l), 0, 5);
        var (top, bottom) = b.Split(step, new Plane3d(new Vec3d(0, 0, 4), Vec3d.UnitZ));
        K.Check(top!, "upper step"); K.Check(bottom!, "lower step");
        Assert.RelNear(4 * 5 * 5, V(top), 1e-12); Assert.RelNear(10 * 4 * 5, V(bottom), 1e-12);

        // Two separate blocks, the plane through one of them only.
        var two = b.Extrude(new PlanarProfile(Frame3d.XY, Profiles.Rect(0, 0, 10, 10), Profiles.Rect(20, 0, 25, 5)), 0, 2);
        var (right, left) = b.Split(two, new Plane3d(new Vec3d(22, 0, 0), Vec3d.UnitX));
        Assert.Equal(1, b.Solids(right!).Count); Assert.Equal(2, b.Solids(left!).Count);
        Assert.RelNear(3 * 5 * 2, V(right), 1e-12); Assert.RelNear(200 + 2 * 5 * 2, V(left), 1e-12);
    }

    [Test]
    public static void RoundBodies()
    {
        var b = K.Brep;
        // A cylinder halved along its axis (the plane its seam lies in), across it, and at a slant.
        var cyl = b.Cylinder(Frame3d.XY, 5, 12);
        double whole = Math.PI * 25 * 12;
        foreach (var n in new[] { Vec3d.UnitY, Vec3d.UnitX, new Vec3d(1, 1, 0) })
        {
            var (p, q) = b.Split(cyl, new Plane3d(Vec3d.Zero, n));
            Assert.RelNear(whole / 2, V(p), 1e-12, "half cylinder " + n); Assert.RelNear(whole / 2, V(q), 1e-12);
            K.Check(p!, "half cylinder"); K.Check(q!, "half cylinder");
        }
        var (hi, lo) = b.Split(cyl, new Plane3d(new Vec3d(0, 0, 4), Vec3d.UnitZ));
        Assert.RelNear(whole * 8 / 12, V(hi), 1e-12); Assert.RelNear(whole * 4 / 12, V(lo), 1e-12);
        Assert.Equal(3, b.FaceCount(hi!));
        // A slanted plane through the middle of the axis cuts it in two equal halves along an ellipse.
        var (s1, s2) = b.Split(cyl, new Plane3d(new Vec3d(0, 0, 6), new Vec3d(1, 0, 2)));
        Assert.RelNear(whole / 2, V(s1), 1e-12); Assert.RelNear(whole / 2, V(s2), 1e-12);
        K.Check(s1!, "slanted half"); K.Check(s2!, "slanted half");
        var ellipse = b.Tessellate(s1!, TessellationOptions.Default).Edges.Count(e => e.Kind == CurveKind.Ellipse);
        Assert.Equal(1, ellipse, "the slanted cut is one ellipse");

        // A sphere: a cap (height h has volume π·h²·(3r − h)/3), a half through the poles, a half across them.
        var ball = b.Sphere(new Vec3d(1, 2, 3), 4);
        var (cap, rest) = b.Split(ball, new Plane3d(new Vec3d(1, 2, 6), new Vec3d(0, 0, 1)));
        Assert.RelNear(Math.PI * 1 * (12 - 1) / 3, V(cap), 1e-11); K.Check(cap!, "cap"); K.Check(rest!, "ball without cap");
        (cap, rest) = b.Split(ball, new Plane3d(new Vec3d(3, 2, 3), new Vec3d(1, 0, 0)));
        Assert.RelNear(Math.PI * 4 * (12 - 2) / 3, V(cap), 1e-11); K.Check(cap!, "side cap"); K.Check(rest!, "ball without side cap");
        foreach (var n in new[] { Vec3d.UnitX, Vec3d.UnitY, Vec3d.UnitZ, new Vec3d(1, 2, 0), new Vec3d(1, 2, 3) })
        {
            var (p, q) = b.Split(ball, new Plane3d(new Vec3d(1, 2, 3), n));
            Assert.RelNear(Math.PI * 64 * 2 / 3, V(p), 1e-11, "hemisphere " + n); Assert.RelNear(Math.PI * 64 * 2 / 3, V(q), 1e-11);
            K.Check(p!, "hemisphere " + n); K.Check(q!, "hemisphere " + n);
        }

        // A cone through its axis and across it; a ring torus across and through its axis.
        var cone = b.Cone(Frame3d.XY, 4, 0, 9);
        var (c1, c2) = b.Split(cone, new Plane3d(Vec3d.Zero, new Vec3d(1, 3, 0)));
        Assert.RelNear(Math.PI * 16 * 9 / 6, V(c1), 1e-12); K.Check(c1!, "half cone"); K.Check(c2!, "half cone");
        (c1, c2) = b.Split(cone, new Plane3d(new Vec3d(0, 0, 4.5), Vec3d.UnitZ));
        Assert.RelNear(Math.PI * 4 * 4.5 / 3, V(c1), 1e-12); K.Check(c1!, "cone top"); K.Check(c2!, "cone bottom");
        var torus = b.Torus(Frame3d.XY, 10, 3);
        double tv = 2 * Math.PI * Math.PI * 10 * 9;
        foreach (var n in new[] { Vec3d.UnitZ, Vec3d.UnitX, new Vec3d(2, 1, 0) })
        {
            var (p, q) = b.Split(torus, new Plane3d(Vec3d.Zero, n));
            Assert.RelNear(tv / 2, V(p), 1e-11, "half torus " + n); Assert.RelNear(tv / 2, V(q), 1e-11);
            K.Check(p!, "half torus " + n); K.Check(q!, "half torus " + n);
        }
        // Through the axis each half of the torus is a C with two flat round ends.
        var (t1, _) = b.Split(torus, new Plane3d(Vec3d.Zero, Vec3d.UnitX));
        Assert.Equal(2, b.Tessellate(t1!, TessellationOptions.Default).Faces.Count(f => f.Kind == SurfaceKind.Plane));
    }

    [Test]
    public static void PartsSaveLoadAndExport()
    {
        var b = K.Brep;
        // The slanted cut of a cylinder has an edge whose trace on the cylinder is no standard curve.
        var (p, _) = b.Split(b.Cylinder(new Frame3d(new Vec3d(3, -4, 5), new Vec3d(1, 2, 0), new Vec3d(0, 1, 3)), 5, 12), new Plane3d(new Vec3d(3, -4, 5), new Vec3d(1, 0.3, 2)));
        var back = b.Deserialize(b.Serialize(p!));
        Assert.Equal(p!.CacheKey, back.CacheKey);
        Assert.RelNear(V(p), V(back), 1e-13);
        K.Check(back, "reloaded part");
        // Split again, the other way: pieces of pieces.
        var (q, r) = b.Split(back, new Plane3d(b.MassProperties(back).Centroid, new Vec3d(0, 1, 0.2)));
        K.Check(q!, "quarter"); K.Check(r!, "quarter");
        Assert.RelNear(V(back), V(q) + V(r), 1e-11);

        if (!OcctKernel.TryCreate(out var occ, out _) || occ == null) return;
        using (occ)
        {
            var path = Path.Combine(Path.GetTempPath(), $"tarazed-split-{Guid.NewGuid():N}.step");
            try
            {
                b.ExportStep(path, new[] { new ExportItem("Quarter", q!, null, Mat4d.Identity) });
                var body = occ.ImportStep(path, TessellationOptions.Default).Walk().SelectMany(n => n.Node.Bodies).Single();
                Assert.True(occ.IsValid(body.Shape!, out var problem), "OpenCascade's checker on the exported part: " + problem);
                // (OpenCascade works out its own traces of the slanted edges on reading, to about 1e-9.)
                Assert.RelNear(V(q), occ.MassProperties(body.Shape!).Volume, 1e-7);
            }
            finally { File.Delete(path); }
        }
    }

    /// <summary>
    /// A cone cut by a plane that passes close by its tip. The cut is then a hyperbola so narrow that it runs
    /// nearly along a ruling, and a short stretch of cone is crossed from bottom to top within a small part of a
    /// degree. That stretch used to be looked for at even steps round the cone, a quarter of a degree apart, and
    /// was stepped over as often as not: the cut was left out and the body did not close. (How it was met: the
    /// chamfer of a post's rim is such a stretch of cone, 0.8 high and with its tip 9.2 below, and the facet at
    /// the end of a flat on the post passed 0.1 from that tip when the flat was about 1 from the axis.) Here that
    /// same stretch of cone and planes at that same slant, from 0.1 beyond the tip down to nothing and on to the
    /// other side: two proper parts each time that add up to the whole, their cut edges in the plane.
    /// </summary>
    [Test]
    public static void AConeCutCloseByItsTip()
    {
        var b = K.Brep;
        var band = b.Cone(Frame3d.XY, 9.2, 10, 0.8);
        var tip = new Vec3d(0, 0, -9.2);
        var normal = new Vec3d(0.600096, 0.565040, -0.566228).Normalized();
        double whole = V(band);
        foreach (double beyond in new[] { 0.107862, 0.03, 1e-3, 1e-5, 1e-7, 0, -1e-5, -1e-3, -0.03, -0.1 })
        {
            string name = $"the plane {beyond} beyond the tip";
            var plane = new Plane3d(tip + normal * beyond, normal);
            var (p, q) = b.Split(band, plane);
            Assert.True(p != null && q != null, name + ": two parts");
            Assert.RelNear(whole, V(p) + V(q), 1e-11, name + ": the parts add up to the whole");
            foreach (var part in new[] { p!, q! })
            {
                foreach (var one in b.Solids(part)) K.Check(one, name, null, 0.015);
                foreach (var e in ((BrepShape)part).Edges().Where(e => e.Curve is BSpline3 or Line3))
                    for (int k = 0; k <= 8; k++)
                    {
                        var at = e.At(e.T0 + (e.T1 - e.T0) * k / 8);
                        // (The band's own straight edges, if it has any, are not the cut's: only those in the plane at both ends.)
                        if (Math.Abs(plane.SignedDistance(e.At(e.T0))) < 1e-9 && Math.Abs(plane.SignedDistance(e.At(e.T1))) < 1e-9)
                            Assert.Near(0, plane.SignedDistance(at), 1e-10, name + ": a cut edge leaves the plane");
                    }
            }
        }
    }

    /// <summary>
    /// Cuts that are neither lines nor ellipses: a ring at a slant (a curve of the fourth degree, followed with a
    /// spline) and a cone along a parabola or hyperbola (exact conic arcs). The two parts are proper solids that
    /// OpenCascade accepts, and together they are the whole.
    /// </summary>
    [Test]
    public static void SlantedRingsAndConesCutAlongOpenCurves()
    {
        var b = K.Brep;
        OcctKernel.TryCreate(out var occ, out string? _);
        using var closing = occ;
        var ring = b.Torus(Frame3d.XY, 12, 3);
        var cone = b.Cone(Frame3d.XY, 10, 2, 16);
        var pointed = b.Cone(Frame3d.XY, 10, 0, 15);
        Plane3d P(double nx, double ny, double nz, double px, double py, double pz) => new(new Vec3d(px, py, pz), new Vec3d(nx, ny, nz).Normalized());
        double half = Math.PI * Math.PI * 12 * 9;
        var cuts = new (string Name, Shape Shape, Plane3d Plane, double Above)[]
        {
            // Through the centre the ring is halved exactly, whatever the tilt: below the angle at which the plane
            // first clears the tube it is cut in two curves that go right round, above it in two ovals.
            ("ring, tilted through the centre", ring, P(0, Math.Sin(0.15), Math.Cos(0.15), 0, 0, 0), half),
            ("ring, tilted more through the centre", ring, P(0, Math.Sin(0.6), Math.Cos(0.6), 0, 0, 0), half),
            ("ring, steep through the centre", ring, P(0, Math.Sin(1.3), Math.Cos(1.3), 0, 0, 0), half),
            ("ring, tilted and off centre", ring, P(0.3, 0.2, 1, 5, 0, 1), -1),
            ("ring, clipping one side", ring, P(1, 0, 0.5, 12, 0, 0), -1),
            ("ring, upright off the axis, two ovals", ring, P(1, 0, 0, 4, 0, 0), -1),
            ("ring, upright off the axis, one bean", ring, P(1, 0, 0, 10.5, 0, 0), -1),
            ("ring, upright through the tube's middle", ring, P(1, 0, 0, 12, 0, 0), -1),
            ("squashed ring, tilted", b.Transform(ring, Mat4d.Scale(new Vec3d(1, 0.6, 1.4))), P(0.2, 0.5, 1, 1, 0, 0.5), -1),
            ("cone, upright off the axis", cone, P(1, 0, 0, 3, 0, 0), -1),
            ("cone, upright near the rim", cone, P(1, 0, 0, 8, 0, 0), -1),
            ("cone, along its side", cone, P(2, 0, 1, 2, 0, 5), -1),
            ("cone, steeper than its side", cone, P(3, 1, 0.5, 2, 1, 5), -1),
            ("pointed cone, upright off the axis", pointed, P(0, 1, 0, 0, 2, 0), -1),
            ("pointed cone, along its side", pointed, P(3, 0, 2, 3, 0, 4), -1),
            ("sheared cone, upright", b.Transform(cone, new Mat4d(1, 0, 0.3, 0, 0, 1, 0.1, 0, 0, 0, 1, 0, 0, 0, 0, 1)), P(1, 0.2, 0, 4, 0, 0), -1),
        };
        foreach (var (name, shape, plane, above) in cuts)
        {
            var (p, q) = b.Split(shape, plane);
            Assert.True(p != null && q != null, name + ": two parts");
            double whole = V(shape);
            bool fitted = name.Contains("ring");
            // A fitted edge follows its faces to within the modelling tolerance, which shows in the eighth figure of
            // a volume; conic arcs are exact.
            Assert.RelNear(whole, V(p) + V(q), fitted ? 2e-8 : 1e-11, name + ": the parts add up to the whole");
            if (above > 0) { Assert.RelNear(above, V(p), 2e-8, name + ": half above"); Assert.RelNear(above, V(q), 2e-8, name + ": half below"); }
            foreach (var part in new[] { p!, q! })
            {
                foreach (var one in b.Solids(part)) K.Check(one, name, null, 0.015);
                // Every point of every cut edge lies in the plane and on the body's surface.
                foreach (var e in ((BrepShape)part).Edges().Where(e => e.Curve is BSpline3))
                    for (int k = 0; k <= 8; k++)
                        Assert.Near(0, plane.SignedDistance(e.At(e.T0 + (e.T1 - e.T0) * k / 8)), fitted ? 1e-6 : 1e-10, name + ": a cut edge leaves the plane");
                if (occ == null) continue;
                var handed = occ.Deserialize(b.ToOpenCascade(part));
                Assert.True(occ.IsValid(handed, out var problem), $"{name}: OpenCascade's checker on a part: {problem}");
                Assert.RelNear(V(part), occ.MassProperties(handed).Volume, 5e-3, name + ": volume of a part in OpenCascade");
            }
            // A conic arc is a curve of the second degree with weights; a ring's cut a spline without: of the
            // fifth degree where it is followed by formula (to two millionths of a micrometre), a cubic where it
            // is followed step by step (a squashed ring's).
            var kinds = ((BrepShape)p!).Edges().Select(e => e.Curve).OfType<BSpline3>().Select(c => (c.Degree, Rational: c.Weights != null)).Distinct().ToList();
            Assert.True(kinds.Count == 1 && (fitted ? kinds[0] is (5, false) or (3, false) : kinds[0] == (2, true)), name + ": the kind of curve the cut is");
        }
    }

    [Test]
    public static void AgreesWithOpenCascadeOnEveryShape()
    {
        if (!OcctKernel.TryCreate(out var occ, out var why) || occ == null) { Assert.Skip("OpenCascade is not available: " + why); return; }
        using var _ = occ;
        var b = K.Brep;
        int done = 0;
        var declined = new Dictionary<string, int>();
        foreach (var (name, shape) in Samples.All())
        {
            var mp = b.MassProperties(shape); var box = b.Bounds(shape);
            var c = mp.Centroid;
            var planes = new (string, Plane3d)[]
            {
                ("x", new Plane3d(c, Vec3d.UnitX)), ("y", new Plane3d(c, Vec3d.UnitY)), ("z", new Plane3d(c, Vec3d.UnitZ)),
                ("tilted", new Plane3d(c + new Vec3d(0.3, -0.2, 0.1), new Vec3d(1, 2, 3))), ("tilted the other way", new Plane3d(box.Center + new Vec3d(0.1, 0.4, -0.3), new Vec3d(-2, 1, 0.5))),
                ("z through the origin", new Plane3d(Vec3d.Zero, Vec3d.UnitZ)), ("x through the origin", new Plane3d(Vec3d.Zero, Vec3d.UnitX)), ("clear of it", new Plane3d(box.Max + new Vec3d(5, 5, 5), Vec3d.UnitZ)),
            };
            var theirs = occ.Deserialize(b.ToOpenCascade(shape));
            foreach (var (pn, plane) in planes)
            {
                string tag = $"{name}, plane {pn}";
                Shape? p, q;
                try { (p, q) = b.Split(shape, plane); }
                catch (KernelException e)
                {
                    // Declining is allowed (the combined kernel then lets OpenCascade do it), but only for the reasons
                    // known not to be covered yet.
                    string reason = e.Message;
                    Assert.True(reason.Contains("turned curve's surface at a slant") || reason.Contains("touches itself at a point") || reason.Contains("crosses itself or only touches"), $"{tag}: {reason}");
                    declined[reason] = declined.GetValueOrDefault(reason) + 1;
                    continue;
                }
                var (op, oq) = occ.Split(theirs, plane);
                // OpenCascade integrates swept faces loosely (see OpenCascadeTests); 5e-4 of the whole covers it.
                double tol = 5e-4 * mp.Volume;
                Assert.Near(op == null ? 0 : occ.MassProperties(op).Volume, V(p), tol, tag + ": volume above");
                Assert.Near(oq == null ? 0 : occ.MassProperties(oq).Volume, V(q), tol, tag + ": volume below");
                foreach (var part in new[] { p, q })
                {
                    if (part == null) continue;
                    K.Check(part, tag);
                    // Each part is a shape like any other: OpenCascade takes it and finds it sound.
                    var handed = occ.Deserialize(b.ToOpenCascade(part));
                    Assert.True(occ.IsValid(handed, out var problem), $"{tag}: OpenCascade's checker on a part: {problem}");
                    // (OpenCascade measures a body with spline edges, such as a cone cut along a hyperbola, to a
                    // few parts in a thousand: its own split of the same body agrees with ours exactly, above.)
                    bool splined = ((BrepShape)part).Edges().Any(e => e.Curve is BSpline3);
                    Assert.Near(V(part), occ.MassProperties(handed).Volume, splined ? 10 * tol : tol, tag + ": volume of a part in OpenCascade");
                    Assert.Equal(b.FaceCount(part), occ.FaceCount(handed), tag + ": faces of a part in OpenCascade");
                }
                done++;
            }
        }
        // 33 shapes × 8 planes; the cuts not covered yet are the slanted ones through turned curves.
        Assert.True(done >= 212, $"only {done} splits were done; declined: {string.Join("; ", declined.Select(kv => kv.Value + " × " + kv.Key))}");
    }

    [Test]
    public static void TheCombinedKernelSplitsItsOwnShapes()
    {
        if (!OcctKernel.TryCreate(out var occ, out var why) || occ == null) { Assert.Skip("OpenCascade is not available: " + why); return; }
        using var k = new HybridKernel(occ);
        var block = k.Box(Frame3d.XY, 40, 30, 10);
        var (p, q) = k.Split(block, new Plane3d(new Vec3d(10, 0, 0), new Vec3d(1, 0, 0.5)));
        Assert.True(((HybridShape)p!).IsNative && ((HybridShape)q!).IsNative, "split by the Tarazed kernel");
        Assert.RelNear(12000, k.MassProperties(p!).Volume + k.MassProperties(q!).Volume, 1e-12);
        // The parts go on to operations OpenCascade still does.
        var rounded = k.Fillet(q!, new[] { 0 }, 1);
        Assert.True(k.IsValid(rounded, out var problem), problem);
        // A ring cut at a slant, which used to go to OpenCascade, stays with the Tarazed kernel: two exact halves.
        var torus = k.Torus(Frame3d.XY, 10, 3);
        var (a, b2) = k.Split(torus, new Plane3d(Vec3d.Zero, new Vec3d(1, 0, 1)));
        Assert.True(((HybridShape)a!).IsNative && ((HybridShape)b2!).IsNative);
        Assert.RelNear(Math.PI * Math.PI * 90, k.MassProperties(a!).Volume, 1e-8);
        Assert.RelNear(Math.PI * Math.PI * 90, k.MassProperties(b2!).Volume, 1e-8);
        // A cut the Tarazed kernel does not do yet (a turned curve's surface at a slant) falls to OpenCascade, with the
        // same answer either way.
        var curve = SplineSeg2d.Interpolate(new[] { new Vec2d(3, 0), new Vec2d(7, 3), new Vec2d(5, 8), new Vec2d(2, 10) });
        var vase = k.Revolve(new PlanarProfile(Frame3d.XY, new Region2d(new Loop2d(new LineSeg2d(new Vec2d(0, 0), new Vec2d(3, 0)), curve, new LineSeg2d(new Vec2d(2, 10), new Vec2d(0, 10)), new LineSeg2d(new Vec2d(0, 10), new Vec2d(0, 0))))), new Axis3d(Vec3d.Zero, Vec3d.UnitY), MathX.TwoPi);
        var (c, d) = k.Split(vase, new Plane3d(new Vec3d(0, 5, 0), new Vec3d(1, 2, 0.5)));
        Assert.False(((HybridShape)c!).IsNative);
        Assert.RelNear(k.MassProperties(vase).Volume, k.MassProperties(c!).Volume + k.MassProperties(d!).Volume, 1e-4);
    }
}
