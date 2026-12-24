using TarazedCad.Core.Ops;
using TarazedCad.Core.Data;
using TarazedCad.Core.Session;
using TarazedCad.Core.Eval;
using TarazedCad.Core.Features;
using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Mathematics;
using TarazedCad.Sketching;
using TarazedCad.Testing;

/// <summary>
/// The author's case (22 Dec 2026): a box sketched and extruded, one corner bevelled, then the sketch changed further
/// back (something small added in the middle, the rectangle made bigger, the box made taller). The bevel must stay on
/// its corner: the part is held against the same part built with the change from the start and the bevel then picked.
/// </summary>
public static class EdgeNameTests
{
    private static Dictionary<string, object?> A(params (string K, object? V)[] kv) => kv.ToDictionary(x => x.K, x => x.V);
    private static void Ok(OpStatus st, CadSession s) => Kernels.Ok(st, s);

    /// <summary>A change made to the box's sketch or size: by name, and how it is made.</summary>
    public sealed record Change(string Name, Action<CadSession, string> InSketch, (string Param, double Value)[] Params);

    public static readonly Change[] Changes =
    {
        new("a small circle in the middle", (s, _) => Ok(s.Call("sketch.circle", new { X = 20.0, Y = 15.0, Radius = 3.0 }), s), Array.Empty<(string, double)>()),
        new("a small rectangle in the middle", (s, _) => Ok(s.Call("sketch.rectangle", new { X1 = 17.0, Y1 = 12.0, X2 = 23.0, Y2 = 18.0 }), s), Array.Empty<(string, double)>()),
        new("a slot in the middle", (s, _) => Ok(s.Call("sketch.slot", new { X1 = 14.0, Y1 = 15.0, X2 = 26.0, Y2 = 15.0, Width = 5.0 }), s), Array.Empty<(string, double)>()),
        new("a line across the rectangle", (s, _) => Ok(s.Call("sketch.line", new { X1 = 20.0, Y1 = 0.0, X2 = 20.0, Y2 = 30.0 }), s), Array.Empty<(string, double)>()),
        new("a small circle near the bevelled corner", (s, _) => Ok(s.Call("sketch.circle", new { X = 33.0, Y = 23.0, Radius = 2.0 }), s), Array.Empty<(string, double)>()),
        new("the rectangle made bigger", (s, _) => { }, new[] { ("w", 60.0), ("h", 45.0) }),
        new("the box made taller", (s, _) => { }, new[] { ("t", 35.0) }),
    };

    /// <summary>The sketch: a rectangle w × h at the origin, dimensioned by parameters; returns its id.</summary>
    private static string Rectangle(CadSession s, Change? first)
    {
        foreach (var name in new[] { "w", "h", "t" })
            Ok(s.Call("param.add", A(("name", name), ("expression", $"{V(first, name)} mm"))), s);
        double w = V(first, "w"), h = V(first, "h");
        Ok(s.Call("sketch.create", new { Plane = "XY" }), s);
        Ok(s.Call("sketch.rectangle", new { X1 = 0.0, Y1 = 0.0, X2 = w, Y2 = h }), s);
        var id = s.ActiveSketchId!;
        var model = ((SketchFeature)s.Doc.FindFeature(id)!).Model;
        int origin = model.OriginPoint();
        int corner = model.Points.Single(p => !p.IsReference && Math.Abs(p.X) < 1e-9 && Math.Abs(p.Y) < 1e-9).Id;
        var lines = model.Curves.Where(c => c.Type == SkCurveType.Line).ToList();
        int bottom = lines.Single(c => model.Point(c.PointIds[0]).Y == 0 && model.Point(c.PointIds[1]).Y == 0).Id;
        int left = lines.Single(c => model.Point(c.PointIds[0]).X == 0 && model.Point(c.PointIds[1]).X == 0).Id;
        Ok(s.Call("sketch.constrain", A(("type", "Coincident"), ("entities", $"{origin},{corner}"))), s);
        Ok(s.Call("sketch.dimension", A(("type", "HorizontalDistance"), ("entities", $"{bottom}"), ("value", "w"))), s);
        Ok(s.Call("sketch.dimension", A(("type", "VerticalDistance"), ("entities", $"{left}"), ("value", "h"))), s);
        first?.InSketch(s, id);
        Ok(s.Call("sketch.finish"), s);
        return id;
    }

