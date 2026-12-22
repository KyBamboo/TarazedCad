using TarazedCad.Core.Assemble;
using TarazedCad.Core.Data;
using TarazedCad.Core.Eval;
using TarazedCad.Core.Features;
using TarazedCad.Core.Session;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>
/// What a feature does to the bodies of components other than its own, and what moving a body does to its drawn mesh:
/// found with a maker's connector (three solids of one part, read from STEP into a component of their own) by the
/// author, 21 Dec 2026. A sketch drawn on the connector and extruded with Join took the connector's body and the
/// washer in it into one union (12 s on the desktop, and a minute in the browser before it failed); dragging a Move
/// tessellated the moved spline bodies again at every step.
/// </summary>
public static class OtherComponentsTests
{
    private static Dictionary<string, object?> A(params (string K, object? V)[] kv) => kv.ToDictionary(x => x.K, x => x.V);

    /// <summary>A plate 40 x 30 x 5 and a block 10 x 10 x 15 standing on it, both centred on the origin.</summary>
    private static void PlateAndBlock(CadSession s)
    {
        Kernels.Ok(s.Call("feature.box", A(("center_x", "0 mm"), ("center_y", "0 mm"), ("length", "40 mm"), ("width", "30 mm"), ("height", "5 mm"), ("name", "Plate"))), s);
        Kernels.Ok(s.Call("feature.box", A(("center_x", "0 mm"), ("center_y", "0 mm"), ("length", "10 mm"), ("width", "10 mm"), ("height", "15 mm"), ("operation", "NewBody"), ("name", "Block"))), s);
    }

    /// <summary>The plate and block made into a component of the design's own (not an inserted part).</summary>
    private static ComponentData Part(CadSession s)
    {
        PlateAndBlock(s);
        Kernels.Ok(s.Call("component.from_bodies", A(("name", "Connector"), ("bodies", new List<string> { "Plate", "Block" }))), s);
        return AssemblySolver.FindComponent(s.Doc, "Connector")!;
    }

    /// <summary>
    /// The plate and block written to STEP and inserted into a new design: an inserted part, as a maker's file is.
    /// Returns the keys of its two bodies (the reading may give each a component of its own).
    /// </summary>
    private static List<string> Inserted(CadSession s, string name)
    {
        PlateAndBlock(s);
        var path = Path.Combine(Path.GetTempPath(), $"tarazed-part-{name}-{Guid.NewGuid():N}.step");
        try
        {
            Kernels.Ok(s.Call("export.file", new { FilePath = path }), s);
            s.New();
            Kernels.Ok(s.Call("insert.file", new { FilePath = path }), s);
        }
        finally { File.Delete(path); }
        var bodies = s.State.Bodies.Where(b => b.Shape != null).Select(b => b.Key).ToList();
        Assert.Equal(2, bodies.Count, "the part's two bodies");
        return bodies;
    }

    private static List<EvalBody> Of(CadSession s, ComponentData c) => s.State.Bodies.Where(b => b.ComponentId == c.Id && b.Shape != null).ToList();
    private static double V(CadSession s, EvalBody b) => s.Kernel.MassProperties(b.Shape!).Volume;

    /// <summary>A rectangle 16 x 16 round the origin on XY, extruded 10 mm with the operation and bodies given.</summary>
    private static Feature Through(CadSession s, string op, List<string>? bodies = null, string? name = null)
    {
        Kernels.Ok(s.Call("sketch.create", A(("plane", "XY"))), s);
        Kernels.Ok(s.Call("sketch.rectangle", A(("x1", -8.0), ("y1", -8.0), ("x2", 8.0), ("y2", 8.0))), s);
        Kernels.Ok(s.Call("sketch.finish"), s);
        Kernels.Ok(s.Call("select.item", A(("kind", "Profile"), ("key", s.Doc.Features.Last().Id), ("index", 0))), s);
        var args = A(("distance", "10 mm"), ("operation", op), ("name", name ?? op));
        if (bodies != null) args["target_bodies"] = bodies;
        Kernels.Ok(s.Call("feature.extrude", args), s);
        return s.Doc.Features.Last();
    }

