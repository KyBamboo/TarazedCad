using System.IO.Compression;
using TarazedCad.Core.Data;
using TarazedCad.Core.Features;
using TarazedCad.Core.Ops;
using TarazedCad.Core.RenderBridge;
using TarazedCad.Core.Session;
using TarazedCad.Geometry;
using TarazedCad.Imaging;
using TarazedCad.Kernel;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>
/// Appearance on single faces: a material or a colour for selected faces, the rule that finds a painted face again
/// after the body changes, the helpers that select many faces at once, and where the paint goes (the 3D view's draw
/// list, the tracer's scene, STEP and 3MF).
/// </summary>
public static class FaceAppearanceTests
{
    private static readonly ColorRgba Orange = ColorRgba.FromHex("FAA84D"), Blue = ColorRgba.FromHex("9EBDE6");

    private static Dictionary<string, object?> D(params (string, object?)[] a) => a.ToDictionary(x => x.Item1, x => x.Item2);

    private static EvalBodyAndMesh Body(CadSession s, int index = 0)
    {
        var b = s.State.Bodies[index];
        return new EvalBodyAndMesh(b, b.Mesh(s.Kernel, s.Evaluator.Tessellation));
    }
    private sealed record EvalBodyAndMesh(TarazedCad.Core.Eval.EvalBody B, ShapeMesh Mesh);

    private static FaceAppearance.Painted? Painted(CadSession s, int index = 0)
    {
        var (b, mesh) = Body(s, index);
        return FaceAppearance.For(s.Doc, b, mesh);
    }

    /// <summary>A 40 × 30 × 20 block, its base centred on the origin: x −20..20, y −15..15, z 0..20.</summary>
    private static void Block(CadSession s) => Kernels.Ok(s.Call("feature.box", D(("length", "40 mm"), ("width", "30 mm"), ("height", "20 mm"))), s);

    private static void SelectFace(CadSession s, string normal, string? near = null, bool extend = false)
    {
        var args = D(("body", s.State.Bodies[0].Key), ("normal", normal), ("extend", extend));
        if (near != null) args["near"] = near;
        Kernels.Ok(s.Call("select.faces", args), s);
    }

    private static bool Near(ColorRgba a, ColorRgba b) => Math.Abs(a.R - b.R) < 2e-3 && Math.Abs(a.G - b.G) < 2e-3 && Math.Abs(a.B - b.B) < 2e-3;

