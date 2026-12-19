using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Kernel.Brep;
using TarazedCad.Kernel.Occt;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>
/// Bodies scaled unequally or sheared: the Tarazed kernel's own work on its own shapes, also with OpenCascade behind it
/// (<see cref="HybridKernel"/>), and what becomes of them when a later feature has to go to OpenCascade after all.
/// </summary>
/// <remarks>
/// Such a body keeps its faces and edges; each surface becomes what the matrix makes of it. A plane stays a plane, a
/// cylinder becomes an ellipse swept along a line, a ball an ellipsoid. Volumes are exact: any matrix multiplies every
/// volume by the same number, its determinant, so the body's volume after is its volume before times that, and
/// cutting or joining before the matrix or after it has to give the same volume.
/// </remarks>
public static class SquashTests
{
    /// <summary>Three matrices that leave nothing round: an unequal scale, a shear, and both with a turn, a move and a mirror.</summary>
    private static IEnumerable<(string Name, Mat4d Matrix)> Matrices()
    {
        yield return ("scaled 2 by 0.5 by 3", Mat4d.Scale(new Vec3d(2, 0.5, 3)));
        yield return ("sheared", new Mat4d(1, 0.3, 0.2, 0, 0, 1, 0.4, 0, 0, 0, 1, 0, 0, 0, 0, 1));
        yield return ("scaled, sheared, turned and mirrored", Mat4d.Translate(3, -2, 5) * Mat4d.Rotate(new Vec3d(1, 2, 3).Normalized(), 0.7)
            * new Mat4d(1, 0.25, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1) * Mat4d.Scale(new Vec3d(1.5, 0.8, -1.1)));
    }

    /// <summary>The sample bodies, and some with cut and rounded faces on them.</summary>
    private static IEnumerable<(string Name, Shape Shape)> Bodies()
    {
        var b = K.Brep;
        foreach (var x in Samples.All()) yield return x;
        var block = b.Box(Frame3d.XY, 40, 30, 10);
        var drilled = b.Boolean(BooleanOp.Subtract, block, new[] { b.Cylinder(new Frame3d(new Vec3d(20, 15, -1), Vec3d.UnitX, Vec3d.UnitY), 5, 12) });
        yield return ("drilled block", drilled);
        yield return ("cross-drilled block", b.Boolean(BooleanOp.Subtract, drilled, new[] { b.Cylinder(new Frame3d(new Vec3d(-1, 15, 5), Vec3d.UnitY, Vec3d.UnitZ), 3, 42) }));
        yield return ("rounded block", b.Fillet(block, Enumerable.Range(0, b.EdgeCount(block)).ToList(), 2));
        yield return ("ball with a flat", b.Split(b.Sphere(Vec3d.Zero, 10), new Plane3d(new Vec3d(0, 0, 6), Vec3d.UnitZ)).Negative!);
        yield return ("countersunk block", b.Boolean(BooleanOp.Subtract, drilled, new[] { b.Cone(new Frame3d(new Vec3d(20, 15, 7), Vec3d.UnitX, Vec3d.UnitY), 5, 9, 4) }));
    }

    [Test]
    public static void AnyMatrixKeepsTheBodyAndItsVolumeIsExact()
    {
        var b = K.Brep;
        foreach (var (name, shape) in Bodies())
        {
            double before = b.MassProperties(shape).Volume;
            foreach (var (how, m) in Matrices())
            {
                string what = $"{name}, {how}";
                var made = b.Transform(shape, m);
                Assert.Equal(b.FaceCount(shape), b.FaceCount(made), what + ": the same faces");
                Assert.Equal(b.EdgeCount(shape), b.EdgeCount(made), what + ": the same edges");
                Assert.RelNear(before * Math.Abs(BrepShape.Det3(m)), K.Check(made, what, null, 0.02).Volume, 1e-9, what + ": the volume, times the matrix's determinant");
                Assert.RelNear(before * Math.Abs(BrepShape.Det3(m)), b.MassProperties(b.Deserialize(b.Serialize(made))).Volume, 1e-9, what + ": saved and loaded");
            }
        }
    }

