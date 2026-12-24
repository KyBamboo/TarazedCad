using TarazedCad.Core.Data;
using TarazedCad.Core.Eval;
using TarazedCad.Core.Features;
using TarazedCad.Core.Ops;
using TarazedCad.Core.Session;
using TarazedCad.Geometry;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>
/// The author's "even if things move it still shouldn't lose its place" for every way of making a body, not Extrude
/// alone (v196): a box, cylinder, cone, dome, revolve, sweep, loft, shell or hole with an edge bevelled, then changed
/// further back so that it has other faces than before (hollowed, something drawn inside its profile, another hole)
/// and other sizes. The bevel stays on its edge: the part is the part built with the change from the start.
/// </summary>
public static class FeatureNameTests
{
    private static Dictionary<string, object?> A(params (string K, object? V)[] kv) => kv.ToDictionary(x => x.K, x => x.V);
    private static void Ok(OpStatus st, CadSession s) => Kernels.Ok(st, s);

    /// <summary>A part: how it is made (as it is at first, or with the change in it), the change made afterwards, and
    /// a point on the edge that is bevelled (at first, or with the change in it).</summary>
    public sealed record Part(string Name, Action<CadSession, bool> Build, Action<CadSession> Change, Func<bool, Vec3d> Edge);

    private static void Set(CadSession s, string feature, params (string Prop, object Value)[] values)
    {
        var id = s.Doc.Features.Single(f => f.Name == feature).Id;
        foreach (var (p, v) in values) Ok(s.Call("timeline.set_property", A(("feature", id), ("property", p), ("value", v))), s);
    }

    /// <summary>A primitive, then the values changed on it: made with them from the start, or set after.</summary>
    private static Part Primitive(string name, string op, (string, object?)[] at, (string Prop, object Value)[] change, Vec3d before, Vec3d after) =>
        new(name, (s, changed) =>
        {
            var args = A(at);
            args["name"] = "Base";
            if (changed) foreach (var (p, v) in change) args[p] = v;
            Ok(s.Call(op, args), s);
        }, s => Set(s, "Base", change), changed => changed ? after : before);

    /// <summary>A sketch on a plane; returns its id.</summary>
    private static string Sketch(CadSession s, string plane, Action draw)
    {
        Ok(s.Call("sketch.create", new { Plane = plane }), s);
        var id = s.ActiveSketchId!;
        draw();
        Ok(s.Call("sketch.finish"), s);
        return id;
    }

    /// <summary>The largest region of a sketch selected.</summary>
    private static void Pick(CadSession s, string sketch, bool extend = false)
    {
        var regions = s.State.Sketches[sketch].Regions;
        int big = Enumerable.Range(0, regions.Count).OrderByDescending(i => Math.Abs(regions[i].Area())).First();
        Ok(s.Call("select.item", A(("kind", "Profile"), ("key", sketch), ("index", big), ("extend", extend))), s);
    }

    private static void Rect(CadSession s, double x1, double y1, double x2, double y2) =>
        Ok(s.Call("sketch.rectangle", new { X1 = x1, Y1 = y1, X2 = x2, Y2 = y2 }), s);

    /// <summary>The design's first sketch opened, something drawn in it, and finished.</summary>
    private static void Draw(CadSession s, Action draw, int which = 0)
    {
        var id = s.Doc.Features.OfType<SketchFeature>().ElementAt(which).Id;
        Ok(s.Call("sketch.edit", A(("sketch", id))), s);
        draw();
        Ok(s.Call("sketch.finish"), s);
    }

    private static Vec3d V(double x, double y, double z) => new(x, y, z);

