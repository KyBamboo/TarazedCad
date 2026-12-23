using System.IO.Compression;
using System.Text.Json.Nodes;
using TarazedCad.Core.Data;
using TarazedCad.Core.Features;
using TarazedCad.Core.Session;
using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>
/// Designs made before v194, whose picks note no sketch curves and no names, changed in v194 (found by the author on
/// the page on 23 Dec: a square sketched off the origin, extruded 34.38 mm, a 19.72 mm bevel on one upright corner,
/// all in v193; reopened in v194, a square drawn inside it: the box became the inner square, because the old pick,
/// found by where its middle was, took the smallest region round that point). An old pick found exactly as it was
/// made is now filled in with its curves and its name (PickUpgrades), and an old pick whose region has something drawn
/// inside it since is found by the area its outside encloses.
/// </summary>
public static class OldPickTests
{
    // The author's square and the square he drew inside it, in sketch millimetres (from his file).
    private const double X1 = -55.4291634163617, Y1 = -59.11947505039955, X2 = 58.540836583638296, Y2 = 43.86052494960045;
    private const double IX1 = -18.056449174303058, IY1 = -27.350463725819345, IX2 = 31.033550825696945, IY2 = 11.219536274180655;

    private static Dictionary<string, object?> A(params (string, object?)[] kv) => kv.ToDictionary(p => p.Item1, p => p.Item2);

    /// <summary>The author's steps: the square, its extrude, the bevel on the upright edge at (X2, Y2); with the inner square drawn first when asked.</summary>
    private static string Build(CadSession s, bool innerFirst)
    {
        Kernels.Ok(s.Call("sketch.create", new { Plane = "XY" }), s);
        Kernels.Ok(s.Call("sketch.rectangle", new { X1, Y1, X2, Y2 }), s);
        if (innerFirst) Kernels.Ok(s.Call("sketch.rectangle", new { X1 = IX1, Y1 = IY1, X2 = IX2, Y2 = IY2 }), s);
        var sketch = s.ActiveSketchId!;
        Kernels.Ok(s.Call("sketch.finish"), s);
        var regions = s.State.Sketches[sketch].Regions;
        int outer = Enumerable.Range(0, regions.Count).OrderByDescending(i => regions[i].Area()).First();
        Kernels.Ok(s.Call("select.item", A(("kind", "Profile"), ("key", sketch), ("index", outer))), s);
        Kernels.Ok(s.Call("feature.extrude", A(("distance", "34.38 mm"))), s);
        var body = s.State.Bodies.Single(b => b.Shape != null);
        var mesh = body.Mesh(s.Kernel, s.Evaluator.Tessellation);
        int e = Enumerable.Range(0, mesh.Edges.Count).Where(i => mesh.Edges[i].Kind == CurveKind.Line && Math.Abs(mesh.Edges[i].Direction.Z) > 0.99)
            .OrderBy(i => Vec3d.Distance(mesh.Edges[i].Midpoint(), new Vec3d(X2, Y2, 17.19))).First();
        Kernels.Ok(s.Call("select.item", new { Kind = "Edge", Key = body.Key, Index = e }), s);
        Kernels.Ok(s.Call("feature.chamfer", A(("distance", "19.72 mm"))), s);
        return sketch;
    }