    [Test]
    public static void ASquashedRoundSurfaceGoesOverAsASplineWithTheSameCoordinates()
    {
        var b = K.Brep;
        int tried = 0;
        foreach (var (name, shape) in Bodies())
            foreach (var (how, m) in Matrices())
            {
                int fi = -1;
                foreach (var f in ((BrepShape)b.Transform(shape, m)).Faces)
                {
                    fi++;
                    if (!OcctText.IsSquashed(f.Surface)) continue;
                    tried++;
                    string what = $"{name}, {how}, face {fi} ({f.Surface.GetType().Name})";
                    var spline = OcctText.Squashed(f);
                    Assert.True(spline.Weights == null, what + ": no weights");
                    // Everywhere the face's edges go, and across the stretch between them: the same point at the same (u, v).
                    double u0 = double.MaxValue, u1 = double.MinValue, v0 = double.MaxValue, v1 = double.MinValue, worst = 0;
                    foreach (var c in f.Loops.SelectMany(l => l.Coedges))
                        for (int i = 0; i <= 16; i++)
                        {
                            var uv = c.Pcurve.At(c.Edge.T0 + (c.Edge.T1 - c.Edge.T0) * i / 16);
                            u0 = Math.Min(u0, uv.X); u1 = Math.Max(u1, uv.X); v0 = Math.Min(v0, uv.Y); v1 = Math.Max(v1, uv.Y);
                            Assert.True(uv.X >= spline.UFirst - 1e-12 && uv.X <= spline.ULast + 1e-12 && uv.Y >= spline.VFirst - 1e-12 && uv.Y <= spline.VLast + 1e-12, what + ": an edge runs off the spline surface");
                        }
                    for (int i = 0; i <= 24; i++)
                        for (int j = 0; j <= 24; j++)
                        {
                            double u = u0 + (u1 - u0) * i / 24, v = v0 + (v1 - v0) * j / 24;
                            worst = Math.Max(worst, Vec3d.Distance(spline.At(u, v), f.Surface.At(u, v)));
                        }
                    Assert.True(worst <= 2e-9, $"{what}: the spline is {worst:E2} from the surface");
                    // A face that goes all the way round has a surface that closes on itself there.
                    if (u1 - u0 >= 2 * Math.PI - 1e-9) Assert.True(spline.UClosed, what + ": closed round u");
                }
            }
        Assert.True(tried > 50, $"only {tried} squashed faces tried");
    }

    [Test]
    public static void OpenCascadeTakesEverySquashedBody()
    {
        if (!OcctKernel.TryCreate(out var occ, out var why) || occ == null) { Assert.Skip("OpenCascade is not available: " + why); return; }
        using var closing = occ;
        var b = K.Brep;
        foreach (var (name, shape) in Bodies())
            foreach (var (how, m) in Matrices())
            {
                string what = $"{name}, {how}";
                var made = b.Transform(shape, m);
                var mine = b.MassProperties(made);
                Shape theirs;
                try { theirs = occ.Deserialize(b.ToOpenCascade(made)); }
                catch (KernelException e) { Assert.Fail($"{what}: not handed over: {e.Message}"); return; }
                bool ok = occ.IsValid(theirs, out var problem);
                Assert.True(ok, $"{what}: OpenCascade's check ({problem})");
                Assert.Equal(b.FaceCount(made), occ.FaceCount(theirs), what + ": faces");
                Assert.Equal(b.EdgeCount(made), occ.EdgeCount(theirs), what + ": edges");
                // The same body: OpenCascade's own triangles of it, a hundredth of a millimetre fine, enclose this
                // kernel's volume to within what such triangles can be out by over the whole skin. (That the
                // surfaces are the same ones to 2e-9 is the test above; this is that OpenCascade reads them so. Its
                // volume integral is held to what it can do on spline faces.)
                var mesh = occ.Tessellate(theirs, new TessellationOptions { LinearDeflection = 0.01, AngularDeflection = 0.1 });
                Assert.Near(mine.Volume, mesh.Volume(), 0.01 * mine.SurfaceArea, what + ": the volume inside OpenCascade's triangles");
                Assert.RelNear(mine.Volume, occ.MassProperties(theirs).Volume, 5e-3, what + ": OpenCascade's volume integral");
            }
    }