    /// <summary>
    /// An inserted part (the plate and block read back from STEP) is changed only when chosen under Bodies (the
    /// author's ruling, 21 Dec 2026): a profile drawn over it and extruded with Join makes a new body of the design's
    /// own, with Cut cuts nothing and says why; chosen, its body is cut.
    /// </summary>
    [Test]
    public static void AnInsertedPartIsChangedOnlyWhenChosen() => Kernels.ForEach((s, name) =>
    {
        var keys = Inserted(s, name);
        double tol = name == "mesh" ? 1e-3 : 1e-6;
        List<EvalBody> Part() => keys.Select(k => s.State.Body(k)!).ToList();
        var before = Part().ToDictionary(b => b.Key, b => V(s, b));

        var joined = Through(s, "Join");
        Assert.Equal(FeatureHealth.Ok, joined.Health, joined.HealthMessage);
        var own = s.State.Bodies.Where(b => !keys.Contains(b.Key) && b.Shape != null).ToList();
        Assert.Equal(1, own.Count, "the extrusion is a body of its own");
        Assert.Equal(s.Doc.Root.Id, own[0].ComponentId, "of the design's own component");
        Assert.RelNear(16 * 16 * 10, V(s, own[0]), tol, "the extrusion whole, not joined into the part");
        foreach (var b in Part()) Assert.RelNear(before[b.Key], V(s, b), 1e-9, "the part untouched by Join");
        Kernels.Ok(s.Call("timeline.delete_feature", A(("feature", joined.Id))), s);
        Kernels.Ok(s.Call("timeline.delete_feature", A(("feature", s.Doc.Features.OfType<SketchFeature>().Last().Id))), s);

        var cut = Through(s, "Cut");
        Assert.Equal(FeatureHealth.Warning, cut.Health, cut.HealthMessage);
        Assert.True(cut.HealthMessage!.StartsWith("Nothing to cut.") && cut.HealthMessage.Contains("The inserted part") && cut.HealthMessage.Contains("is cut only when chosen under Bodies"), cut.HealthMessage);
        foreach (var b in Part()) Assert.RelNear(before[b.Key], V(s, b), 1e-9, "the part untouched by Cut");

        // Chosen under Bodies, the block is cut: the tool takes its lower 10 mm, and 10 x 10 x 15 becomes 10 x 10 x 5.
        // (The block is the body that stands up to 15 mm, the plate the other.)
        var block = Part().Single(b => s.Kernel.Bounds(b.Shape!).Max.Z > 10);
        ((ExtrudeFeature)cut).TargetBodies = new List<string> { block.Key };
        s.Recompute();
        Assert.Equal(FeatureHealth.Ok, cut.Health, cut.HealthMessage);
        Assert.RelNear(before[block.Key] - 10 * 10 * 10, V(s, s.State.Body(block.Key)!), tol, "the chosen body is cut");
        var plate = Part().Single(b => b.Key != block.Key);
        Assert.RelNear(before[plate.Key], V(s, plate), 1e-9, "the plate, not chosen, untouched");
    });

    /// <summary>
    /// A component of the design's own (made from its bodies) is still cut by a tool passing through it, as a cut
    /// through an assembly is ("Cut still reached my own components when visible"); Join keeps to its own component,
    /// so there it makes a new body.
    /// </summary>
    [Test]
    public static void ACutStillReachesTheDesignsOwnComponents() => Kernels.ForEach((s, name) =>
    {
        var part = Part(s);
        double tol = name == "mesh" ? 1e-3 : 1e-6;
        var joined = Through(s, "Join");
        Assert.Equal(FeatureHealth.Ok, joined.Health, joined.HealthMessage);
        Assert.Equal(1, s.State.Bodies.Count(b => b.ComponentId == s.Doc.Root.Id && b.Shape != null), "Join: a body of the design's own");
        Assert.RelNear(6000 + 1500, Of(s, part).Sum(b => V(s, b)), 1e-9, "Join leaves the component's bodies alone");
        Kernels.Ok(s.Call("timeline.delete_feature", A(("feature", joined.Id))), s);
        Kernels.Ok(s.Call("timeline.delete_feature", A(("feature", s.Doc.Features.OfType<SketchFeature>().Last().Id))), s);

        var cut = Through(s, "Cut");
        Assert.Equal(FeatureHealth.Ok, cut.Health, cut.HealthMessage);
        // The plate loses 16 x 16 x 5, the block its lower 10 mm.
        Assert.RelNear(6000 - 16 * 16 * 5 + 500, Of(s, part).Sum(b => V(s, b)), tol, "both of the component's bodies are cut");
    });

    /// <summary>
    /// A body hidden when a Join or Cut is made is left alone by it ("If a body is non-visible join or cut bypasses
    /// the obj"), and stays so when it is shown again: what was hidden is taken as the feature goes into the timeline,
    /// so showing or hiding a body afterwards changes nothing that was made. A cut made while it is shown cuts it.
    /// </summary>
    [Test]
    public static void ABodyHiddenWhenACutIsMadeIsLeftAlone() => Kernels.ForEach((s, name) =>
    {
        PlateAndBlock(s);
        double tol = name == "mesh" ? 1e-3 : 1e-6;
        var plate = s.State.Bodies.Single(b => b.Shape != null && Math.Abs(V(s, b) - 6000) < 1).Key;
        var block = s.State.Bodies.Single(b => b.Shape != null && Math.Abs(V(s, b) - 1500) < 1).Key;
        Kernels.Ok(s.Call("body.visibility", A(("bodies", new List<string> { block }), ("toggle", false), ("visible", false))), s);

        var cut = Through(s, "Cut", name: "Cut while hidden");
        Assert.Equal(FeatureHealth.Ok, cut.Health, cut.HealthMessage);
        Assert.RelNear(6000 - 16 * 16 * 5, V(s, s.State.Body(plate)!), tol, "the shown plate is cut");
        Assert.RelNear(1500, V(s, s.State.Body(block)!), 1e-9, "the hidden block is left alone");

        Kernels.Ok(s.Call("body.visibility", A(("bodies", new List<string> { block }), ("toggle", false), ("visible", true))), s);
        s.Recompute();
        Assert.RelNear(1500, V(s, s.State.Body(block)!), 1e-9, "shown again, the block is still as that cut left it");

        var later = Through(s, "Cut", name: "Cut while shown");
        Assert.Equal(FeatureHealth.Ok, later.Health, later.HealthMessage);
        Assert.RelNear(500, V(s, s.State.Body(block)!), tol, "a cut made while it is shown cuts it");
    });

