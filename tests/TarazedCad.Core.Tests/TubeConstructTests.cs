using TarazedCad.Core.Data;
using TarazedCad.Core.Eval;
using TarazedCad.Core.Features;
using TarazedCad.Core.Session;
using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>Construction planes on tubes: tangent at an angle round the tube, and across it tilted for a miter.</summary>
public static class TubeConstructTests
{
    private static SelItem CylinderFace(CadSession s, string bodyKey)
    {
        var mesh = s.State.Body(bodyKey)!.Mesh(s.Kernel, s.Evaluator.Tessellation);
        var i = Enumerable.Range(0, mesh.Faces.Count).First(f => mesh.Faces[f].Kind == SurfaceKind.Cylinder);
        return new SelItem(SelKind.Face, bodyKey, i, TopoRef.Face(mesh, i));
    }

    private static Frame3d Plane(CadSession s, ConstructionPlaneFeature f)
    {
        s.Doc.InsertFeature(f);
        s.Recompute();
        Assert.Equal(FeatureHealth.Ok, f.Health, f.HealthMessage);
        return s.State.Construction[f.Id].Plane;
    }

    [Test]
    public static void TangentPlaneTurnsRoundTheTube()
    {
        Kernels.ForEach((s, name) =>
        {
            // An upright tube (Ø20, 40 long): angles start at +X.
            Kernels.Ok(s.Call("feature.cylinder", new Dictionary<string, object?> { ["diameter"] = "20 mm", ["height"] = "40 mm" }), s);
            var face = CylinderFace(s, s.State.Bodies.Single().Key);
            var tube = AxisRef.OfFace(face.Key, face.Topo!.Value);
            var p0 = Plane(s, new ConstructionPlaneFeature { Mode = OffsetPlaneMode.TangentToFace, Tube = tube, Angle = "0 deg", Along = "15 mm" });
            Assert.True(p0.ZDir.ApproxEquals(Vec3d.UnitX, 1e-9), $"[{name}] normal {p0.ZDir}");
            Assert.True(new Plane3d(p0.Origin, p0.ZDir).SignedDistance(new Vec3d(10, 0, 0)) is var d0 && Math.Abs(d0) < 1e-6, $"[{name}] touches the tube at x = 10");
            Assert.Near(15, Math.Abs(p0.Origin.Z - 20), 1e-6, $"[{name}] 15 mm along the tube from its middle (z 20): {p0.Origin}");
            Assert.True(Math.Abs(Math.Abs(Vec3d.Dot(p0.XDir, Vec3d.UnitZ)) - 1) < 1e-9, $"[{name}] sketch X runs along the tube");
            var p90 = Plane(s, new ConstructionPlaneFeature { Mode = OffsetPlaneMode.TangentToFace, Tube = tube, Angle = "90 deg" });
            Assert.True(Math.Abs(Math.Abs(p90.ZDir.Y) - 1) < 1e-9, $"[{name}] a quarter turn round: {p90.ZDir}");
            Assert.Near(10, Math.Abs(Vec3d.Dot(p90.Origin, p90.ZDir)), 1e-6, $"[{name}] still tangent");
        });
    }

    [Test]
    public static void StartedOnATubeFaceItIsTangentToTheTube()
    {
        using var s = new CadSession(KernelFactory.CreateMeshKernel());
        Kernels.Ok(s.Call("feature.cylinder", new Dictionary<string, object?> { ["diameter"] = "20 mm", ["height"] = "40 mm" }), s);
        s.Selection.Set(CylinderFace(s, s.State.Bodies.Single().Key));
        Kernels.Ok(s.Call("feature.construction_plane", new Dictionary<string, object?> { ["angle"] = "30 deg" }), s);
        var f = s.Doc.Features.OfType<ConstructionPlaneFeature>().Single();
        Assert.Equal(OffsetPlaneMode.TangentToFace, f.Mode);
        Assert.Equal(AxisRefKind.Face, f.Tube?.Kind);
        var n = s.State.Construction[f.Id].Plane.ZDir;
        Assert.Near(Math.Cos(Math.PI / 6), n.X, 1e-9, $"30° round from +X: {n}");
    }

    [Test]
    public static void HorizontalTubeAnglesStartAtTheTop()
    {
        using var s = new CadSession(KernelFactory.CreateMeshKernel());
        Kernels.Ok(s.Call("feature.cylinder", new Dictionary<string, object?> { ["axis"] = "X", ["diameter"] = "20 mm", ["height"] = "50 mm", ["z"] = "30 mm" }), s);
        var face = CylinderFace(s, s.State.Bodies.Single().Key);
        var top = Plane(s, new ConstructionPlaneFeature { Mode = OffsetPlaneMode.TangentToFace, Tube = AxisRef.OfFace(face.Key, face.Topo!.Value), Angle = "0 deg" });
        Assert.True(top.ZDir.ApproxEquals(Vec3d.UnitZ, 1e-9), $"normal {top.ZDir}");
        Assert.Near(40, top.Origin.Z, 1e-6, "on top of the tube (centre z 30 + radius 10)");
    }

    [Test]
    public static void AcrossTubeTiltsForAMiter()
    {
        Kernels.ForEach((s, name) =>
        {
            Kernels.Ok(s.Call("feature.cylinder", new Dictionary<string, object?> { ["diameter"] = "20 mm", ["height"] = "40 mm" }), s);
            var key = s.State.Bodies.Single().Key;
            var face = CylinderFace(s, key);
            var axis = AxisRef.OfFace(face.Key, face.Topo!.Value);
            var square = Plane(s, new ConstructionPlaneFeature { Mode = OffsetPlaneMode.AcrossAxis, Axis = axis, Angle = "0 deg", Along = "20 mm" });
            Assert.True(Math.Abs(Math.Abs(square.ZDir.Z) - 1) < 1e-9, $"[{name}] square across: {square.ZDir}");
            var miter = Plane(s, new ConstructionPlaneFeature { Mode = OffsetPlaneMode.AcrossAxis, Axis = axis, Angle = "45 deg", Along = "20 mm" });
            Assert.Near(Math.Sqrt(0.5), Math.Abs(miter.ZDir.Z), 1e-9, $"[{name}] tilted 45°: {miter.ZDir}");
            Assert.Near(Math.Sqrt(0.5), Math.Abs(miter.ZDir.X), 1e-9, $"[{name}] leaning toward +X");
            Assert.True(miter.Origin.ApproxEquals(new Vec3d(0, 0, 20), 1e-6) || Math.Abs(Vec3d.Dot(miter.Origin - new Vec3d(0, 0, 20), miter.ZDir)) < 1e-6,
                $"[{name}] through the axis at the position: {miter.Origin}");
            // The sketch axes lie in the plane.
            Assert.True(Math.Abs(Vec3d.Dot(miter.YDir, miter.ZDir)) < 1e-9 && Math.Abs(Vec3d.Dot(miter.XDir, miter.ZDir)) < 1e-9);
        });
    }
}