    [Test]
    public static void AFaceTakesAColourOrAMaterialAndOnlyThatFace() => Kernels.ForEach((s, name) =>
    {
        Block(s);
        Assert.True(Painted(s) == null, "nothing painted to begin with");
        SelectFace(s, "+Z");
        int top = s.Selection.Items.Single().Index;
        Kernels.Ok(s.Call("body.face_appearance", D(("color", "#FAA84D"))), s);
        var p = Painted(s)!;
        Assert.Equal(1, p.Groups.Count); Assert.Equal(0, p.Lost);
        Assert.True(p.Groups[0].Faces.SequenceEqual(new[] { top }), "the top face, and only it");
        Assert.True(p.Groups[0].User && p.Groups[0].Label == "#FAA84D" && Near(p.Groups[0].Material.BaseColor, Orange), $"painted {p.Groups[0].Label}");
        Assert.True(p.Groups[0].Material.Metallic == 0, "a plain colour is paint, not metal");
        // The body itself keeps its own look.
        Assert.Equal("Default", RenderService.MaterialFor(s.Doc, s.State.Bodies[0]).Name);
        // What the 3D view draws again with the paint: exactly that face. As a mesh of its own (the tracer's way) it is
        // exactly the face's triangles, and the rest of the body is the others.
        var (b, mesh) = Body(s);
        Assert.True(p.DrawList.Count == 1 && p.DrawList[0].Faces.SequenceEqual(new[] { top }), "the 3D view's list");
        int own = mesh.TriangleFace.Count(f => f == top);
        var set = new HashSet<int> { top };
        Assert.Equal(own, FaceAppearance.Part(mesh, set, keep: true).TriangleCount);
        Assert.Equal(mesh.TriangleCount - own, FaceAppearance.Part(mesh, set, keep: false).TriangleCount);

        // Painted again with a material: the new paint replaces the old one, it is not kept underneath.
        Kernels.Ok(s.Call("body.face_appearance", D(("faces", new List<string> { $"{b.Key}:{top}" }), ("material", "Paint - Gloss Red"))), s);
        p = Painted(s)!;
        Assert.Equal(1, s.Doc.Bodies[b.Key].FacePaint!.Count);
        Assert.True(p.Groups.Single().Label == "Paint - Gloss Red" && p.Groups[0].Material.ClearCoat > 0.5f, "the library's material as it is");
        // A material tinted by a colour.
        Kernels.Ok(s.Call("body.face_appearance", D(("faces", new List<string> { $"Body1:{top}" }), ("material", "Paint - Gloss Red"), ("color", "#9EBDE6"))), s);
        p = Painted(s)!;
        Assert.True(Near(p.Groups.Single().Material.BaseColor, Blue) && p.Groups[0].Material.ClearCoat > 0.5f, "tinted");

        // Undo goes back one paint at a time; all the way back there is none.
        Kernels.Ok(s.Call("ed.undo"), s);
        Assert.Equal("Paint - Gloss Red", Painted(s)!.Groups.Single().Label);
        Kernels.Ok(s.Call("ed.undo"), s); Kernels.Ok(s.Call("ed.undo"), s);
        Assert.True(Painted(s) == null, "undone");
        Kernels.Ok(s.Call("ed.redo"), s);
        Assert.Equal("#FAA84D", Painted(s)!.Groups.Single().Label);

        // Said plainly when there is nothing to paint or the paint is not one.
        s.Selection.Clear();
        Assert.True(s.Call("body.face_appearance", D(("color", "#FAA84D"))) != OpStatus.Finished, "no faces");
        Assert.True(s.Call("body.face_appearance", D(("faces", new List<string> { "Body1:0" }), ("color", "orange"))) != OpStatus.Finished, "not a colour");
        Assert.True(s.Call("body.face_appearance", D(("faces", new List<string> { "Body1:0" }), ("material", "Unobtainium"))) != OpStatus.Finished, "not a material");
        Assert.True(s.Call("body.face_appearance", D(("faces", new List<string> { "Body1:99" }), ("color", "#FAA84D"))) != OpStatus.Finished, "no such face");
        Assert.True(s.Call("body.face_appearance", D(("faces", new List<string> { "Body1:0" }))) != OpStatus.Finished, "neither material nor colour");
    });

