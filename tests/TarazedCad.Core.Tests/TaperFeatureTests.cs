using TarazedCad.Core.Data;
using TarazedCad.Core.Eval;
using TarazedCad.Core.Features;
using TarazedCad.Core.Session;
using TarazedCad.Kernel;
using TarazedCad.Kernel.Brep;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>The Extrude feature's Taper Angle, on each kernel.</summary>
public static class TaperFeatureTests
{
    private static string Sketched(CadSession s, Action draw)
    {
        Kernels.Ok(s.Call("select.none"), s);
        Kernels.Ok(s.Call("sketch.create", new { Plane = "XY" }), s);
        draw();
        string sketch = s.ActiveSketchId!;
        Kernels.Ok(s.Call("sketch.finish"), s);
        Kernels.Ok(s.Call("select.item", new { Kind = "Profile", Key = sketch, Index = 0 }), s);
        return sketch;
    }

    [Test]
    public static void ARectangleExtrudedWithATaperAngle() => Kernels.ForEach((s, kernel) =>
    {
        Sketched(s, () => Kernels.Ok(s.Call("sketch.rectangle", new { X1 = 0.0, Y1 = 0.0, X2 = 40.0, Y2 = 30.0 }), s));
        Kernels.Ok(s.Call("feature.extrude", new Dictionary<string, object?> { ["distance"] = "10 mm", ["taper"] = "5 deg" }), s);
        var f = s.Doc.Features.OfType<ExtrudeFeature>().Single();
        Assert.Equal(FeatureHealth.Ok, f.Health, f.HealthMessage);
        Shape Now() => s.State.Bodies.Single().Shape!;
        // Each side leans in by 5 degrees: at height z the section is (40 − 2kz) by (30 − 2kz), k = tan 5°.
        double k = Math.Tan(5 * Math.PI / 180);
        double Upto(double h) => 1200 * h - 140 * k * h * h / 2 + 4 * k * k * h * h * h / 3;
        double tol = kernel == "tarazed" ? 1e-10 : 1e-6;
        Assert.RelNear(Upto(10), Kernels.Volume(s), tol);
        Assert.Equal(6, s.Kernel.FaceCount(Now()));
        if (kernel == "tarazed") Assert.True(((HybridShape)Now()).IsNative, "tapered by the Tarazed kernel itself");
        // Both ways from the sketch plane, 5 each: whole at the plane, and drawn in both ways from it.
        f.Extent = ExtentType.Symmetric; f.Distance = "5 mm";
        s.Recompute();
        Assert.Equal(FeatureHealth.Ok, f.Health, f.HealthMessage);
        Assert.RelNear(2 * Upto(5), Kernels.Volume(s), tol);
        var box = s.Kernel.Bounds(Now());
        Assert.True(box.Min.ApproxEquals(new Vec3d(0, 0, -5), 1e-6) && box.Max.ApproxEquals(new Vec3d(40, 30, 5), 1e-6), $"{box.Min} to {box.Max}");
        if (kernel == "tarazed") Assert.True(((HybridShape)Now()).IsNative, "tapered both ways by the Tarazed kernel itself");
        // Too steep for the outline: said in words.
        f.Extent = ExtentType.Distance; f.Distance = "20 mm"; f.Taper = "40 deg";
        s.Recompute();
        if (kernel != "mesh")
        {
            Assert.Equal(FeatureHealth.Error, f.Health);
            if (kernel == "tarazed") Assert.True(f.HealthMessage!.Contains("shrinks to nothing"), f.HealthMessage);
        }
    });

