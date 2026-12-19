using TarazedCad.Core.Data;
using TarazedCad.Core.Features;
using TarazedCad.Core.Hardware;
using TarazedCad.Core.Serialization;
using TarazedCad.Core.Session;
using TarazedCad.Core.Threads;
using TarazedCad.Geometry;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>Panel cutouts (area removed, positions, every type) and a save/load round trip of threads, hardware and cutouts.</summary>
public static class CutoutTests
{
    /// <summary>120×80×3 panel (z 0..3) centred on the origin; returns its top face index.</summary>
    private static (EvalBodyRef Body, int Top) Panel(CadSession s)
    {
        Kernels.Ok(s.Call("feature.box", new Dictionary<string, object?> { ["length"] = "120 mm", ["width"] = "80 mm", ["height"] = "3 mm" }), s);
        var b = s.State.Bodies.Single();
        var mesh = b.Mesh(s.Kernel, s.Evaluator.Tessellation);
        var top = Enumerable.Range(0, mesh.Faces.Count).First(i => mesh.Faces[i].Kind == SurfaceKind.Plane && mesh.FaceNormal(i).Z > 0.99);
        return (new EvalBodyRef(b.Key), top);
    }

    private sealed record EvalBodyRef(string Key);

    private static double DArea(double dia, double flat)
    {
        double r = dia / 2;
        return Math.PI * r * r - (r * r * Math.Acos(flat / r) - flat * Math.Sqrt(r * r - flat * flat));
    }

    /// <summary>Area of a convex polygon with every corner filleted to r: A − r²·Σ(cot(θ/2) − (π − θ)/2).</summary>
    private static double RoundedTrapezoidArea(double w, double h, double r)
    {
        double bw = w - 2 * h * Math.Tan(10 * Math.PI / 180);
        double a = (w + bw) / 2 * h;
        foreach (var deg in new[] { 100.0, 100, 80, 80 })
        {
            var th = deg * Math.PI / 180;
            a -= r * r * (1 / Math.Tan(th / 2) - (Math.PI - th) / 2);
        }
        return a;
    }

    private static void Cut(CadSession s, string key, int face, Dictionary<string, object?> args)
    {
        Kernels.Ok(s.Call("select.item", new { Kind = "Face", Key = key, Index = face }), s);
        Kernels.Ok(s.Call("feature.panel_cutout", args), s);
        var f = s.Doc.Features.Last();
        Assert.Equal(FeatureHealth.Ok, f.Health, f.HealthMessage);
    }

    [Test]
    public static void CutoutsRemoveTheirArea() => Kernels.ForEach((s, kernel) =>
    {
        var (b, top) = Panel(s);
        double tol = kernel == "mesh" ? 4e-3 : 1e-5;
        var v0 = Kernels.Volume(s);
        // SMA D-hole (Samtec: Ø6.60, flat 2.80 from centre) at (-40, 20).
        Cut(s, b.Key, top, new() { ["type"] = "SmaDHole", ["x"] = "-40 mm", ["y"] = "20 mm" });
        var v1 = Kernels.Volume(s);
        Assert.RelNear(DArea(6.60, 2.80) * 3, v0 - v1, tol);
        // D-sub shell E (DE-9), front mount: 20.5 × 11.4 trapezoid, R1.57 corners, 2 × Ø3.18 on 24.99.
        Cut(s, b.Key, ThreadTests_TopFace(s, b.Key), new() { ["type"] = "DSub", ["shell"] = "E", ["x"] = "10 mm", ["y"] = "-15 mm" });
        var v2 = Kernels.Volume(s);
        var dsub = RoundedTrapezoidArea(20.5, 11.4, 0.062 * 25.4) + 2 * Math.PI * Math.Pow(0.125 * 25.4 / 2, 2);
        Assert.RelNear(dsub * 3, v1 - v2, tol);
        // MIL-DTL-38999 shell 11 square flange, rear mount: Ø0.796 in + 4 × Ø0.128 in on 0.812 in.
        Cut(s, b.Key, ThreadTests_TopFace(s, b.Key), new() { ["type"] = "Mil38999SquareFlange", ["shell"] = "11", ["mount"] = "Rear", ["x"] = "40 mm", ["y"] = "15 mm", ["rotation"] = "15 deg" });
        var v3 = Kernels.Volume(s);
        var mil = Math.PI * Math.Pow(0.796 * 25.4 / 2, 2) + 4 * Math.PI * Math.Pow(0.128 * 25.4 / 2, 2);
        Assert.RelNear(mil * 3, v2 - v3, tol);
        Assert.True(s.Kernel.IsValid(s.State.Bodies.Single().Shape!, out var p), p);
        // The cutout is parametric: moving it keeps the volume and moves the hole.
        var dsubFeature = s.Doc.Features.OfType<PanelCutoutFeature>().First(f => f.Type == CutoutType.DSub);
        Kernels.Ok(s.Call("timeline.set_property", new { Feature = dsubFeature.Id, Property = "x", Value = "-20 mm" }), s);
        Assert.RelNear(v3, Kernels.Volume(s), 1e-6);
    });

    private static int ThreadTests_TopFace(CadSession s, string key)
    {
        var mesh = s.State.Body(key)!.Mesh(s.Kernel, s.Evaluator.Tessellation);
        return Enumerable.Range(0, mesh.Faces.Count).Where(i => mesh.Faces[i].Kind == SurfaceKind.Plane && mesh.FaceNormal(i).Z > 0.99)
            .OrderByDescending(i => mesh.FaceArea(i)).First();
    }