    [Test]
    public static void PaintStaysThroughLaterFeaturesByTheRule() => Kernels.ForEach((s, name) =>
    {
        Block(s);
        SelectFace(s, "+Z");
        Kernels.Ok(s.Call("body.face_appearance", D(("color", "#FAA84D"))), s);
        s.Selection.Clear();
        bool Top(ShapeMesh m, int f) => m.Faces[f].Kind == SurfaceKind.Plane && m.FaceNormal(f).Z > 0.999 && Math.Abs(m.FaceCentroid(f).Z - 20) < 1e-6;

        // A hole elsewhere (through the front and back, under the top): the top is still the one painted face.
        Kernels.Ok(s.Call("feature.cylinder", D(("diameter", "6 mm"), ("height", "60 mm"), ("axis", "Y"), ("y", "-30 mm"), ("z", "8 mm"), ("operation", "Cut"))), s);
        var p = Painted(s)!; var mesh = Body(s).Mesh;
        Assert.True(p.Groups.Single().Faces.Length == 1 && Top(mesh, p.Groups[0].Faces[0]), "after a hole elsewhere");

        // A hole through the painted face itself: the same face, with a hole in it, keeps the paint; the hole's wall has none.
        Kernels.Ok(s.Call("feature.cylinder", D(("diameter", "5 mm"), ("height", "8 mm"), ("x", "10 mm"), ("z", "14 mm"), ("operation", "Cut"))), s);
        p = Painted(s)!; mesh = Body(s).Mesh;
        Assert.True(p.Groups.Single().Faces.Length == 1 && Top(mesh, p.Groups[0].Faces[0]), "after a hole in it");
        Assert.True(Enumerable.Range(0, mesh.Faces.Count).Where(f => mesh.Faces[f].Kind == SurfaceKind.Cylinder).All(f => !p.FaceGroup.ContainsKey(f)), "the hole's wall is not painted");

        // A slot right across it leaves the face in two parts: both are painted.
        Kernels.Ok(s.Call("feature.box", D(("length", "4 mm"), ("width", "40 mm"), ("height", "5 mm"), ("x", "-8 mm"), ("z", "17 mm"), ("operation", "Cut"))), s);
        p = Painted(s)!; mesh = Body(s).Mesh;
        // (the mesh kernel calls the two parts one face: its faces are whatever lies in one plane)
        Assert.True(p.Groups.Single().Faces.Length == (name == "mesh" ? 1 : 2) && p.Groups[0].Faces.All(f => Top(mesh, f)), $"both parts of the cut face: {p.Groups.Single().Faces.Length}");
        Assert.Equal(0, p.Lost);
        // The slot's own floor, a flat face looking up but lower down, is another face on another plane: not painted.
        Assert.True(Enumerable.Range(0, mesh.Faces.Count).Any(f => mesh.Faces[f].Kind == SurfaceKind.Plane && mesh.FaceNormal(f).Z > 0.999 && Math.Abs(mesh.FaceCentroid(f).Z - 17) < 1e-6 && !p.FaceGroup.ContainsKey(f)), "the slot's floor");

        // Saved and opened: the same faces.
        var faces = p.Groups[0].Faces.ToArray();
        var path = Path.Combine(Path.GetTempPath(), $"face_paint_{Guid.NewGuid():N}.apx");
        s.Save(path);
        try { s.Open(path); } finally { File.Delete(path); }
        p = Painted(s)!;
        Assert.True(p.Groups.Single().Faces.SequenceEqual(faces) && p.Groups[0].Label == "#FAA84D", "after save and open");

        // The body made longer and taller (an earlier feature changed): the top is another plane now, and is found by
        // its place in the body's box.
        var box = s.Doc.Features.OfType<BoxFeature>().First();
        Kernels.Ok(s.Call("timeline.set_property", D(("feature", box.Id), ("property", "length"), ("value", "50 mm"))), s);
        p = Painted(s)!; mesh = Body(s).Mesh;
        Assert.True(p.Groups.Single().Faces.Length >= 1 && p.Groups[0].Faces.All(f => Top(mesh, f)), "after the body was made longer");
    });