    /// <summary>The value of w, h or t: as at first (40 × 30, 20 high), or as the change has it.</summary>
    private static double V(Change? change, string name) =>
        change?.Params.Where(p => p.Param == name).Select(p => (double?)p.Value).FirstOrDefault() ?? name switch { "w" => 40, "h" => 30, _ => 20 };

    /// <summary>The box: the profiles of the sketch but the small ones drawn in it (the rectangle, or its pieces) extruded "t" high.</summary>
    private static void Box(CadSession s, string sketchId)
    {
        var regions = s.State.Sketches[sketchId].Regions;
        var big = Enumerable.Range(0, regions.Count).Where(i => Math.Abs(regions[i].Area()) > 100).ToList();
        for (int k = 0; k < big.Count; k++)
            Ok(s.Call("select.item", A(("kind", "Profile"), ("key", sketchId), ("index", big[k]), ("extend", k > 0))), s);
        Ok(s.Call("feature.extrude", A(("distance", "t"), ("name", "Box"))), s);
    }

    /// <summary>The upright edge at the corner (w, h): picked and bevelled (a chamfer of 4 mm or a round of 4 mm).</summary>
    private static void Bevel(CadSession s, bool round, Change? change)
    {
        var body = s.State.Bodies.Single(b => b.Shape != null);
        var mesh = body.Mesh(s.Kernel, s.Evaluator.Tessellation);
        double w = V(change, "w"), h = V(change, "h"), t = V(change, "t");
        var at = new Vec3d(w, h, t / 2);
        int e = Enumerable.Range(0, mesh.Edges.Count).Where(i => mesh.Edges[i].Kind == CurveKind.Line && Math.Abs(mesh.Edges[i].Direction.Z) > 0.99)
            .OrderBy(i => Vec3d.Distance(mesh.Edges[i].Midpoint(), at)).First();
        Ok(s.Call("select.item", new { Kind = "Edge", Key = body.Key, Index = e }), s);
        Ok(round ? s.Call("feature.fillet", A(("radius", "4 mm"), ("tangent_chain", false), ("name", "Bevel")))
                 : s.Call("feature.chamfer", A(("distance", "4 mm"), ("name", "Bevel"))), s);
    }

    /// <summary>What happens: the change made after the bevel, against the part built with the change first.</summary>
    public static string Try(string kernel, Change change, bool round)
    {
        using var s = new CadSession(Kernels.All().Single(k => k.Name == kernel).Create());
        var sketch = Rectangle(s, null);
        Box(s, sketch);
        Bevel(s, round, null);
        if (s.Doc.Features.Any(f => f.Health == FeatureHealth.Error)) return "BUILD FAILED: " + string.Join(" | ", s.Doc.Features.Where(f => f.Health == FeatureHealth.Error).Select(f => f.Name + ": " + f.HealthMessage));
        if (change.Params.Length == 0)
        {
            Ok(s.Call("sketch.edit", A(("sketch", sketch))), s);
            change.InSketch(s, sketch);
            Ok(s.Call("sketch.finish"), s);
        }
        foreach (var (p, v) in change.Params) Ok(s.Call("param.set", A(("name", p), ("expression", $"{v} mm"))), s);
        using var fresh = new CadSession(Kernels.All().Single(k => k.Name == kernel).Create());
        var sk2 = Rectangle(fresh, change);
        Box(fresh, sk2);
        Bevel(fresh, round, change);
        var bad = s.Doc.Features.Where(f => f.Health is FeatureHealth.Error or FeatureHealth.Warning).Select(f => $"{f.Name} {f.Health}: {f.HealthMessage}").ToList();
        var a = s.State.Bodies.Where(b => b.Shape != null).ToList(); var b = fresh.State.Bodies.Where(x => x.Shape != null).ToList();
        if (a.Count != 1 || b.Count != 1) return $"bodies {a.Count} vs {b.Count}; {string.Join(" | ", bad)}";
        double va = s.Kernel.MassProperties(a[0].Shape!).Volume, vb = fresh.Kernel.MassProperties(b[0].Shape!).Volume;
        var ba = s.Kernel.Bounds(a[0].Shape!); var bb = fresh.Kernel.Bounds(b[0].Shape!);
        string common = "";
        if (kernel != "mesh")
        {
            var c = s.Kernel.MassProperties(s.Kernel.Boolean(BooleanOp.Intersect, a[0].Shape!, new[] { s.Kernel.Deserialize(fresh.Kernel.Serialize(b[0].Shape!)) })).Volume;
            common = $", common {c:F3}";
        }
        bool same = Math.Abs(va - vb) <= 1e-4 * vb && Vec3d.Distance(ba.Min, bb.Min) < 1e-3 && Vec3d.Distance(ba.Max, bb.Max) < 1e-3;
        return $"{(same ? "same" : "DIFFERENT")}: volume {va:F3} vs {vb:F3}{common}; {(bad.Count == 0 ? "no warnings" : string.Join(" | ", bad))}";
    }