    public static readonly Part[] Parts =
    {
        Primitive("a box hollowed (closed at the bottom) and made longer", "feature.box", new (string, object?)[] { ("length", "40 mm"), ("width", "30 mm"), ("height", "20 mm") },
            new (string, object)[] { ("hollow", true), ("wall_thickness", "6 mm"), ("ends", "ClosedBottom"), ("length", "70 mm") }, V(20, 0, 20), V(35, 0, 20)),
        Primitive("a cylinder hollowed and made wider", "feature.cylinder", new (string, object?)[] { ("diameter", "30 mm"), ("height", "20 mm") },
            new (string, object)[] { ("hollow", true), ("wall_thickness", "6 mm"), ("ends", "ClosedBottom"), ("diameter", "50 mm") }, V(15, 0, 20), V(25, 0, 20)),
        Primitive("a cone hollowed and made wider", "feature.cone", new (string, object?)[] { ("base_diameter", "40 mm"), ("top_diameter", "30 mm"), ("height", "20 mm") },
            new (string, object)[] { ("hollow", true), ("wall_thickness", "6 mm"), ("ends", "ClosedBottom"), ("base_diameter", "60 mm"), ("top_diameter", "50 mm") }, V(15, 0, 20), V(25, 0, 20)),
        // (A solid dome's one edge is its base's rim.)
        Primitive("a hollow cylinder closed at the bottom and made wider, its inside edge bevelled", "feature.cylinder", new (string, object?)[] { ("diameter", "60 mm"), ("height", "20 mm"), ("hollow", true), ("wall_thickness", "6 mm") },
            new (string, object)[] { ("ends", "ClosedBottom"), ("diameter", "70 mm") }, V(24, 0, 20), V(29, 0, 20)),
        new("a revolve with a channel drawn inside its profile, made taller",
            (s, c) => { var k = Sketch(s, "XZ", () => { Tall(s, c); if (c) Rect(s, 14, 6, 17, 9); }); Pick(s, k); Ok(s.Call("feature.revolve", A(("name", "Base"))), s); },
            s => { Draw(s, () => Rect(s, 14, 6, 17, 9)); Ok(s.Call("param.set", A(("name", "t"), ("expression", "32 mm"))), s); },
            c => V(20, 0, c ? 32 : 20)),
        new("a part turn's revolve with a channel drawn inside its profile, made taller",
            (s, c) => { var k = Sketch(s, "XZ", () => { Tall(s, c); if (c) Rect(s, 14, 6, 17, 9); }); Pick(s, k); Ok(s.Call("feature.revolve", A(("name", "Base"), ("extent", "Angle"), ("angle", "120 deg"))), s); },
            s => { Draw(s, () => Rect(s, 14, 6, 17, 9)); Ok(s.Call("param.set", A(("name", "t"), ("expression", "32 mm"))), s); },
            c => V(20, 0, c ? 32 : 20)),
        new("a sweep with a hole drawn inside its profile, its path longer",
            (s, c) => { var p = Sketch(s, "XY", () => { Wide(s, c, 10); if (c) Ok(s.Call("sketch.circle", new { X = 6.0, Y = 5.0, Radius = 2.0 }), s); });
                        var q = Sketch(s, "XZ", () => { Ok(s.Call("sketch.line", new { X1 = 0.0, Y1 = 0.0, X2 = 0.0, Y2 = 30.0 }), s); });
                        Pick(s, p); Ok(s.Call("select.item", A(("kind", "Sketch"), ("key", q), ("extend", true))), s); Ok(s.Call("feature.sweep", A(("name", "Base"))), s); },
            s => { Draw(s, () => Ok(s.Call("sketch.circle", new { X = 6.0, Y = 5.0, Radius = 2.0 }), s)); Ok(s.Call("param.set", A(("name", "t"), ("expression", "32 mm"))), s); },
            c => V((c ? 32 : 20) / 2.0, 10, 30)),
        new("holes with one more drilled before them in the plate, made wider",
            (s, c) => { Ok(s.Call("feature.box", A(("length", "100 mm"), ("width", "40 mm"), ("height", "10 mm"), ("name", "Plate"))), s);
                        var k = Sketch(s, "XY", () => { foreach (var x in c ? new[] { 10.0, 30.0, -25.0 } : new[] { 10.0, 30.0 }) Ok(s.Call("sketch.point", new { X = x, Y = 0.0 }), s); });
                        Ok(s.Call("feature.hole", A(("point_sketch", k), ("diameter", c ? "9 mm" : "6 mm"), ("extent", "ThroughAll"), ("flip", true), ("name", "Base"))), s); },
            s => { Draw(s, () => Ok(s.Call("sketch.point", new { X = -25.0, Y = 0.0 }), s)); Set(s, "Base", ("diameter", "9 mm")); },
            c => V(30 + (c ? 4.5 : 3), 0, 10)),
        new("a shell, an inside edge bevelled, a post then drawn in the middle and the box longer",
            (s, c) => { var k = Sketch(s, "XY", () => { Wide(s, c, 30); if (c) Rect(s, 8, 13, 12, 17); }); Pick(s, k);
                        Ok(s.Call("feature.extrude", A(("distance", "20 mm"), ("name", "Box"))), s);
                        Face(s, V(1, 1, 20)); Ok(s.Call("feature.shell", A(("thickness", "2 mm"), ("name", "Base"))), s); },
            s => { Draw(s, () => Rect(s, 8, 13, 12, 17)); Ok(s.Call("param.set", A(("name", "t"), ("expression", "32 mm"))), s); },
            c => V((c ? 32 : 20) - 2, 28, 11)),
        Primitive("a hollow dome given two inner walls and made wider, its inside rim bevelled", "feature.dome", new (string, object?)[] { ("diameter", "60 mm"), ("hollow", true), ("wall_thickness", "6 mm") },
            new (string, object)[] { ("diameter", "90 mm"), ("inner_walls", "4 6; 4 6") }, V(24, 0, 0), V(39, 0, 0)),
        Primitive("a dome hollowed and made wider", "feature.dome", new (string, object?)[] { ("diameter", "60 mm") },
            new (string, object)[] { ("hollow", true), ("wall_thickness", "6 mm"), ("diameter", "90 mm") }, V(30, 0, 0), V(45, 0, 0)),
        new("holes made counterbored and wider, their far rim bevelled",
            (s, c) => { Ok(s.Call("feature.box", A(("length", "100 mm"), ("width", "40 mm"), ("height", "10 mm"), ("name", "Plate"))), s);
                        var k = Sketch(s, "XY", () => { foreach (var x in new[] { -25.0, 10.0, 30.0 }) Ok(s.Call("sketch.point", new { X = x, Y = 0.0 }), s); });
                        var args = A(("point_sketch", k), ("diameter", c ? "9 mm" : "6 mm"), ("extent", "ThroughAll"), ("flip", true), ("name", "Base"));
                        if (c) { args["type"] = "Counterbore"; args["counterbore_diameter"] = "14 mm"; args["counterbore_depth"] = "4 mm"; }
                        Ok(s.Call("feature.hole", args), s); },
            s => Set(s, "Base", ("type", "Counterbore"), ("counterbore_diameter", "14 mm"), ("counterbore_depth", "4 mm"), ("diameter", "9 mm")),
            c => V(10 + (c ? 4.5 : 3), 0, 10)),
        new("a loft with a hole drawn through both its sections, its base wider",
            (s, c) => { var p = Sketch(s, "XY", () => { Wide(s, c, 20); if (c) Rect(s, 8, 8, 12, 12); });
                        Ok(s.Call("feature.construction_plane", A(("mode", "Offset"), ("reference", "XY"), ("distance", "15 mm"), ("name", "Up"))), s);
                        var up = s.Doc.Features.OfType<ConstructionPlaneFeature>().Last().Id;
                        var q = Sketch(s, up, () => { Rect(s, 3, 3, 17, 17); if (c) Rect(s, 8, 8, 12, 12); });
                        Pick(s, p); Pick(s, q, true); Ok(s.Call("feature.loft", A(("name", "Base"))), s); },
            s => { Draw(s, () => Rect(s, 8, 8, 12, 12)); Draw(s, () => Rect(s, 8, 8, 12, 12), 1); Ok(s.Call("param.set", A(("name", "t"), ("expression", "32 mm"))), s); },
            c => V(10, 3, 15)),
        new("two bodies made one by Combine, the peg then hollowed and made wider",
            (s, c) => { Ok(s.Call("feature.box", A(("length", "80 mm"), ("width", "80 mm"), ("height", "10 mm"), ("name", "Plate"))), s);
                        var peg = A(("diameter", c ? "50 mm" : "30 mm"), ("height", "30 mm"), ("name", "Base"));
                        if (c) { peg["hollow"] = true; peg["wall_thickness"] = "6 mm"; }
                        Ok(s.Call("feature.cylinder", peg), s);
                        var keys = s.State.Bodies.Where(b => b.Shape != null).Select(b => b.Key).ToList();
                        Ok(s.Call("feature.combine", A(("target", new List<string> { keys[0] }), ("tools", new List<string> { keys[1] }), ("name", "One"))), s); },
            s => Set(s, "Base", ("hollow", true), ("wall_thickness", "6 mm"), ("diameter", "50 mm")),
            c => V(c ? 25 : 15, 0, 30)),
    };