    [Test]
    public static void PaintWhoseFaceIsGoneIsNotShownButKeptAndCanBeTakenOff() => Kernels.ForEach((s, name) =>
    {
        Block(s);
        Kernels.Ok(s.Call("feature.cylinder", D(("diameter", "6 mm"), ("height", "30 mm"), ("z", "-5 mm"), ("operation", "Cut"))), s);
        var hole = s.Doc.Features.Last();
        SelectFace(s, "cylinder", "3, 0, 10");
        int wall = s.Selection.Items.Single().Index;
        Kernels.Ok(s.Call("body.face_appearance", D(("material", "Brass - Polished"))), s);
        SelectFace(s, "+Z");
        Kernels.Ok(s.Call("body.face_appearance", D(("color", "#FAA84D"))), s);
        s.Selection.Clear();
        var p = Painted(s)!;
        Assert.Equal(2, p.Groups.Count);
        Assert.True(p.Groups.Any(g => g.Label == "Brass - Polished" && g.Faces.SequenceEqual(new[] { wall })), "the hole's wall in gold");

        // The hole taken away (suppressed): its wall is gone. The gold is not shown, and no other face takes it.
        Kernels.Ok(s.Call("timeline.suppress", D(("feature", hole.Id), ("suppress", true))), s);
        p = Painted(s)!;
        Assert.True(p.Groups.Count == 1 && p.Groups[0].Label == "#FAA84D" && p.Lost == 1, $"gold lost, orange stays: {p.Groups.Count} groups, {p.Lost} lost");
        Assert.Equal(2, s.Doc.Bodies[s.State.Bodies[0].Key].FacePaint!.Count);
        // Back again: the gold is back on the wall.
        Kernels.Ok(s.Call("timeline.suppress", D(("feature", hole.Id), ("suppress", false))), s);
        p = Painted(s)!;
        Assert.True(p.Groups.Count == 2 && p.Lost == 0, "the paint comes back with its face");

        // Taking paint off: by face, by its name, what is not found, and all of a body's.
        Kernels.Ok(s.Call("timeline.suppress", D(("feature", hole.Id), ("suppress", true))), s);
        string key = s.State.Bodies[0].Key;
        Kernels.Ok(s.Call("body.clear_face_appearance", D(("bodies", new List<string> { key }), ("paint", "not found"))), s);
        Assert.True(s.Doc.Bodies[key].FacePaint!.Count == 1 && Painted(s)!.Lost == 0, "the lost paint taken off");
        Kernels.Ok(s.Call("ed.undo"), s);
        Kernels.Ok(s.Call("timeline.suppress", D(("feature", hole.Id), ("suppress", false))), s);
        Kernels.Ok(s.Call("body.clear_face_appearance", D(("bodies", new List<string> { key }), ("paint", "Brass - Polished"))), s);
        Assert.True(Painted(s)!.Groups.Single().Label == "#FAA84D", "the gold taken off by name");
        SelectFace(s, "+Z");
        Kernels.Ok(s.Call("body.clear_face_appearance"), s);
        Assert.True(Painted(s) == null && s.Doc.Bodies[key].FacePaint == null, "the selected face's paint taken off");
        Assert.True(s.Call("body.clear_face_appearance") != OpStatus.Finished, "nothing left to take off is said");
        Kernels.Ok(s.Call("ed.undo"), s); Kernels.Ok(s.Call("ed.undo"), s);
        Assert.Equal(2, Painted(s)!.Groups.Count);
        s.Selection.Clear();
        Kernels.Ok(s.Call("body.clear_face_appearance", D(("bodies", new List<string> { "Body1" }))), s);
        Assert.True(Painted(s) == null, "all of the body's face paint taken off");
    });

    [Test]
    public static void AWholeBodyTakesAPlainColourAndAMaterialTakesItOffAgain() => Kernels.ForEach((s, name) =>
    {
        Block(s);
        var b = s.State.Bodies[0];
        Kernels.Ok(s.Call("body.color", D(("bodies", new List<string> { b.Key }), ("color", "#9EBDE6"))), s);
        var m = RenderService.MaterialFor(s.Doc, b);
        Assert.True(Near(m.BaseColor, Blue) && m.Metallic == 0 && m.Category == "Colour", $"satin paint of the colour: {m.Name}");
        Assert.True(Near(ExportOp.AppearanceColor(s.Doc, b)!.Value, Blue), "exports take it");
        Kernels.Ok(s.Call("body.appearance", D(("bodies", new List<string> { b.Key }), ("material", "Brass - Polished"))), s);
        Assert.Equal("Brass - Polished", RenderService.MaterialFor(s.Doc, b).Name);
        Assert.True(s.Doc.Bodies[b.Key].Color == null, "the colour went with the material");
        Assert.True(s.Call("body.color", D(("bodies", new List<string> { b.Key }), ("color", "sky"))) != OpStatus.Finished, "not a colour");
        // A swatch's name is the same as its hex, whichever case it is written in.
        Kernels.Ok(s.Call("body.color", D(("bodies", new List<string> { b.Key }), ("color", "sheet blue"))), s);
        Assert.True(Near(RenderService.MaterialFor(s.Doc, b).BaseColor, Blue), "Sheet Blue by name");
        Assert.True(FaceArgs.NotAColour("sky").Contains("#RRGGBB") && FaceArgs.NotAColour("sky").Contains("Sheet Orange"), "the refusal says how a colour is written");
    });