    /// <summary>
    /// The author's case and its kin: the box's sketch changed after a corner was bevelled (something drawn in its middle,
    /// by the corner, the rectangle made bigger, the box taller), on every kernel, the bevel a chamfer and a round. The
    /// bevel stays on its corner: the part is the part built with the change from the start, with nothing to warn of.
    /// (Before v194 the island drawn in the middle took the extrude's profile: the box became the island and the bevel
    /// was lost; the rectangle made bigger lost the bevel's edge, 25 mm from where it was picked.)
    /// </summary>
    [Test]
    public static void ABevelKeepsItsCornerWhenTheSketchChangesBehindIt()
    {
        foreach (var (kernel, _) in Kernels.All())
            foreach (var change in Changes)
                foreach (bool round in new[] { false, true })
                {
                    var r = Try(kernel, change, round);
                    Assert.True(r.StartsWith("same:") && r.EndsWith("no warnings"), $"[{kernel}] {(round ? "round" : "chamfer")}, {change.Name}: {r}");
                }
    }

    /// <summary>
    /// A profile is found again by the sketch curves around it: a circle drawn in the middle of the rectangle (its
    /// centre where the rectangle's was) leaves the pick on the rectangle, now with a hole, and not on the circle.
    /// </summary>
    [Test]
    public static void AProfileIsFoundByTheCurvesAroundIt()
    {
        using var s = new CadSession(Kernels.All().First().Create());
        var id = Rectangle(s, null);
        var picked = EvalContext.MakeProfileRef(id, s.State.Sketches[id].Regions, 0);
        Assert.True(picked.Curves is { Count: 4 }, "the four lines of the rectangle are noted");
        Ok(s.Call("sketch.edit", A(("sketch", id))), s);
        Changes[0].InSketch(s, id);
        Ok(s.Call("sketch.finish"), s);
        var regions = s.State.Sketches[id].Regions;
        int found = EvalContext.MatchRegion(regions, picked);
        Assert.True(found >= 0 && regions[found].Holes.Count == 1 && Math.Abs(regions[found].Area() - (1200 - Math.PI * 9)) < 0.1,
            $"the rectangle with the circle as its hole: area {(found >= 0 ? regions[found].Area() : -1)}");
        // A pick without curves (a design saved before) is found as it was.
        int old = EvalContext.MatchRegion(regions, picked with { Curves = null });
        Assert.True(old >= 0, "found as before");
    }

