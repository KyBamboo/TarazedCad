using TarazedCad.Core.Data;
using TarazedCad.Core.Features;
using TarazedCad.Core.Ops;
using TarazedCad.Core.Session;
using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>A sketch on a body face brings the face's edges in as linked reference geometry; Project adds other edges.</summary>
public static class SketchProjectionTests
{
    private static SelItem TopFace(CadSession s, string bodyKey, double z)
    {
        var mesh = s.State.Body(bodyKey)!.Mesh(s.Kernel, s.Evaluator.Tessellation);
        var i = Enumerable.Range(0, mesh.Faces.Count).First(f => mesh.Faces[f].Kind == SurfaceKind.Plane
            && mesh.Faces[f].Direction.ApproxEquals(Vec3d.UnitZ, 1e-9) && Math.Abs(mesh.Faces[f].Origin.Z - z) < 1e-6);
        return new SelItem(SelKind.Face, bodyKey, i, TopoRef.Face(mesh, i));
    }

    [Test]
    public static void SketchOnAFaceProjectsItsEdges()
    {
        using var s = new CadSession(KernelFactory.CreateMeshKernel());
        Kernels.Ok(s.Call("feature.box", new Dictionary<string, object?> { ["length"] = "40 mm", ["width"] = "30 mm", ["height"] = "20 mm" }), s);
        var body = s.State.Bodies.Single();
        s.Selection.Set(TopFace(s, body.Key, 20));
        Kernels.Ok(s.Call("sketch.create", new Dictionary<string, object?> { ["project_edges"] = true }), s);
        var sk = s.ActiveSketch!;
        Assert.Equal(4, sk.Projections.Count);
        var curves = sk.Projections.SelectMany(p => p.CurveIds).ToList();
        Assert.Equal(4, curves.Count);
        Assert.True(curves.All(c => sk.Model.Curve(c).IsReference), "projected curves are reference geometry");
        // The corners are where the box's are (sketch coordinates on the top face).
        var ev = s.State.Sketches[sk.Id];
        var corners = curves.SelectMany(c => sk.Model.Curve(c).PointIds).Distinct().Select(p => ev.Frame.PointAt(new Vec2d(sk.Model.Point(p).X, sk.Model.Point(p).Y))).ToList();
        Assert.True(corners.Any(c => c.ApproxEquals(new Vec3d(20, 15, 20), 1e-6)), "corner (20, 15, 20) is in the sketch");
        Assert.True(ev.Regions.Count >= 1, "the face outline is a profile");
    }

    [Test]
    public static void ProjectAddsEdgesOnceAndFollowsTheBody()
    {
        using var s = new CadSession(KernelFactory.CreateMeshKernel());
        Kernels.Ok(s.Call("feature.box", new Dictionary<string, object?> { ["length"] = "40 mm", ["width"] = "30 mm", ["height"] = "20 mm" }), s);
        var body = s.State.Bodies.Single();
        Kernels.Ok(s.Call("sketch.create", new Dictionary<string, object?> { ["plane"] = "XY" }), s);
        var sk = s.ActiveSketch!;
        Assert.Equal(0, sk.Projections.Count);
        s.Selection.Set(TopFace(s, body.Key, 20));
        Kernels.Ok(s.Call("sketch.project"), s);
        Assert.Equal(4, sk.Projections.Count);
        s.Selection.Set(TopFace(s, body.Key, 20));
        Kernels.Ok(s.Call("sketch.project"), s);
        Assert.Equal(4, sk.Projections.Count); // already projected: not added twice
        // Linked: a longer box moves the projected corner.
        Kernels.Ok(s.Call("sketch.finish"), s);
        var box = s.Doc.Features.OfType<BoxFeature>().Single();
        Kernels.Ok(s.Call("timeline.set_property", new Dictionary<string, object?> { ["feature"] = box.Id, ["property"] = "length", ["value"] = "60 mm" }), s);
        var ev = s.State.Sketches[sk.Id];
        Assert.True(ev.Model.Points.Any(p => Math.Abs(p.X - 30) < 1e-6 && Math.Abs(Math.Abs(p.Y) - 15) < 1e-6), "projected corner followed to x = 30");
    }