    [Test]
    public static void ASmoothRunAndFacesAlikeAreSelectedAtOnce()
    {
        using var s = new CadSession(KernelFactory.Create(KernelChoice.TarazedOnly, out _));
        // A block with a bent passage cut through it: straights and bends, joined smoothly.
        Kernels.Ok(s.Call("feature.box", D(("length", "150 mm"), ("width", "70 mm"), ("height", "70 mm"))), s);
        Kernels.Ok(s.Call("feature.route_pipe", D(("points", "-80 -15 20\n-30 -15 20\n-30 -15 50\n-30 15 50\n30 15 50\n30 15 20\n80 15 20"), ("operation", "Cut"), ("section", "Round"),
            ("size", "12 mm"), ("keep_girth", true), ("bend_radius", "12 mm"))), s);
        Assert.True(s.Doc.Features.All(f => f.Health == FeatureHealth.Ok), s.Doc.Features.Last().HealthMessage ?? "");
        var mesh = Body(s).Mesh;
        var passage = Enumerable.Range(0, mesh.Faces.Count).Where(f => mesh.Faces[f].Kind != SurfaceKind.Plane).ToList();
        Assert.True(passage.Count >= 11, $"six straights and five bends at least: {passage.Count}");
        SelectFace(s, "cylinder", "-50, -15, 20");
        Kernels.Ok(s.Call("select.smooth_faces"), s);
        var run = s.Selection.OfKind(SelKind.Face).Select(i => i.Index).OrderBy(i => i).ToList();
        Assert.True(run.SequenceEqual(passage), $"the whole passage and nothing else: {run.Count} of {passage.Count}");
        // Painted in one go, and found again as one group.
        Kernels.Ok(s.Call("body.face_appearance", D(("color", "#FAA84D"))), s);
        Assert.True(Painted(s)!.Groups.Single().Faces.SequenceEqual(passage), "the passage painted");
        // From a flat face nothing joins on smoothly: only itself.
        SelectFace(s, "+Z");
        Kernels.Ok(s.Call("select.smooth_faces"), s);
        Assert.Equal(1, s.Selection.OfKind(SelKind.Face).Count());

        // A dodecahedron with its points rounded inward: twenty hollows alike, twelve flats alike.
        s.New();
        Kernels.Ok(s.Call("feature.polyhedron", D(("faces", 12), ("points", "RoundedIn"), ("point_size", "3 mm"))), s);
        mesh = Body(s).Mesh;
        var hollows = Enumerable.Range(0, mesh.Faces.Count).Where(f => mesh.Faces[f].Kind == SurfaceKind.Sphere).ToList();
        Assert.Equal(20, hollows.Count);
        Kernels.Ok(s.Call("select.similar_faces", D(("faces", new List<string> { $"Body1:{hollows[7]}" }))), s);
        Assert.True(s.Selection.OfKind(SelKind.Face).Select(i => i.Index).OrderBy(i => i).SequenceEqual(hollows), "all twenty hollows");
        s.Selection.Clear();
        int flat = Enumerable.Range(0, mesh.Faces.Count).First(f => mesh.Faces[f].Kind == SurfaceKind.Plane);
        Kernels.Ok(s.Call("select.similar_faces", D(("faces", new List<string> { $"Body1:{flat}" }))), s);
        Assert.Equal(12, s.Selection.OfKind(SelKind.Face).Count());
        Assert.True(s.Call("select.similar_faces", D(("faces", new List<string> { "Body1:nine" }))) != OpStatus.Finished, "not a face");
    }

    /// <summary>A pipe's side as two half faces on one cylinder (radius 9 about Z, 40 long), in <paramref name="n"/> flat strips a half.</summary>
    private static ShapeMesh TwoHalves(int n)
    {
        var m = new ShapeMesh();
        for (int half = 0; half < 2; half++)
        {
            m.Faces.Add(new MeshFace { Kind = SurfaceKind.Cylinder, Origin = Vec3d.Zero, Direction = new Vec3d(0, 0, 1), Radius = 9 });
            for (int i = 0; i < n; i++)
            {
                double a0 = Math.PI * (half + i / (double)n), a1 = Math.PI * (half + (i + 1) / (double)n);
                Vec3d P(double a, double z) => new(9 * Math.Cos(a), 9 * Math.Sin(a), z);
                Vec3d N(double a) => new(Math.Cos(a), Math.Sin(a), 0);
                int v0 = m.AddVertex(P(a0, 0), N(a0)), v1 = m.AddVertex(P(a1, 0), N(a1)), v2 = m.AddVertex(P(a1, 40), N(a1)), v3 = m.AddVertex(P(a0, 40), N(a0));
                m.AddTriangle(v0, v1, v2, half); m.AddTriangle(v0, v2, v3, half);
            }
        }
        return m;
    }