    /// <summary>A pocket cut through the box with one of its corners bevelled, then moved by its sketch: the bevel goes with it.</summary>
    [Test]
    public static void ABevelOnAPocketGoesWithThePocket() => Kernels.ForEach((s, kernel) =>
    {
        void Build(CadSession c, double px)
        {
            var sk = Rectangle(c, null);
            Box(c, sk);
            Ok(c.Call("param.add", A(("name", "px"), ("expression", $"{px} mm"))), c);
            Ok(c.Call("sketch.create", new { Plane = "XY" }), c);
            Ok(c.Call("sketch.rectangle", new { X1 = px, Y1 = 8.0, X2 = px + 6, Y2 = 14.0 }), c);
            var id = c.ActiveSketchId!;
            var model = ((SketchFeature)c.Doc.FindFeature(id)!).Model;
            int origin = model.OriginPoint();
            int corner = model.Points.Single(p => !p.IsReference && Math.Abs(p.X - px) < 1e-9 && Math.Abs(p.Y - 8) < 1e-9).Id;
            var lines = model.Curves.Where(x => x.Type == SkCurveType.Line).ToList();
            int bottom = lines.Single(x => model.Point(x.PointIds[0]).Y == 8 && model.Point(x.PointIds[1]).Y == 8).Id;
            int left = lines.Single(x => model.Point(x.PointIds[0]).X == px && model.Point(x.PointIds[1]).X == px).Id;
            Ok(c.Call("sketch.dimension", A(("type", "HorizontalDistance"), ("entities", $"{origin},{corner}"), ("value", "px"))), c);
            Ok(c.Call("sketch.dimension", A(("type", "VerticalDistance"), ("entities", $"{origin},{corner}"), ("value", "8 mm"))), c);
            Ok(c.Call("sketch.dimension", A(("type", "HorizontalDistance"), ("entities", $"{bottom}"), ("value", "6 mm"))), c);
            Ok(c.Call("sketch.dimension", A(("type", "VerticalDistance"), ("entities", $"{left}"), ("value", "6 mm"))), c);
            Ok(c.Call("sketch.finish"), c);
            Ok(c.Call("select.item", new { Kind = "Profile", Key = id, Index = 0 }), c);
            Ok(c.Call("feature.extrude", A(("distance", "t"), ("operation", "Cut"), ("name", "Pocket"))), c);
            // The pocket's upright edge at its corner (px + 6, 14).
            var body = c.State.Bodies.Single(b => b.Shape != null);
            var mesh = body.Mesh(c.Kernel, c.Evaluator.Tessellation);
            var at = new Vec3d(px + 6, 14, 10);
            int e = Enumerable.Range(0, mesh.Edges.Count).Where(i => mesh.Edges[i].Kind == CurveKind.Line && Math.Abs(mesh.Edges[i].Direction.Z) > 0.99)
                .OrderBy(i => Vec3d.Distance(mesh.Edges[i].Midpoint(), at)).First();
            Ok(c.Call("select.item", new { Kind = "Edge", Key = body.Key, Index = e }), c);
            Ok(c.Call("feature.chamfer", A(("distance", "1.5 mm"), ("name", "Bevel"))), c);
            Good(c);
        }
        Build(s, 8);
        Ok(s.Call("param.set", A(("name", "px"), ("expression", "26 mm"))), s);
        using var fresh = new CadSession(Kernels.All().Single(k => k.Name == kernel).Create());
        Build(fresh, 26);
        Same(s, fresh, kernel, "a pocket moved 18 mm along X, its corner bevelled");
    });

    /// <summary>
    /// Shell's open face picked on the box's top, then the box's sketch changed (a circle in the middle, the rectangle
    /// bigger): the open face is still the top.
    /// </summary>
    [Test]
    public static void ShellsOpenFaceKeepsToTheTop() => Kernels.ForEach((s, kernel) =>
    {
        foreach (var change in new[] { Changes[0], Changes[5] })
        {
            void Build(CadSession c, Change? first)
            {
                var sk = Rectangle(c, first);
                Box(c, sk);
                var body = c.State.Bodies.Single(b => b.Shape != null);
                var mesh = body.Mesh(c.Kernel, c.Evaluator.Tessellation);
                int top = Enumerable.Range(0, mesh.Faces.Count).Where(i => mesh.FaceNormal(i).Z > 0.99).OrderByDescending(i => mesh.FaceCentroid(i).Z).First();
                Ok(c.Call("select.item", new { Kind = "Face", Key = body.Key, Index = top }), c);
                Ok(c.Call("feature.shell", A(("thickness", "2 mm"), ("name", "Shell"))), c);
                Good(c);
            }
            s.New();
            Build(s, null);
            Apply(s, change);
            using var fresh = new CadSession(Kernels.All().Single(k => k.Name == kernel).Create());
            Build(fresh, change);
            Same(s, fresh, kernel, $"the box shelled open at the top, then {change.Name}");
        }
    });