    private static SelItem PlanarFace(CadSession s, string bodyKey, Vec3d normal, double z)
    {
        var mesh = s.State.Body(bodyKey)!.Mesh(s.Kernel, s.Evaluator.Tessellation);
        var i = Enumerable.Range(0, mesh.Faces.Count).First(f => mesh.Faces[f].Kind == SurfaceKind.Plane
            && mesh.Faces[f].Direction.ApproxEquals(normal, 1e-9) && Math.Abs(mesh.Faces[f].Origin.Z - z) < 1e-6);
        return new SelItem(SelKind.Face, bodyKey, i, TopoRef.Face(mesh, i));
    }

    [Test]
    public static void ProjectedArcKeepsItsShapeOnRecompute()
    {
        // A slot from (0, 0) to (20, 0), 10 wide, extruded: its round ends are half circles bulging out past x = 0 and
        // x = 20. Sketches on the top and the bottom face (opposite normals) project them, so each arc runs clockwise in
        // one of the two. A clockwise arc is stored counter-clockwise with its ends swapped; every recompute must keep it
        // that way, not turn it into the other half of the circle, and a line drawn from an arc's start must stay put.
        Kernels.ForEach((s, kernel) =>
        {
            Kernels.Ok(s.Call("sketch.create", new { Plane = "XY" }), s);
            Kernels.Ok(s.Call("sketch.slot", new { X1 = 0.0, Y1 = 0.0, X2 = 20.0, Y2 = 0.0, Width = 10.0 }), s);
            var profileSketch = s.ActiveSketchId!;
            Kernels.Ok(s.Call("sketch.finish"), s);
            Kernels.Ok(s.Call("select.item", new { Kind = "Profile", Key = profileSketch, Index = 0 }), s);
            Kernels.Ok(s.Call("feature.extrude", new Dictionary<string, object?> { ["distance"] = "8 mm" }), s);
            var extrude = (ExtrudeFeature)s.Doc.Features.Last();
            var body = s.State.Bodies.Single();

            var sketches = new List<(SketchFeature Sk, List<int> Arcs, Dictionary<int, int> Lines)>();
            bool sawClockwise = false;
            foreach (var (normal, z) in new[] { (Vec3d.UnitZ, 8.0), (-Vec3d.UnitZ, 0.0) })
            {
                s.Selection.Set(PlanarFace(s, body.Key, normal, z));
                Kernels.Ok(s.Call("sketch.create", new Dictionary<string, object?> { ["project_edges"] = true }), s);
                var sk = s.ActiveSketch!;
                var arcs = sk.Projections.SelectMany(p => p.CurveIds).Where(c => sk.Model.Curve(c).Type == TarazedCad.Sketching.SkCurveType.Arc).ToList();
                Assert.Equal(2, arcs.Count, "both round ends are projected");
                // Whether the body's edge runs clockwise in this sketch (the case that went wrong).
                var mesh = body.Mesh(s.Kernel, s.Evaluator.Tessellation);
                var frame = s.State.Sketches[sk.Id].Frame;
                foreach (var link in sk.Projections)
                {
                    var edge = TopoResolver.Resolve(mesh, link.Source.Topo);
                    if (SketchFeature.ProjectEdge(mesh.Edges[edge], Mat4d.Identity, frame).SingleOrDefault() is TarazedCad.Geometry.ArcSeg2d a && a.Sweep < 0)
                        sawClockwise = true;
                }
                // A line from each arc's start point (kept there by a coincident constraint).
                var lines = new Dictionary<int, int>();
                foreach (var arc in arcs)
                {
                    var p = sk.Model.Point(sk.Model.Curve(arc).StartPointId);
                    var line = sk.Model.AddLine(new Vec2d(p.X, p.Y), new Vec2d(p.X + 3, p.Y + 4));
                    sk.Model.AddConstraint(TarazedCad.Sketching.SkConstraintType.Coincident, sk.Model.Curve(line).PointIds[0], sk.Model.Curve(arc).StartPointId);
                    lines[arc] = line;
                }
                Kernels.Ok(s.Call("sketch.finish"), s);
                sketches.Add((sk, arcs, lines));
            }
            Assert.True(sawClockwise, "one of the sketches sees a clockwise arc");

            // World positions of each arc's ends and middle, and of each line's ends.
            List<Vec3d> Shape()
            {
                var pts = new List<Vec3d>();
                foreach (var (sk, arcs, lines) in sketches)
                {
                    var ev = s.State.Sketches[sk.Id];
                    Assert.Equal(FeatureHealth.Ok, sk.Health, sk.HealthMessage);
                    foreach (var arc in arcs)
                    {
                        var c = ev.Model.ToCurve2d(arc);
                        var mid = ev.Frame.PointAt(c.PointAt(0.5));
                        // The middle of each half circle is out past the slot's straight part, never inside it.
                        Assert.True(mid.X < -4.9 || mid.X > 24.9, $"[{kernel}] arc {arc} bulges outwards (middle at x = {mid.X:F3})");
                        pts.Add(Flat(ev.Frame.PointAt(c.PointAt(0))));
                        pts.Add(Flat(ev.Frame.PointAt(c.PointAt(1))));
                        pts.Add(Flat(mid));
                        var l = ev.Model.ToCurve2d(lines[arc]);
                        pts.Add(Flat(ev.Frame.PointAt(l.PointAt(0))));
                        pts.Add(Flat(ev.Frame.PointAt(l.PointAt(1))));
                    }
                }
                return pts;
            }
            static Vec3d Flat(Vec3d v) => new(v.X, v.Y, 0);
            var before = Shape();
            // Upstream change: a taller body (the top sketch moves up, the outline stays the same).
            Kernels.Ok(s.Call("timeline.set_property", new Dictionary<string, object?> { ["feature"] = extrude.Id, ["property"] = "distance", ["value"] = "12 mm" }), s);
            var after = Shape();
            Assert.Equal(before.Count, after.Count);
            for (int i = 0; i < before.Count; i++)
                Assert.True(before[i].ApproxEquals(after[i], 1e-6), $"[{kernel}] point {i} stayed: {before[i]} → {after[i]}");
            // And again (a second recompute must not flip it back).
            Kernels.Ok(s.Call("timeline.set_property", new Dictionary<string, object?> { ["feature"] = extrude.Id, ["property"] = "distance", ["value"] = "9 mm" }), s);
            var again = Shape();
            for (int i = 0; i < before.Count; i++)
                Assert.True(before[i].ApproxEquals(again[i], 1e-6), $"[{kernel}] point {i} stayed after a second change");
        });
    }