    [Test]
    public static void ThePaintIsFoundOnAnyTessellationAndDoesNotRunIntoTheNextFace()
    {
        // The rule itself, on a pipe's side made of two half faces of one cylinder: paint taken from one
        // tessellation is found on a finer and on a much coarser one, and on the painted half only.
        foreach (var (from, to) in new[] { (12, 12), (12, 96), (96, 12), (5, 64), (64, 5), (3, 40) })
            foreach (int half in new[] { 0, 1 })
            {
                var paint = FaceAppearance.Make(TwoHalves(from), half, null, Orange);
                Assert.True(paint.Points.All(q => Math.Abs(Math.Sqrt(q.X * q.X + q.Y * q.Y) - 9) < 1e-9), "the remembered points are on the cylinder itself");
                var found = FaceAppearance.FacesOf(TwoHalves(to), paint);
                Assert.True(found.SequenceEqual(new[] { half }), $"taken from {from} strips, looked for on {to}: half {half} found as [{string.Join(",", found)}]");
            }

        // On a real body: a block with a tube standing on it, the tube's five faces (three straights, two bends)
        // painted on the tessellation the view uses. The tracer's finer tessellation and a coarse one find the same five.
        using var s = new CadSession(KernelFactory.Create(KernelChoice.TarazedOnly, out _));
        Kernels.Ok(s.Call("feature.box", D(("length", "150 mm"), ("width", "70 mm"), ("height", "30 mm"))), s);
        Kernels.Ok(s.Call("feature.route_pipe", D(("points", "-45 0 15\n-45 0 80\n45 0 80\n45 0 15"), ("operation", "Join"), ("section", "Round"),
            ("size", "18 mm"), ("keep_girth", true), ("bend_radius", "22 mm"), ("hollow", true), ("wall", "2.5 mm"))), s);
        Assert.True(s.Doc.Features.All(f => f.Health == FeatureHealth.Ok), s.Doc.Features.Last().HealthMessage ?? "");
        SelectFace(s, "cylinder", "-45, 9, 55");
        Kernels.Ok(s.Call("select.smooth_faces"), s);
        Kernels.Ok(s.Call("body.face_appearance", D(("color", "Sheet Orange"))), s);
        var tube = Painted(s)!.FaceGroup.Keys.OrderBy(i => i).ToList();
        Assert.Equal(5, tube.Count);
        var body = s.State.Bodies[0];
        foreach (var (label, options) in new[] { ("fine", TarazedCad.Kernel.TessellationOptions.Fine), ("coarse", TarazedCad.Kernel.TessellationOptions.Coarse) })
        {
            var mesh = s.Kernel.Tessellate(body.Shape!, options);
            var there = FaceAppearance.For(s.Doc, body, mesh)!;
            Assert.True(there.Lost == 0 && there.FaceGroup.Keys.OrderBy(i => i).SequenceEqual(tube), $"{label}: the same five faces, found [{string.Join(",", there.FaceGroup.Keys.OrderBy(i => i))}] for [{string.Join(",", tube)}]");
        }
    }