    /// <summary>Saves the design and opens it again with its picks as v193 wrote them: no curves, no names.</summary>
    private static void AsIfMadeInV193(CadSession s)
    {
        var path = Path.Combine(Path.GetTempPath(), $"tarazed-oldpick-{Guid.NewGuid():N}.apx");
        try
        {
            Kernels.Ok(s.Call("wm.save", new { FilePath = path }), s);
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Update))
            {
                var entry = zip.GetEntry("document.json")!;
                JsonNode doc;
                using (var r = entry.Open()) doc = JsonNode.Parse(r)!;
                int stripped = 0;
                void Strip(JsonNode? n)
                {
                    if (n is JsonObject o)
                    {
                        if (o.ContainsKey("SketchId") && o.ContainsKey("Hint") && o.Remove("Curves")) stripped++;
                        if (o.ContainsKey("k") && o.ContainsKey("i") && o.Remove("n")) stripped++;
                        foreach (var kv in o.ToList()) Strip(kv.Value);
                    }
                    else if (n is JsonArray a) foreach (var x in a.ToList()) Strip(x);
                }
                Strip(doc);
                Assert.True(stripped >= 2, $"the profile's curves and the edge's name were in the file ({stripped})");
                entry.Delete();
                using var w = zip.CreateEntry("document.json").Open();
                using var sw = new StreamWriter(w);
                sw.Write(doc.ToJsonString());
            }
            s.New();
            s.Open(path);
        }
        finally { File.Delete(path); }
    }

    private static (double Volume, Box3d Bounds) Body(CadSession s)
    {
        var bodies = s.State.Bodies.Where(b => b.Shape != null).ToList();
        Assert.Equal(1, bodies.Count, "one body");
        return (s.Kernel.MassProperties(bodies[0].Shape!).Volume, s.Kernel.Bounds(bodies[0].Shape!));
    }

    private static void SameAsBuiltWithTheInnerSquareFirst(CadSession s, string kernel, string what)
    {
        Assert.True(s.Doc.Features.All(f => f.Health == FeatureHealth.Ok), $"[{kernel}] {what}: " + string.Join(" | ", s.Doc.Features.Select(f => $"{f.Name} {f.Health} {f.HealthMessage}")));
        using var fresh = new CadSession(Kernels.All().Single(k => k.Name == kernel).Create());
        Build(fresh, innerFirst: true);
        var (va, ba) = Body(s);
        var (vb, bb) = Body(fresh);
        Assert.RelNear(vb, va, 1e-6, $"[{kernel}] {what}: the box with the square hole and its bevel, as built with the hole first");
        Assert.True(Vec3d.Distance(ba.Min, bb.Min) < 1e-6 && Vec3d.Distance(ba.Max, bb.Max) < 1e-6, $"[{kernel}] {what}: bounds {ba.Min} {ba.Max} against {bb.Min} {bb.Max}");
        double ring = ((X2 - X1) * (Y2 - Y1) - (IX2 - IX1) * (IY2 - IY1)) * 34.38;
        Assert.True(va < ring && va > ring - 0.5 * 19.72 * 19.72 * 34.38 - 1, $"[{kernel}] {what}: the ring less the bevel ({va:F2} against {ring:F2}), not the inner square");
    }

    [Test]
    public static void AV193DesignChangedInV194KeepsItsBoxAndBevel() => Kernels.ForEach((s, kernel) =>
    {
        var sketch = Build(s, innerFirst: false);
        AsIfMadeInV193(s);
        var extrude = s.Doc.Features.OfType<ExtrudeFeature>().Single();
        var chamfer = s.Doc.Features.OfType<ChamferFeature>().Single();
        // Opened, the old picks are found exactly as they were made, and filled in.
        Assert.True(extrude.Profiles.Single().Curves is { Count: 4 }, $"[{kernel}] the old profile pick gets the square's four lines");
        if (kernel != "mesh") Assert.True(chamfer.Edges.Single().Topo.Name != null, $"[{kernel}] the old edge pick gets its name");
        // The author's change: a square drawn inside the first.
        Kernels.Ok(s.Call("sketch.edit", A(("sketch", sketch))), s);
        Kernels.Ok(s.Call("sketch.rectangle", new { X1 = IX1, Y1 = IY1, X2 = IX2, Y2 = IY2 }), s);
        Kernels.Ok(s.Call("sketch.finish"), s);
        SameAsBuiltWithTheInnerSquareFirst(s, kernel, "the square drawn inside after opening");
    });

    [Test]
    public static void AV193DesignSavedWithTheSquareAlreadyInsideIsTheBoxWithAHole() => Kernels.ForEach((s, kernel) =>
    {
        // The author's file as he sent it: the picks made in v193 before the inner square, the inner square drawn since.
        var sketch = Build(s, innerFirst: false);
        Kernels.Ok(s.Call("sketch.edit", A(("sketch", sketch))), s);
        Kernels.Ok(s.Call("sketch.rectangle", new { X1 = IX1, Y1 = IY1, X2 = IX2, Y2 = IY2 }), s);
        Kernels.Ok(s.Call("sketch.finish"), s);
        AsIfMadeInV193(s);
        SameAsBuiltWithTheInnerSquareFirst(s, kernel, "opened with the square already inside");
        Assert.True(s.Doc.Features.OfType<ExtrudeFeature>().Single().Profiles.Single().Curves is { Count: 4 }, $"[{kernel}] and the pick is filled in with the outer square's lines");
    });
}