    /// <summary>A rectangle from x = 10 to 20 (out from the axis) and 0 to t high.</summary>
    private static void Tall(CadSession s, bool changed) => Dimensioned(s, changed, 10, 0, 20, true);
    /// <summary>A rectangle t wide and h deep from the origin.</summary>
    private static void Wide(CadSession s, bool changed, double h) => Dimensioned(s, changed, 0, 0, h, false);

    private static void Dimensioned(CadSession s, bool changed, double x, double y, double other, bool tall)
    {
        double t = changed ? 32 : 20;
        Ok(s.Call("param.add", A(("name", "t"), ("expression", $"{t} mm"))), s);
        double x2 = tall ? other : x + t, y2 = tall ? y + t : y + other;
        Rect(s, x, y, x2, y2);
        var model = ((SketchFeature)s.Doc.FindFeature(s.ActiveSketchId!)!).Model;
        int At(double px, double py) => model.Points.First(p => !p.IsReference && Math.Abs(p.X - px) < 1e-9 && Math.Abs(p.Y - py) < 1e-9).Id;
        Ok(s.Call("sketch.constrain", A(("type", "Fix"), ("entities", $"{At(x, y)}"))), s);
        Ok(s.Call("sketch.constrain", A(("type", "Fix"), ("entities", $"{(tall ? At(x2, y) : At(x, y2))}"))), s);
        var ends = tall ? $"{At(x, y)},{At(x, y2)}" : $"{At(x, y)},{At(x2, y)}";
        Ok(s.Call("sketch.dimension", A(("type", tall ? "VerticalDistance" : "HorizontalDistance"), ("entities", ends), ("value", "t"))), s);
    }