    [Test]
    public static void ThePolyhedronPaintsTheFacesItsPointsMake()
    {
        using var s = new CadSession(KernelFactory.Create(KernelChoice.TarazedOnly, out _));
        Kernels.Ok(s.Call("feature.polyhedron", D(("faces", 12), ("points", "RoundedIn"), ("point_size", "3 mm"), ("points_appearance", "Sheet Orange"))), s);
        var f = s.Doc.Features.OfType<PolyhedronFeature>().Single();
        Assert.Equal(FeatureHealth.Ok, f.Health, f.HealthMessage ?? "");
        var (b, mesh) = Body(s);
        var p = Painted(s)!;
        Assert.True(p.Groups.Single().Faces.Length == 20 && p.Groups[0].Faces.All(i => mesh.Faces[i].Kind == SurfaceKind.Sphere), "the twenty hollows");
        Assert.True(!p.Groups[0].User && Near(p.Groups[0].Material.BaseColor, Orange), "the feature's paint, in the sheets' orange");
        Assert.True(s.Doc.Bodies.GetValueOrDefault(b.Key)?.FacePaint == null, "nothing of it is the user's");
        // The user's paint goes over the feature's; taken off again, the feature's shows.
        int one = p.Groups[0].Faces[3];
        Kernels.Ok(s.Call("body.face_appearance", D(("faces", new List<string> { $"Body1:{one}" }), ("material", "Brass - Polished"))), s);
        p = Painted(s)!;
        Assert.True(p.Groups.Count == 2 && p.Groups.Single(g => g.User).Faces.SequenceEqual(new[] { one }) && p.Groups.Single(g => !g.User).Faces.Length == 19, "the user's over it");
        Kernels.Ok(s.Call("body.clear_face_appearance", D(("faces", new List<string> { $"Body1:{one}" }))), s);
        Assert.Equal(20, Painted(s)!.Groups.Single().Faces.Length);
        // It goes with the body when the body is moved and when it is made another size.
        Kernels.Ok(s.Call("timeline.set_property", D(("feature", f.Id), ("property", "size"), ("value", "44 mm"))), s);
        Assert.Equal(20, Painted(s)!.Groups.Single().Faces.Length);
        Kernels.Ok(s.Call("timeline.set_property", D(("feature", f.Id), ("property", "x"), ("value", "80 mm"))), s);
        Assert.Equal(20, Painted(s)!.Groups.Single().Faces.Length);
        // Flat points and dents in triangles: the cuts and the triangles, not the twelve flats.
        Kernels.Ok(s.Call("timeline.set_property", D(("feature", f.Id), ("property", "point_size"), ("value", "1 mm"))), s);
        Kernels.Ok(s.Call("timeline.set_property", D(("feature", f.Id), ("property", "points"), ("value", "FlatIn"))), s);
        Assert.Equal(FeatureHealth.Ok, f.Health, f.HealthMessage ?? "");
        (b, mesh) = Body(s);
        Assert.True(Painted(s)!.Groups.Single().Faces.Length == mesh.Faces.Count - 12, $"sixty triangles: {Painted(s)!.Groups.Single().Faces.Length}");
        // A material by name; None; and a name that is neither is said on the feature.
        Kernels.Ok(s.Call("timeline.set_property", D(("feature", f.Id), ("property", "points_appearance"), ("value", "Brass - Polished"))), s);
        Assert.Equal("Brass - Polished", Painted(s)!.Groups.Single().Label);
        Kernels.Ok(s.Call("timeline.set_property", D(("feature", f.Id), ("property", "points_appearance"), ("value", "None"))), s);
        Assert.True(Painted(s) == null, "None");
        s.Call("timeline.set_property", D(("feature", f.Id), ("property", "points_appearance"), ("value", "Plaid")));
        Assert.True(f.Health == FeatureHealth.Error && (f.HealthMessage ?? "").Contains("neither a colour"), f.HealthMessage ?? "");
        Assert.True(f.ChoicesFor(nameof(PolyhedronFeature.PointsAppearance))!.Take(3).SequenceEqual(new[] { "None", "Sheet Blue", "Sheet Orange" }), "the list starts with None and the sheets' colours");
    }