    [Test]
    public static void EveryCutoutTypeAndShellIsValid()
    {
        foreach (CutoutType t in Enum.GetValues<CutoutType>())
        {
            var shells = CutoutGeometry.Shells(t);
            foreach (var shell in shells.Count == 0 ? new[] { "" } : shells)
                foreach (var mount in new[] { CutoutMount.Front, CutoutMount.Rear })
                {
                    var (regions, desc) = CutoutGeometry.Outline(t, shell, mount);
                    Assert.True(regions.Count >= 1 && desc.Length > 10, $"{t} {shell}");
                    foreach (var r in regions) Assert.True(r.Area() > 1, $"{t} {shell} area {r.Area()}");
                    // Mounting holes clear the main opening.
                    for (int i = 1; i < regions.Count; i++) Assert.False(regions[0].Contains(GeometryUtil_Centroid(regions[i])), $"{t} {shell} hole {i} inside the opening");
                }
        }
        // Spot checks against the cited tables.
        var j9 = CutoutGeometry.Mil38999[0];
        Assert.Near(0.698, j9.AA, 1e-12); Assert.Near(0.719, j9.C, 1e-12);
        Assert.Near(24.99, CutoutGeometry.DSub[0].Spacing, 0.01);
        Assert.Near(61.11, CutoutGeometry.DSub[4].Spacing, 0.01);
        Assert.Equal(4, CutoutGeometry.ShellIndex(CutoutType.DSub, "DD-50"));
    }

    private static Vec2d GeometryUtil_Centroid(Region2d r) => TarazedCad.Core.Eval.GeometryUtil.RegionCentroid(r);

    [Test]
    public static void ThroughAllCutoutAtAFarSketchPointReachesThePanel() => Kernels.ForEach((s, kernel) =>
    {
        // Through all at a sketch point cuts both ways from the sketch plane, here 600 mm below the panel.
        Panel(s);
        var v0 = Kernels.Volume(s);
        Kernels.Ok(s.Call("feature.construction_plane", new Dictionary<string, object?> { ["mode"] = "Offset", ["reference"] = "XY", ["distance"] = "-600 mm" }), s);
        Kernels.Ok(s.Call("sketch.create", new { Plane = s.Doc.Features.Last().Id }), s);
        Kernels.Ok(s.Call("sketch.point", new { X = 20.0, Y = 10.0 }), s);
        var sk = s.ActiveSketch!;
        Kernels.Ok(s.Call("sketch.finish"), s);
        Kernels.Ok(s.Call("select.item", new { Kind = "SketchPoint", Key = sk.Id, Index = sk.Model.Points.Last().Id }), s);
        Kernels.Ok(s.Call("feature.panel_cutout", new Dictionary<string, object?> { ["type"] = "SmaDHole" }), s);
        Assert.Equal(FeatureHealth.Ok, s.Doc.Features.Last().Health, s.Doc.Features.Last().HealthMessage);
        Assert.RelNear(DArea(6.60, 2.80) * 3, v0 - Kernels.Volume(s), kernel == "mesh" ? 4e-3 : 1e-5);
    });

    [Test]
    public static void SaveLoadRoundTripKeepsThreadsHardwareAndCutouts() => Kernels.ForEach((s, kernel) =>
    {
        var (b, top) = Panel(s);
        Cut(s, b.Key, top, new() { ["type"] = "SmaDHole", ["x"] = "-30 mm", ["y"] = "0 mm" });
        var sk = ThreadTests.PlateAndPointOnly(s, 20, 10);
        Kernels.Ok(s.Call("feature.hole", new Dictionary<string, object?> { ["point_sketch"] = sk, ["flip"] = true, ["depth"] = "2.5 mm", ["tap"] = "Tapped", ["tap_size"] = "M3x0.5" }), s);
        Kernels.Ok(s.Call("insert.hardware", new Dictionary<string, object?> { ["part"] = "pem_s", ["size"] = "M3", ["shank_code"] = "Code0" }), s);
        var vol = Kernels.Volume(s);
        var threads = ThreadService.Query(s).Select(t => t.ToString()).OrderBy(x => x).ToList();
        var comps = s.Doc.Components.Count;
        var path = Path.Combine(Path.GetTempPath(), $"tarazed-threads-{kernel}-{Guid.NewGuid():N}.apx");
        try
        {
            Kernels.Ok(s.Call("wm.save", new { FilePath = path }), s);
            s.New();
            s.Open(path);
            Assert.RelNear(vol, Kernels.Volume(s), 1e-9);
            Assert.Equal(comps, s.Doc.Components.Count);
            Assert.True(threads.SequenceEqual(ThreadService.Query(s).Select(t => t.ToString()).OrderBy(x => x)), string.Join(" | ", ThreadService.Query(s)));
            Assert.True(s.Doc.Features.Any(f => f is PanelCutoutFeature { Type: CutoutType.SmaDHole }));
            Assert.True(s.Doc.Features.OfType<HardwareFeature>().Single().ShankCode == PemShankCode.Code0);
            Assert.True(s.Doc.Features.OfType<HoleFeature>().Single().Tap == HoleTap.Tapped);
            Assert.True(s.Doc.Features.All(f => f.Health == FeatureHealth.Ok), string.Join(" | ", s.Doc.Features.Select(f => $"{f.Name}: {f.HealthMessage}")));
        }
        finally { File.Delete(path); }
    });
}