    private static EvalBody Body(CadSession s) => s.State.Bodies.First(b => b.Shape != null);

    private static void Face(CadSession s, Vec3d at)
    {
        var body = Body(s);
        var mesh = body.Mesh(s.Kernel, s.Evaluator.Tessellation);
        int f = Enumerable.Range(0, mesh.Faces.Count).OrderBy(i => mesh.DistanceToFace(i, at)).First();
        Ok(s.Call("select.item", new { Kind = "Face", Key = body.Key, Index = f }), s);
    }

    /// <summary>The edge through a point bevelled 1 mm.</summary>
    private static void Bevel(CadSession s, Vec3d at)
    {
        var body = Body(s);
        var mesh = body.Mesh(s.Kernel, s.Evaluator.Tessellation);
        double Away(MeshEdge e)
        {
            double best = double.MaxValue;
            for (int i = 1; i < e.Points.Count; i++)
            {
                var ab = e.Points[i] - e.Points[i - 1];
                double u = ab.LengthSquared > 0 ? Math.Clamp(Vec3d.Dot(at - e.Points[i - 1], ab) / ab.LengthSquared, 0, 1) : 0;
                best = Math.Min(best, Vec3d.Distance(at, e.Points[i - 1] + ab * u));
            }
            return best;
        }
        int edge = Enumerable.Range(0, mesh.Edges.Count).Where(i => !mesh.Edges[i].IsSeam).OrderBy(i => Away(mesh.Edges[i])).First();
        Assert.True(Away(mesh.Edges[edge]) < 0.1, $"an edge through {at}: {Away(mesh.Edges[edge])} away");
        Ok(s.Call("select.item", new { Kind = "Edge", Key = body.Key, Index = edge }), s);
        Ok(s.Call("feature.chamfer", A(("distance", "1 mm"), ("name", "Bevel"))), s);
    }