    [Test]
    public static void SnappingToAModelEdgeProjectsItOnce()
    {
        // A box floating above the XY sketch: snapping to one of its top edges brings that edge in (Fusion's auto-project).
        using var s = new CadSession(KernelFactory.CreateMeshKernel());
        Kernels.Ok(s.Call("feature.box", new Dictionary<string, object?> { ["z"] = "5 mm", ["length"] = "40 mm", ["width"] = "30 mm", ["height"] = "20 mm" }), s);
        var body = s.State.Bodies.Single();
        Kernels.Ok(s.Call("sketch.create", new Dictionary<string, object?> { ["plane"] = "XY" }), s);
        var sk = s.ActiveSketch!;
        var mesh = body.Mesh(s.Kernel, s.Evaluator.Tessellation);
        // The top edge along X at y = +15.
        var edge = Enumerable.Range(0, mesh.Edges.Count).First(i => mesh.Edges[i].Points.All(p => Math.Abs(p.Z - 25) < 1e-6 && Math.Abs(p.Y - 15) < 1e-6));
        var topo = TopoRef.Edge(mesh, edge);
        var ids = SketchProjection.EnsureProjected(s, sk, body.Key, edge, topo);
        Assert.Equal(1, ids.Count);
        var line = sk.Model.Curve(ids[0]);
        Assert.True(line.Type == TarazedCad.Sketching.SkCurveType.Line && sk.Model.Curve(ids[0]).IsReference);
        Assert.True(sk.Model.ToCurve2d(ids[0]).PointAt(0.5).ApproxEquals(new Vec2d(0, 15), 1e-6), "midpoint of the projected edge");
        Assert.Equal(ids[0], SketchProjection.EnsureProjected(s, sk, body.Key, edge, topo).Single());
        Assert.Equal(1, sk.Projections.Count);
    }
}