    /// <summary>
    /// Extrude starts as Join only when its own component has a solid to join to: with the only solids in another
    /// component (an imported part), a profile starts as a new body.
    /// </summary>
    [Test]
    public static void ExtrudeStartsAsANewBodyBesideAnotherComponentsSolids() => Kernels.ForEach((s, _) =>
    {
        Part(s);
        Kernels.Ok(s.Call("sketch.create", A(("plane", "XY"))), s);
        Kernels.Ok(s.Call("sketch.rectangle", A(("x1", 30.0), ("y1", 0.0), ("x2", 40.0), ("y2", 10.0))), s);
        Kernels.Ok(s.Call("sketch.finish"), s);
        var sk = s.Doc.Features.Last().Id;
        Kernels.Ok(s.Call("select.item", A(("kind", "Profile"), ("key", sk), ("index", 0))), s);
        var f = new ExtrudeFeature();
        f.InitFromSelection(s.Selection, s.State, s.Doc);
        Assert.Equal(FeatureOperation.NewBody, f.Operation, "no solid of the design's own: a new body");

        // With a solid of its own, Join as before.
        Kernels.Ok(s.Call("feature.box", A(("center_x", "60 mm"), ("center_y", "0 mm"), ("length", "5 mm"), ("width", "5 mm"), ("height", "5 mm"), ("operation", "NewBody"))), s);
        Kernels.Ok(s.Call("select.item", A(("kind", "Profile"), ("key", sk), ("index", 0))), s);
        var g = new ExtrudeFeature();
        g.InitFromSelection(s.Selection, s.State, s.Doc);
        Assert.Equal(FeatureOperation.Join, g.Operation, "a solid of the design's own: Join");
    });

    /// <summary>
    /// A rigid move carries the body's drawn mesh along instead of tessellating the moved shape again: the moved mesh
    /// is the old one moved (same triangles, each corner moved by the move), its faces and edges kept, and it answers
    /// the moved shape's faces as a fresh tessellation does. A mirror is no rigid move: there the mesh is made again.
    /// </summary>
    [Test]
    public static void ARigidMoveCarriesTheDrawnMeshAlong() => Kernels.ForEach((s, _) =>
    {
        Kernels.Ok(s.Call("feature.cylinder", A(("diameter", "20 mm"), ("height", "15 mm"), ("name", "Drum"))), s);
        var body = s.State.Bodies.Single(b => b.Shape != null);
        var mesh = body.Mesh(s.Kernel, s.Evaluator.Tessellation);

        var m = Mat4d.Translate(12, -3, 4) * Mat4d.Rotate(Vec3d.UnitZ, 0.7);
        var moved = body.WithShape(s.Kernel.Transform(body.Shape!, m), m);
        var carried = moved.CachedMesh;
        Assert.True(carried != null, "the moved body has its mesh without tessellating");
        Assert.Equal(mesh.Indices.Count, carried!.Indices.Count, "the same triangles");
        Assert.Equal(mesh.Faces.Count, carried.Faces.Count, "the same faces");
        Assert.Equal(mesh.Edges.Count, carried.Edges.Count, "the same edges");
        for (int i = 0; i < mesh.Positions.Count; i += 17)
            Assert.Near(0, (m.TransformPoint(mesh.Positions[i]) - carried.Positions[i]).Length, 1e-9, "each corner moved by the move");
        var fresh = s.Kernel.Tessellate(moved.Shape!, s.Evaluator.Tessellation);
        Assert.Equal(fresh.Faces.Count, carried.Faces.Count, "as many faces as a fresh tessellation of the moved shape");
        Assert.True(carried.Bounds().Contains(fresh.Bounds().Center) && Math.Abs(carried.Bounds().Diagonal - fresh.Bounds().Diagonal) < 0.05,
            "where a fresh tessellation of the moved shape is");

        var mirror = Mat4d.Scale(new Vec3d(-1, 1, 1));
        var mirrored = body.WithShape(s.Kernel.Transform(body.Shape!, mirror), mirror);
        Assert.True(mirrored.CachedMesh == null, "a mirror is tessellated again");
    });
}