    /// <summary>One part on one kernel; null where the bevel is on its edge, else what is wrong.</summary>
    private static string? Try(Func<TarazedCad.Kernel.IGeometryKernel> create, string kernel, Part part)
    {
        try
        {
            using var s = new CadSession(create());
            part.Build(s, false);
            Bevel(s, part.Edge(false));
            EdgeNameTests.Good(s);
            part.Change(s);
            using var fresh = new CadSession(create());
            part.Build(fresh, true);
            Bevel(fresh, part.Edge(true));
            EdgeNameTests.Same(s, fresh, kernel, part.Name);
            return null;
        }
        catch (Exception e) { return $"[{kernel}] {part.Name}: {e.Message.Split('\n')[0]}"; }
    }

    [Test]
    public static void ABevelKeepsItsEdgeHoweverTheBodyWasMade()
    {
        var wrong = new List<string>();
        foreach (var (kernel, create) in Kernels.All())
            foreach (var part in Parts)
                if (Try(create, kernel, part) is { } w) wrong.Add(w);
        Assert.True(wrong.Count == 0, $"{wrong.Count} lost their edge:\n      " + string.Join("\n      ", wrong));
    }

    /// <summary>
    /// The names every feature gives, on every kernel: each face and each edge one of its own, and none left "new" or
    /// "other" (told apart by their order alone).
    /// </summary>
    [Test]
    public static void EveryFaceHasANameOfItsOwn()
    {
        bool print = Environment.GetEnvironmentVariable("NAMES_PROBE") != null;
        void Path(CadSession s) => Ok(s.Call("sketch.line", new { X1 = 0.0, Y1 = 0.0, X2 = 0.0, Y2 = 30.0 }), s);
        var more = new (string Name, Action<CadSession> Build)[]
        {
            ("sphere", s => Ok(s.Call("feature.sphere"), s)),
            ("torus", s => Ok(s.Call("feature.torus"), s)),
            ("cone to a point", s => Ok(s.Call("feature.cone"), s)),
            ("box hung below its plane", s => Ok(s.Call("feature.box", A(("height", "-20 mm"))), s)),
            ("sealed box in a box", s => Ok(s.Call("feature.box", A(("hollow", true), ("ends", "ClosedBoth"), ("inner_walls", "2 2"))), s)),
            ("cup in a cup", s => Ok(s.Call("feature.cylinder", A(("diameter", "40 mm"), ("hollow", true), ("ends", "ClosedBottom"), ("inner_walls", "2 2"))), s)),
            ("hollow cone", s => Ok(s.Call("feature.cone", A(("base_diameter", "60 mm"), ("top_diameter", "30 mm"), ("hollow", true), ("ends", "ClosedTop"), ("inner_walls", "2 2"))), s)),
            ("oval dome", s => Ok(s.Call("feature.oval_dome", A(("hollow", true))), s)),
            ("box shelled into three", s => { Ok(s.Call("feature.box", A(("length", "60 mm"), ("width", "60 mm"), ("height", "40 mm"))), s); Face(s, V(1, 1, 40)); Ok(s.Call("feature.shell", A(("thickness", "2 mm"), ("inner_walls", "1 2; 2 3"))), s); }),
            ("cylinder shelled outwards", s => { Ok(s.Call("feature.cylinder"), s); Face(s, V(1, 1, 30)); Ok(s.Call("feature.shell", A(("thickness", "2 mm"), ("direction", "Outside"))), s); }),
            ("box shelled outwards", s => { Ok(s.Call("feature.box"), s); Face(s, V(1, 1, 20)); Ok(s.Call("feature.shell", A(("thickness", "2 mm"), ("direction", "Outside"))), s); }),
            ("sweep round a corner", s => { var p = Sketch(s, "XY", () => Rect(s, -3, -3, 3, 3)); var q = Sketch(s, "XZ", () => { Path(s); Ok(s.Call("sketch.line", new { X1 = 0.0, Y1 = 30.0, X2 = 40.0, Y2 = 30.0 }), s); });
                Pick(s, p); Ok(s.Call("select.item", A(("kind", "Sketch"), ("key", q), ("extend", true))), s); Ok(s.Call("feature.sweep"), s); }),
            ("countersunk holes", s => { Ok(s.Call("feature.box", A(("length", "100 mm"), ("height", "20 mm"))), s); var k = Sketch(s, "XY", () => { foreach (var x in new[] { -25.0, 10.0 }) Ok(s.Call("sketch.point", new { X = x, Y = 0.0 }), s); });
                Ok(s.Call("feature.hole", A(("point_sketch", k), ("type", "Countersink"), ("depth", "12 mm"), ("flip", true))), s); }),
        };
        var wrong = new List<string>();
        foreach (var (kernel, create) in Kernels.All())
            foreach (var (name, build) in Parts.Select(p => (p.Name, (Action<CadSession>)(s => p.Build(s, true)))).Concat(more))
            {
                if (kernel == "mesh" && name.EndsWith("outwards")) continue; // (the mesh kernel hollows inward only)
                using var s = new CadSession(create());
                try { build(s); } catch (Exception e) { wrong.Add($"[{kernel}] {name}: not made: {e.Message.Split('\n')[0]}"); continue; }
                if (s.Doc.Features.FirstOrDefault(f => f.Health == FeatureHealth.Error) is { } failed) { wrong.Add($"[{kernel}] {name}: {failed.Name}: {failed.HealthMessage}"); continue; }
                foreach (var body in s.State.Bodies.Where(b => b.Shape != null))
                {
                    var faces = TopoNames.Faces(body, s.Kernel, s.Evaluator.Tessellation);
                    if (print) Console.WriteLine($"    [{kernel}] {name}, {body.DefaultName}: {string.Join("  ", faces.Select((f, i) => f + (f.Contains(":other") ? $" at {body.Mesh(s.Kernel, s.Evaluator.Tessellation).FaceCentroid(i)} {body.Mesh(s.Kernel, s.Evaluator.Tessellation).Faces[i].Kind}" : "")))}");
                    var bad = faces.Where(f => f.Contains(":new") || f.Contains(":other")).ToList();
                    if (bad.Count > 0) wrong.Add($"[{kernel}] {name}, {body.DefaultName}: {string.Join(" ", bad)}");
                    if (faces.Distinct().Count() != faces.Count) wrong.Add($"[{kernel}] {name}, {body.DefaultName}: a name twice");
                }
            }
        Assert.True(wrong.Count == 0, $"{wrong.Count}:\n      " + string.Join("\n      ", wrong));
    }