    [Test]
    public static void TheCombinedKernelScalesUnequallyItselfAndCarriesOn()
    {
        if (!OcctKernel.TryCreate(out var occ, out var why) || occ == null) { Assert.Skip("OpenCascade is not available: " + why); return; }
        using var k = new HybridKernel(occ);
        static bool Native(Shape s) => ((HybridShape)s).IsNative;
        double V(Shape s) => k.MassProperties(s).Volume;
        var m = Mat4d.Scale(new Vec3d(1, 2, 0.5));
        var block = k.Box(Frame3d.XY, 40, 30, 10);
        var hole = k.Cylinder(new Frame3d(new Vec3d(20, 15, -1), Vec3d.UnitX, Vec3d.UnitY), 5, 12);
        var drilled = k.Boolean(BooleanOp.Subtract, block, new[] { hole });

        // Scaled: the Tarazed kernel's own, with the same faces and edges; the hole is now an ellipse 10 by 20.
        var scaled = k.Transform(drilled, m);
        Assert.True(Native(scaled), "an unequal scale is the Tarazed kernel's own");
        Assert.True(k.IsValid(scaled, out var problem), problem);
        Assert.Equal(k.FaceCount(drilled), k.FaceCount(scaled));
        Assert.RelNear(12000 - Math.PI * 25 * 10, V(scaled), 1e-12, "scaled 1 by 2 by 0.5: the same volume");

        // Cutting after scaling is cutting before it: the same volume either way, and the Tarazed kernel's own.
        var late = k.Boolean(BooleanOp.Subtract, k.Transform(block, m), new[] { k.Transform(hole, m) });
        Assert.True(Native(late), "the cut of a scaled block by a scaled cylinder");
        Assert.RelNear(V(scaled), V(late), 1e-10, "cut after scaling");
        var (above, below) = k.Split(scaled, new Plane3d(new Vec3d(20, 30, 2.5), new Vec3d(1, 1, 1).Normalized()));
        Assert.True(Native(above!) && Native(below!), "split by a slanted plane");
        Assert.RelNear(V(scaled), V(above!) + V(below!), 1e-10, "the two parts");

        // Straight edges between flat faces are rounded by the Tarazed kernel as on any block: four upright edges of
        // radius 2 on a block 5 high.
        var mesh = k.Tessellate(scaled, TessellationOptions.Default);
        var upright = Enumerable.Range(0, mesh.Edges.Count).Where(i => mesh.Edges[i].Kind == CurveKind.Line && Math.Abs(mesh.Edges[i].Points[0].Z - mesh.Edges[i].Points[^1].Z) > 4
            && mesh.Edges[i].Points.All(p => Math.Abs(p.X - 20) > 19 && Math.Abs(p.Y - 30) > 29)).ToList();
        Assert.Equal(4, upright.Count);
        var rounded = k.Fillet(scaled, upright, 2);
        Assert.True(Native(rounded), "rounding the scaled block's upright edges");
        Assert.RelNear(V(scaled) - 4 * 5 * 4 * (1 - Math.PI / 4), V(rounded), 1e-10);

        // The rim of the hole is an ellipse now, 5 by 10. No circle's round fits it; the Tarazed kernel rolls a ball
        // along it, as along any curved edge. What that takes off is exact all the same: the top is flat and the
        // hole's wall upright, so the round's cross-section, r²(1 − π/4), goes once along the rim, and because the
        // strip lies outside a curve that turns through a whole turn, 2π times the section's moment about the rim,
        // r³(5/6 − π/4), comes on top.
        int rim = Enumerable.Range(0, mesh.Edges.Count).First(i => mesh.Edges[i].Kind != CurveKind.Line && mesh.Edges[i].Points.All(p => p.Z > 4.9));
        var eased = k.Fillet(scaled, new[] { rim }, 1);
        Assert.True(Native(eased), "the elliptic rim is rounded by the Tarazed kernel, rolling");
        Assert.True(k.IsValid(eased, out problem), problem);
        double around = 0;
        for (int i = 0; i < 4096; i++) { double t = 2 * Math.PI * i / 4096; around += Math.Sqrt(25 * Math.Sin(t) * Math.Sin(t) + 100 * Math.Cos(t) * Math.Cos(t)) * 2 * Math.PI / 4096; }
        Assert.RelNear(V(scaled) - ((1 - Math.PI / 4) * around + 2 * Math.PI * (5.0 / 6 - Math.PI / 4)), V(eased), 1e-9, "the rounded elliptic rim");

        // The scaled block hollowed from its top is the Tarazed kernel's too: the wall of an elliptic hole moved outward
        // is no ellipse but the hole's surface carried along its normals, an offset surface. What is taken out is
        // exact: 4 deep, the block's 38 by 58 inside its walls less the hole's outline grown by 1, whose area is the
        // ellipse's and a strip 1 wide along its rim and a circle of radius 1 (Steiner's formula).
        int top = Enumerable.Range(0, mesh.Faces.Count).Single(i => mesh.Faces[i].Kind == SurfaceKind.Plane
            && Enumerable.Range(0, mesh.TriangleCount).Where(t => mesh.TriangleFace[t] == i).All(t => { var (p, q, r) = mesh.Triangle(t); return p.Z > 4.9 && q.Z > 4.9 && r.Z > 4.9; }));
        var tray = k.Shell(scaled, new[] { top }, 1);
        Assert.True(Native(tray), "hollowing round an elliptic hole is the Tarazed kernel's");
        Assert.True(k.IsValid(tray, out problem), problem);
        Assert.RelNear(V(scaled) - 4 * (38 * 58 - (Math.PI * 50 + around + Math.PI)), V(tray), 1e-9, "the hollowed block");

        // An oval dome (how the dome feature makes one): a ball scaled to an ellipsoid and cut at its base, the Tarazed
        // kernel's own, and hollowed the Tarazed kernel's own as well, its inner side the ellipsoid carried 1 inward.
        var ellipsoid = k.Transform(k.Sphere(Vec3d.Zero, 30), Mat4d.Scale(new Vec3d(1, 20.0 / 30, 10.0 / 30)));
        Assert.True(Native(ellipsoid));
        var dome = k.Split(ellipsoid, new Plane3d(Vec3d.Zero, Vec3d.UnitZ)).Positive!;
        Assert.True(Native(dome), "the ellipsoid cut at its base");
        Assert.RelNear(2.0 / 3 * Math.PI * 30 * 20 * 10, V(dome), 1e-10, "half an ellipsoid");
        var domeMesh = k.Tessellate(dome, TessellationOptions.Default);
        int floor = Enumerable.Range(0, domeMesh.Faces.Count).Single(i => domeMesh.Faces[i].Kind == SurfaceKind.Plane);
        var hollow = k.Shell(dome, new[] { floor }, 1);
        Assert.True(Native(hollow), "the dome is hollowed by the Tarazed kernel");
        Assert.True(k.IsValid(hollow, out problem), problem);
        // (A wall 1 thick under the dome's skin: a little less than the skin's area times 1, since the wall's inner
        // side is the smaller. Not what lies between this ellipsoid and one of half axes 29, 19 and 9: that wall
        // is thinner than 1 everywhere but at the three axes.)
        double skin = k.MassProperties(dome).SurfaceArea - Math.PI * 30 * 20;
        Assert.True(V(hollow) < skin && V(hollow) > 0.9 * skin, $"the hollowed dome: {V(hollow)} under a skin of {skin}");
        Assert.True(V(hollow) > 2.0 / 3 * Math.PI * (30 * 20 * 10 - 29 * 19 * 9), "thicker than the wall between two ellipsoids");

        // A scaled body is written to STEP by TarazedCad itself and read back as the same body.
        string path = Path.Combine(Path.GetTempPath(), $"tarazedcad-squash-{Guid.NewGuid():N}.step");
        try
        {
            k.ExportStep(path, new[] { new ExportItem("Scaled", scaled, null, Mat4d.Identity), new ExportItem("Dome", dome, null, Mat4d.Identity) });
            Assert.True(File.ReadAllText(path).Contains("'TarazedCad STEP export'"), "written by TarazedCad");
            var back = k.ImportStep(path, TessellationOptions.Default).Walk().SelectMany(x => x.Node.Bodies).ToList();
            Assert.Equal(2, back.Count);
            Assert.RelNear(V(scaled) + V(dome), back.Sum(x => V(x.Shape!)), 1e-7, "read back");
        }
        finally { File.Delete(path); }
    }
}