    [Test]
    public static void TheTracerDrawsAPaintedBodyAsOneMeshPerPaint() => Kernels.ForEach((s, name) =>
    {
        Block(s);
        var key = s.State.Bodies[0].Key;
        Kernels.Ok(s.Call("body.color", D(("bodies", new List<string> { key }), ("color", "#2F6FD0"))), s);
        var cam = RenderService.FrameAll(s, new Vec3d(-0.2, -0.3, -1), 0.6, 1.5);
        var whole = RenderService.BuildScene(s, cam);
        Assert.True(whole.Instances.Count(i => i.Tag != null) == 1 && whole.Instances.Single(i => i.Tag != null).Part == null, "one mesh for an unpainted body");
        int all = whole.Instances.Single(i => i.Tag != null).Mesh.TriangleCount;
        SelectFace(s, "+Z");
        Kernels.Ok(s.Call("body.face_appearance", D(("color", "#D8342B"))), s);
        s.Selection.Clear();
        var scene = RenderService.BuildScene(s, cam);
        var parts = scene.Instances.Where(i => i.Tag != null).ToList();
        Assert.Equal(2, parts.Count);
        Assert.Equal(all, parts.Sum(i => i.Mesh.TriangleCount));
        var top = parts.Single(i => i.Part is FaceAppearance.BodyPart { Keep: true });
        Assert.True(top.Material.Name == "#D8342B" && top.Name.EndsWith("(#D8342B)") && top.Mesh.Positions.All(p => Math.Abs(p.Z - 20) < 1e-6), "the top face on its own, in its paint");
        // A plain colour is given to the tracer turned down (its lights would wash it out); a library material as it is.
        var red = TarazedCad.Imaging.ColorRgba.FromHex("D8342B");
        Assert.True(Math.Abs(top.Material.BaseColor.R - red.R * FaceAppearance.TracedColourGain) < 1e-6 && top.Material.Category == "Colour", "the plain colour at the tracer's strength");
        var brass = TarazedCad.Rendering.MaterialLibrary.All.Single(m => m.Name == "Brass - Polished");
        Assert.True(ReferenceEquals(FaceAppearance.Traced(brass), brass), "a library material is not touched");
        // Traced looking straight down at the block: the middle of the picture is the painted top, red not blue.
        using var tracer = new TarazedCad.Rendering.PathTracer(scene, new TarazedCad.Rendering.RenderSettings { Width = 48, Height = 36, SamplesPerPixel = 8, Denoise = false });
        var img = tracer.Render(CancellationToken.None);
        int at = 4 * (18 * 48 + 24);
        float r = img.Pixels[at], g = img.Pixels[at + 1], bl = img.Pixels[at + 2];
        Assert.True(r > 2 * bl && r > 2 * g, $"the painted face is red in the trace: {r:F3} {g:F3} {bl:F3}");
        using var before = new TarazedCad.Rendering.PathTracer(whole, new TarazedCad.Rendering.RenderSettings { Width = 48, Height = 36, SamplesPerPixel = 8, Denoise = false });
        var was = before.Render(CancellationToken.None);
        Assert.True(was.Pixels[at + 2] > 1.5f * was.Pixels[at], $"and was blue before: {was.Pixels[at]:F3} {was.Pixels[at + 2]:F3}");
    });

    [Test]
    public static void StepAnd3mfCarryThePaint() => Kernels.ForEach((s, name) =>
    {
        if (name == "mesh") return; // STEP needs exact bodies
        Block(s);
        SelectFace(s, "+Z");
        int top = s.Selection.Items.Single().Index;
        Kernels.Ok(s.Call("body.face_appearance", D(("color", "#FAA84D"))), s);
        s.Selection.Clear();
        var step = Path.Combine(Path.GetTempPath(), $"face_paint_{name}_{Guid.NewGuid():N}.step");
        var mf = Path.ChangeExtension(step, ".3mf");
        try
        {
            Kernels.Ok(s.Call("export.file", new { FilePath = step }), s);
            Kernels.Ok(s.Call("export.file", new { FilePath = mf }), s);
            // 3MF: a base material for the colour, and the top face's triangles (two for a rectangle) name it.
            using (var zip = ZipFile.OpenRead(mf))
            {
                using var r = new StreamReader(zip.Entries.Single(e => e.FullName.EndsWith(".model")).Open());
                var xml = r.ReadToEnd();
                Assert.True(xml.Contains("displaycolor=\"#FAA84D\""), "the colour is a base material");
                int painted = System.Text.RegularExpressions.Regex.Matches(xml, "<triangle [^>]*p1=\"1\"").Count;
                Assert.Equal(Body(s).Mesh.TriangleFace.Count(f => f == top) > 0 ? 2 : 0, painted);
            }
            // STEP: read back, the body's top face has the colour and the others have none.
            s.New();
            Kernels.Ok(s.Call("insert.file", new { FilePath = step }), s);
            var (b, mesh) = Body(s);
            var colours = b.SourceFaceColors;
            Assert.True(colours is { Count: 1 }, $"one coloured face read back: {colours?.Count ?? 0}");
            Assert.True(Near(colours![0].Color, Orange) && colours[0].Face.HintDir.Z > 0.999 && Math.Abs(colours[0].Face.Hint.Z - 20) < 1e-6, "the top face, in orange");
        }
        finally { File.Delete(step); File.Delete(mf); }
    });
}