    /// <summary>
    /// A design saved by v195, whose picks hold the names v195 gave ("Base:new#3"): it opens with its bevels where they
    /// were and nothing to warn of, its picks take the names of today, and from then on it keeps its edges as a design
    /// made today does.
    /// </summary>
    [Test]
    public static void ADesignSavedInV195TakesTheNewNames()
    {
        var wrong = new List<string>();
        foreach (var (kernel, create) in Kernels.All())
            foreach (var part in Parts)
            {
                try
                {
                    using var s = new CadSession(create());
                    part.Build(s, false);
                    var before = Body(s);
                    Bevel(s, part.Edge(false));
                    var bevel = s.Doc.Features.OfType<ChamferFeature>().Single();
                    var today = bevel.Edges.ToList();
                    for (int i = 0; i < bevel.Edges.Count; i++)
                    {
                        var topo = bevel.Edges[i].Topo;
                        int at = TopoNames.Find(before, topo.Kind, topo.Name!, s.Kernel, s.Evaluator.Tessellation);
                        bevel.Edges[i] = bevel.Edges[i] with { Topo = topo with { Name = TopoNames.Of(before, topo.Kind, at, s.Kernel, s.Evaluator.Tessellation, old: true) } };
                    }
                    if (!bevel.Edges.All(e => e.Topo.Name!.Contains(":new"))) throw new Exception("not a v195 name: " + bevel.Edges[0].Topo.Name);
                    string file = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"tarazed_v195_{Guid.NewGuid():N}.apx");
                    Ok(s.Call("wm.save", new { FilePath = file }), s);
                    using var t = new CadSession(create());
                    Ok(t.Call("wm.open", new { FilePath = file }), t);
                    File.Delete(file);
                    EdgeNameTests.Same(t, s, kernel, part.Name + ", opened");
                    var now = t.Doc.Features.OfType<ChamferFeature>().Single().Edges;
                    if (!now.Select(e => e.Topo.Name).SequenceEqual(today.Select(e => e.Topo.Name))) throw new Exception($"its picks keep the old names: {now[0].Topo.Name}, not {today[0].Topo.Name}");
                    part.Change(t);
                    using var fresh = new CadSession(create());
                    part.Build(fresh, true);
                    Bevel(fresh, part.Edge(true));
                    EdgeNameTests.Same(t, fresh, kernel, part.Name + ", opened and changed");
                }
                catch (Exception e) { wrong.Add($"[{kernel}] {part.Name}: {e.Message.Split('\n')[0]}"); }
            }
        Assert.True(wrong.Count == 0, $"{wrong.Count}:\n      " + string.Join("\n      ", wrong));
    }

    /// <summary>
    /// A plate with 144 counterbored holes, one rim bevelled: working out its names (the tool of 432 faces held against
    /// the plate's) takes a small part of the time drilling it does.
    /// </summary>
    [Test]
    public static void ManyHolesAreNamedQuickly()
    {
        foreach (var (kernel, create) in Kernels.All().Where(k => k.Name != "mesh"))
        {
            using var s = new CadSession(create());
            Ok(s.Call("feature.box", A(("length", "260 mm"), ("width", "260 mm"), ("height", "10 mm"))), s);
            var k = Sketch(s, "XY", () => { for (int i = 0; i < 12; i++) for (int j = 0; j < 12; j++) Ok(s.Call("sketch.point", new { X = -110.0 + 20 * i, Y = -110.0 + 20 * j }), s); });
            var watch = System.Diagnostics.Stopwatch.StartNew();
            Ok(s.Call("feature.hole", A(("point_sketch", k), ("type", "Counterbore"), ("diameter", "6 mm"), ("extent", "ThroughAll"), ("flip", true))), s);
            double drilled = watch.Elapsed.TotalSeconds;
            var body = Body(s);
            body.Mesh(s.Kernel, s.Evaluator.Tessellation);
            watch.Restart();
            var names = TopoNames.Faces(body, s.Kernel, s.Evaluator.Tessellation);
            double named = watch.Elapsed.TotalSeconds;
            Console.WriteLine($"    [{kernel}] drilled in {drilled:0.00} s, named in {named:0.00} s");
            Assert.Equal(6 + 3 * 144, names.Distinct().Count(), $"[{kernel}] names");
            Assert.True(!names.Any(n => n.Contains(":other")), $"[{kernel}] every face named");
            Assert.True(named < 2 + drilled, $"[{kernel}] named in {named:0.00} s, drilled in {drilled:0.00} s");
        }
    }
}