    /// <summary>
    /// A pocket with a corner bevelled, then the pocket suppressed: the bevel's edge is gone, and the bevel says so (it
    /// is refused, or warns that the edge now where it was is used); it never bevels another edge without a word.
    /// </summary>
    [Test]
    public static void AnEdgeThatIsGoneIsSaidSo() => Kernels.ForEach((s, kernel) =>
    {
        var sk = Rectangle(s, null);
        Box(s, sk);
        Ok(s.Call("sketch.create", new { Plane = "XY" }), s);
        Ok(s.Call("sketch.rectangle", new { X1 = 30.0, Y1 = 20.0, X2 = 36.0, Y2 = 26.0 }), s);
        var id = s.ActiveSketchId!;
        Ok(s.Call("sketch.finish"), s);
        Ok(s.Call("select.item", new { Kind = "Profile", Key = id, Index = 0 }), s);
        Ok(s.Call("feature.extrude", A(("distance", "t"), ("operation", "Cut"), ("name", "Pocket"))), s);
        var pocket = s.Doc.Features.Last();
        var body = s.State.Bodies.Single(b => b.Shape != null);
        var mesh = body.Mesh(s.Kernel, s.Evaluator.Tessellation);
        int e = Enumerable.Range(0, mesh.Edges.Count).Where(i => mesh.Edges[i].Kind == CurveKind.Line && Math.Abs(mesh.Edges[i].Direction.Z) > 0.99)
            .OrderBy(i => Vec3d.Distance(mesh.Edges[i].Midpoint(), new Vec3d(36, 26, 10))).First();
        Ok(s.Call("select.item", new { Kind = "Edge", Key = body.Key, Index = e }), s);
        Ok(s.Call("feature.chamfer", A(("distance", "1 mm"), ("name", "Bevel"))), s);
        Good(s);
        Ok(s.Call("timeline.suppress", A(("feature", pocket.Id))), s);
        var bevel = s.Doc.Features.Single(f => f.Name == "Bevel");
        Assert.True(bevel.Health == FeatureHealth.Error || bevel.Health == FeatureHealth.Warning && bevel.HealthMessage!.Contains("not there any more"),
            $"[{kernel}] the bevel says its edge is gone: {bevel.Health} {bevel.HealthMessage}");
    });

    /// <summary>A bevel's edge keeps its name through saving and opening, and is found by it after a change.</summary>
    [Test]
    public static void NamesAreSavedAndOpened() => Kernels.ForEach((s, kernel) =>
    {
        var sk = Rectangle(s, null);
        Box(s, sk);
        Bevel(s, false, null);
        var named = ((EdgeFeature)s.Doc.Features.Single(f => f.Name == "Bevel")).Edges.Single().Topo.Name;
        Assert.True(named != null && named.Contains(":side:") && named.Contains('|'), $"the edge is named after the two sides it lies between: {named}");
        string path = Path.Combine(Path.GetTempPath(), $"names_{Guid.NewGuid():N}.apx");
        try { s.Save(path); s.Open(path); } finally { File.Delete(path); }
        Assert.Equal(named, ((EdgeFeature)s.Doc.Features.Single(f => f.Name == "Bevel")).Edges.Single().Topo.Name, "the name read back");
        Apply(s, Changes[5]);
        using var fresh = new CadSession(Kernels.All().Single(k => k.Name == kernel).Create());
        var sk2 = Rectangle(fresh, Changes[5]);
        Box(fresh, sk2);
        Bevel(fresh, false, Changes[5]);
        Same(s, fresh, kernel, "saved, opened, then the rectangle made bigger");
    });

    /// <summary>
    /// The names of a box's faces stay what they were when its sketch is changed, and a face cut in two by a slot across
    /// it gives its name to both pieces, told apart.
    /// </summary>
    [Test]
    public static void FacesKeepTheirNames() => Kernels.ForEach((s, kernel) =>
    {
        var sk = Rectangle(s, null);
        Box(s, sk);
        IReadOnlyList<string> Names() => TopoNames.Faces(s.State.Bodies.Single(b => b.Shape != null), s.Kernel, s.Evaluator.Tessellation);
        var before = Names().OrderBy(n => n, StringComparer.Ordinal).ToList();
        Assert.Equal(6, before.Distinct().Count(), $"six faces, six names: {string.Join(", ", before)}");
        Assert.True(before.Count(n => n.Contains(":side:")) == 4 && before.Any(n => n.Contains(":start:")) && before.Any(n => n.Contains(":end:")), string.Join(", ", before));
        Apply(s, Changes[5]);
        Assert.Equal(string.Join(", ", before), string.Join(", ", Names().OrderBy(n => n, StringComparer.Ordinal)), "the same names after the rectangle was made bigger");
        // A slot cut across the whole top, from side to side, a third of the way down: the top in two pieces.
        Ok(s.Call("sketch.create", new { Plane = "XZ" }), s);
        var id = s.ActiveSketchId!;
        // The sketch's y runs up or down the design's Z as the XZ plane has it: the slot from 15 to 25 high either way.
        double up = s.State.Sketches[id].Frame.YDir.Z > 0 ? 1 : -1;
        Ok(s.Call("sketch.rectangle", new { X1 = 25.0, Y1 = 15.0 * up, X2 = 35.0, Y2 = 25.0 * up }), s);
        Ok(s.Call("sketch.finish"), s);
        Ok(s.Call("select.item", new { Kind = "Profile", Key = id, Index = 0 }), s);
        Ok(s.Call("feature.extrude", A(("extent", "ThroughAllBothSides"), ("operation", "Cut"), ("name", "Slot"))), s);
        Good(s);
        var after = Names();
        var top = before.Single(n => n.Contains(":end:"));
        // (The mesh kernel keeps the two pieces one face, as it keeps every set of triangles in one plane: still the top.)
        if (kernel == "mesh") Assert.True(after.Contains(top), $"the top, in two pieces as one face: {string.Join(", ", after)}");
        else Assert.Equal(2, after.Count(n => n.StartsWith(top + "#", StringComparison.Ordinal)), $"the top in two, told apart: {string.Join(", ", after)}");
    });