    /// <summary>
    /// The outline is whole where the extrude starts from (the sketch plane, or the Start Offset plane) and is drawn
    /// in going away from there, whichever way the extrude runs. Flip Direction and a negative distance turn the body
    /// over to the other side and change nothing else.
    /// </summary>
    [Test]
    public static void FlippedOrBackwardsTheOutlineStaysWhereTheExtrudeStarts() => Kernels.ForEach((s, kernel) =>
    {
        Sketched(s, () => Kernels.Ok(s.Call("sketch.rectangle", new { X1 = 0.0, Y1 = 0.0, X2 = 40.0, Y2 = 30.0 }), s));
        Kernels.Ok(s.Call("feature.extrude", new Dictionary<string, object?> { ["distance"] = "10 mm", ["taper"] = "5 deg" }), s);
        var f = s.Doc.Features.OfType<ExtrudeFeature>().Single();
        double k = Math.Tan(5 * Math.PI / 180);
        // The volume between the plane the outline is whole at and h away from it, drawn in (k) or let out (−k).
        double Upto(double h, double k) => 1200 * h - 140 * k * h * h / 2 + 4 * k * k * h * h * h / 3;
        double tol = kernel == "tarazed" ? 1e-10 : 1e-6;
        // What each setting must give: the body between two heights, 40 by 30 at the height the outline is whole at
        // and nowhere wider (drawn in) than that.
        void Expect(string what, double low, double high, double volume, bool drawnIn = true, int faces = 6)
        {
            s.Recompute();
            Assert.Equal(FeatureHealth.Ok, f.Health, $"{kernel}, {what}: {f.HealthMessage}");
            var shape = s.State.Bodies.Single().Shape!;
            Assert.RelNear(volume, Kernels.Volume(s), tol, $"{kernel}, {what}: volume");
            var box = s.Kernel.Bounds(shape);
            double wider = drawnIn ? 0 : 10 * k;
            Assert.True(box.Min.ApproxEquals(new Vec3d(-wider, -wider, low), 1e-6) && box.Max.ApproxEquals(new Vec3d(40 + wider, 30 + wider, high), 1e-6), $"{kernel}, {what}: {box.Min} to {box.Max}");
            Assert.Equal(faces, s.Kernel.FaceCount(shape), $"{kernel}, {what}: faces");
            Assert.True(s.Kernel.IsValid(shape, out var problem), $"{kernel}, {what}: {problem}");
            if (kernel == "tarazed") Assert.True(((HybridShape)shape).IsNative, $"{what}: made by the Tarazed kernel itself");
        }
        Expect("as drawn", 0, 10, Upto(10, k));
        f.Flip = true;
        Expect("flipped", -10, 0, Upto(10, k));
        f.Flip = false; f.Distance = "-10 mm";
        Expect("a negative distance", -10, 0, Upto(10, k));
        f.Flip = true;
        Expect("a negative distance, flipped", 0, 10, Upto(10, k));
        // Let out instead of drawn in: wider with the distance from the sketch plane, either way.
        f.Flip = false; f.Distance = "10 mm"; f.Taper = "-5 deg";
        Expect("let out", 0, 10, Upto(10, -k), drawnIn: false);
        f.Flip = true;
        Expect("let out, flipped", -10, 0, Upto(10, -k), drawnIn: false);
        // From a start offset: whole at the offset plane, also where the body then crosses the sketch plane.
        f.Flip = false; f.Taper = "5 deg"; f.StartOffset = "-3 mm";
        Expect("from 3 below the sketch", -3, 7, Upto(10, k));
        f.Flip = true;
        Expect("from 3 below the sketch, flipped", -7, 3, Upto(10, k));
        f.StartOffset = "4 mm";
        Expect("from 4 above the sketch, flipped", -14, -4, Upto(10, k));
        // Both ways: Flip changes nothing about a symmetric extent, and swaps the two sides of a two-sided one.
        f.StartOffset = "0 mm"; f.Extent = ExtentType.Symmetric; f.Distance = "5 mm";
        Expect("symmetric, flipped", -5, 5, 2 * Upto(5, k), faces: 10);
        f.Extent = ExtentType.TwoSides; f.Distance = "7 mm"; f.Distance2 = "3 mm";
        Expect("two sides, flipped", -7, 3, Upto(7, k) + Upto(3, k), faces: 10);
        f.Flip = false;
        Expect("two sides", -3, 7, Upto(7, k) + Upto(3, k), faces: 10);
    });

    /// <summary>A plate whose one end is a spline: the Tarazed kernel tapers it; OpenCascade cannot.</summary>
    [Test]
    public static void AnOutlineWithASplineInIt() => Kernels.ForEach((s, kernel) =>
    {
        if (kernel == "mesh") return;
        Sketched(s, () =>
        {
            Kernels.Ok(s.Call("sketch.line", new { X1 = 40.0, Y1 = 0.0, X2 = 0.0, Y2 = 0.0 }), s);
            Kernels.Ok(s.Call("sketch.line", new { X1 = 0.0, Y1 = 0.0, X2 = 0.0, Y2 = 20.0 }), s);
            Kernels.Ok(s.Call("sketch.line", new { X1 = 0.0, Y1 = 20.0, X2 = 40.0, Y2 = 20.0 }), s);
            Kernels.Ok(s.Call("sketch.spline", new { Points = "40,0; 46,3; 44,8; 48,12; 44,17; 40,20" }), s);
        });
        Kernels.Ok(s.Call("feature.extrude", new Dictionary<string, object?> { ["distance"] = "10 mm" }), s);
        var f = s.Doc.Features.OfType<ExtrudeFeature>().Single();
        double straight = Kernels.Volume(s);
        f.Taper = "5 deg";
        s.Recompute();
        if (kernel == "occt") { Assert.Equal(FeatureHealth.Error, f.Health); return; }
        Assert.Equal(FeatureHealth.Ok, f.Health, f.HealthMessage);
        var made = s.State.Bodies.Single().Shape!;
        Assert.True(made is BrepShape or HybridShape { IsNative: true }, "tapered by the Tarazed kernel itself");
        Assert.Equal(6, s.Kernel.FaceCount(made));
        Assert.True(s.Kernel.IsValid(made, out var problem), problem);
        double volume = Kernels.Volume(s);
        Assert.True(volume < straight && volume > 0.9 * straight, $"{volume} of {straight}");
    });
}