    private static void Apply(CadSession s, Change change)
    {
        if (change.Params.Length == 0)
        {
            var sketch = s.Doc.Features.OfType<SketchFeature>().First().Id;
            Ok(s.Call("sketch.edit", A(("sketch", sketch))), s);
            change.InSketch(s, sketch);
            Ok(s.Call("sketch.finish"), s);
        }
        foreach (var (p, v) in change.Params) Ok(s.Call("param.set", A(("name", p), ("expression", $"{v} mm"))), s);
    }

    internal static void Good(CadSession s)
    {
        var bad = s.Doc.Features.Where(f => f.Health is FeatureHealth.Error or FeatureHealth.Warning).Select(f => $"{f.Name} {f.Health}: {f.HealthMessage}").ToList();
        Assert.True(bad.Count == 0, string.Join(" | ", bad));
    }

    /// <summary>The design against the same part built otherwise: volume, bounds and (exact kernels) common volume.</summary>
    internal static void Same(CadSession s, CadSession fresh, string kernel, string what)
    {
        Good(s);
        Good(fresh);
        var a = s.State.Bodies.Where(b => b.Shape != null).ToList(); var b = fresh.State.Bodies.Where(x => x.Shape != null).ToList();
        Assert.Equal(b.Count, a.Count, $"[{kernel}] {what}: bodies");
        double va = s.Kernel.MassProperties(a[0].Shape!).Volume, vb = fresh.Kernel.MassProperties(b[0].Shape!).Volume;
        Assert.RelNear(vb, va, kernel == "mesh" ? 1e-4 : 1e-7, $"[{kernel}] {what}: volume");
        var ba = s.Kernel.Bounds(a[0].Shape!); var bb = fresh.Kernel.Bounds(b[0].Shape!);
        Assert.True(Vec3d.Distance(ba.Min, bb.Min) < 1e-3 && Vec3d.Distance(ba.Max, bb.Max) < 1e-3, $"[{kernel}] {what}: bounds {ba.Min}..{ba.Max} against {bb.Min}..{bb.Max}");
        if (kernel == "mesh") return;
        var common = s.Kernel.MassProperties(s.Kernel.Boolean(BooleanOp.Intersect, a[0].Shape!, new[] { s.Kernel.Deserialize(fresh.Kernel.Serialize(b[0].Shape!)) })).Volume;
        Assert.RelNear(va, common, 1e-7, $"[{kernel}] {what}: each inside the other");
    }

    [Test]
    public static void Probe()
    {
        if (Environment.GetEnvironmentVariable("NAMES_PROBE") == null) { Assert.Skip("probe: set NAMES_PROBE=1"); return; }
        foreach (var (kernel, _) in Kernels.All())
            foreach (var change in Changes)
                foreach (bool round in new[] { false, true })
                {
                    string r;
                    try { r = Try(kernel, change, round); } catch (Exception ex) { r = "THROWS " + ex.GetType().Name + ": " + ex.Message.Split('\n')[0]; }
                    Console.WriteLine($"    [{kernel}] {(round ? "round" : "chamfer")}, {change.Name}: {r}");
                }
    }
}
