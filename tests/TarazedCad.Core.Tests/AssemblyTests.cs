using TarazedCad.Core.Assemble;
using TarazedCad.Core.Data;
using TarazedCad.Core.Eval;
using TarazedCad.Core.Features;
using TarazedCad.Core.Ops;
using TarazedCad.Core.RenderBridge;
using TarazedCad.Core.Session;
using TarazedCad.Mathematics;
using TarazedCad.Rendering;
using TarazedCad.Testing;

/// <summary>Joints, the joint graph, as-built joints, drive values, limits and exploded views — on both kernels.</summary>
public static class AssemblyTests
{
    // ---------------- helpers ----------------

    /// <summary>A box (corner-centred on (cx, cy), bottom at z0) made into its own component.</summary>
    private static ComponentData Part(CadSession s, string name, double cx, double cy, double z0, double l, double w, double h, bool grounded = false)
    {
        var plane = "XY";
        if (Math.Abs(z0) > 1e-12)
        {
            Kernels.Ok(s.Call("feature.construction_plane", new Dictionary<string, object?> { ["mode"] = "Offset", ["reference"] = "XY", ["distance"] = $"{z0} mm", ["name"] = name + " plane" }), s);
            plane = s.Doc.Features.Last().Id;
        }
        Kernels.Ok(s.Call("feature.box", new Dictionary<string, object?>
        {
            ["plane"] = plane, ["center_x"] = $"{cx} mm", ["center_y"] = $"{cy} mm", ["length"] = $"{l} mm", ["width"] = $"{w} mm", ["height"] = $"{h} mm", ["name"] = name + " box",
        }), s);
        Assert.Equal(FeatureHealth.Ok, s.Doc.Features.Last().Health, s.Doc.Features.Last().HealthMessage);
        Kernels.Ok(s.Call("component.from_bodies", new Dictionary<string, object?> { ["name"] = name, ["bodies"] = new List<string> { name + " box" } }), s);
        var c = AssemblySolver.FindComponent(s.Doc, name)!;
        if (grounded) Kernels.Ok(s.Call("component.ground", new { Component = name }), s);
        return c;
    }

    private static EvalContext Ctx(CadSession s) => new(s.Kernel, s.Doc, s.State, new RemoveFeature(), s.Result!.Parameters, s.Evaluator.Tessellation);

    /// <summary>World bounds of a component's bodies in the model (joints, no explode).</summary>
    private static Box3d Model(CadSession s, string comp)
    {
        var c = AssemblySolver.FindComponent(s.Doc, comp)!;
        var ec = Ctx(s);
        var box = Box3d.Empty;
        foreach (var b in s.State.Bodies.Where(b => b.ComponentId == c.Id)) box.Add(ec.MeshOf(b).Bounds().Transformed(ec.ComponentToWorld(c.Id)));
        return box;
    }

    /// <summary>World bounds as displayed (explode, live drives).</summary>
    private static Box3d Shown(CadSession s, string comp)
    {
        var c = AssemblySolver.FindComponent(s.Doc, comp)!;
        var pose = AssemblyPresentation.For(s).Pose(s);
        var ec = Ctx(s);
        var box = Box3d.Empty;
        foreach (var b in s.State.Bodies.Where(b => b.ComponentId == c.Id)) box.Add(ec.MeshOf(b).Bounds().Transformed(pose.World(c.Id)));
        return box;
    }

    private static void Box(Box3d b, double x0, double y0, double z0, double x1, double y1, double z1, string what, double tol = 1e-4)
    {
        Assert.Near(x0, b.Min.X, tol, $"{what} min x: {b.Min} .. {b.Max}"); Assert.Near(y0, b.Min.Y, tol, $"{what} min y: {b.Min} .. {b.Max}");
        Assert.Near(z0, b.Min.Z, tol, $"{what} min z: {b.Min} .. {b.Max}"); Assert.Near(x1, b.Max.X, tol, $"{what} max x: {b.Min} .. {b.Max}");
        Assert.Near(y1, b.Max.Y, tol, $"{what} max y: {b.Min} .. {b.Max}"); Assert.Near(z1, b.Max.Z, tol, $"{what} max z: {b.Min} .. {b.Max}");
    }

    private static JointFeature Joint(CadSession s, Dictionary<string, object?> args)
    {
        var before = s.Doc.Features.Count;
        Kernels.Ok(s.Call("assembly.joint", args), s);
        Assert.Equal(before + 1, s.Doc.Features.Count);
        return (JointFeature)s.Doc.Features.Last();
    }

    private static void Healthy(Feature f) => Assert.Equal(FeatureHealth.Ok, f.Health, $"{f.Name}: {f.HealthMessage}");

    // ---------------- joint types ----------------

    [Test]
    public static void RigidJointMatesFacesWithOffsetAndAngle() => Kernels.ForEach((s, _) =>
    {
        Part(s, "Base", 0, 0, 0, 40, 30, 10, grounded: true);
        Part(s, "Block", 100, 50, 0, 20, 10, 5);
        var j = Joint(s, new() { ["name"] = "Seat", ["type"] = "Rigid", ["component1"] = "Block", ["origin1"] = "face -Z", ["component2"] = "Base", ["origin2"] = "face +Z" });
        Healthy(j);
        // The block's bottom face centre sits on the base's top face centre, faces touching.
        Box(Model(s, "Block"), -10, -5, 10, 10, 5, 15, "block on base");
        Box(Model(s, "Base"), -20, -15, 0, 20, 15, 10, "grounded base");
        Kernels.Ok(s.Call("timeline.set_property", new { Feature = "Seat", Property = "offset", Value = "2 mm" }), s);
        Box(Model(s, "Block"), -10, -5, 12, 10, 5, 17, "offset 2 mm");
        Kernels.Ok(s.Call("timeline.set_property", new { Feature = "Seat", Property = "angle", Value = "90 deg" }), s);
        Box(Model(s, "Block"), -5, -10, 12, 5, 10, 17, "turned 90°");
        // Flip: Z axes aligned instead of opposed → the block hangs into the base.
        Kernels.Ok(s.Call("timeline.set_property", new { Feature = "Seat", Property = "flip", Value = "True" }), s);
        Box(Model(s, "Block"), -5, -10, 7, 5, 10, 12, "flipped");
    });

    [Test]
    public static void PropertiesReportTheWorldCentroidOfPlacedComponents() => Kernels.ForEach((s, _) =>
    {
        // The block is modelled at (100, 50) and seated on the base by a joint: its centroid is where it is shown.
        Part(s, "Base", 0, 0, 0, 40, 30, 10, grounded: true);
        Part(s, "Block", 100, 50, 0, 20, 10, 5);
        Healthy(Joint(s, new() { ["name"] = "Seat", ["type"] = "Rigid", ["component1"] = "Block", ["origin1"] = "face -Z", ["component2"] = "Base", ["origin2"] = "face +Z" }));
        var block = s.State.Bodies.Single(b => b.ComponentId == AssemblySolver.FindComponent(s.Doc, "Block")!.Id);
        InspectPropertiesOp Inspect()
        {
            var op = (InspectPropertiesOp)OperatorRegistry.Create("inspect.properties");
            Assert.Equal(OpStatus.Finished, op.Execute(new OpContext(s)));
            return op;
        }
        Kernels.Ok(s.Call("select.item", new { Kind = "Body", Key = block.Key }), s);
        var one = Inspect();
        Assert.Near(0, Vec3d.Distance(new Vec3d(0, 0, 12.5), one.Centroid), 1e-6, $"block centroid {one.Centroid}");
        // Both bodies: volume-weighted, base 12000 mm³ at z 5, block 1000 mm³ at z 12.5.
        s.Selection.Clear();
        var both = Inspect();
        Assert.Near(13000, both.Volume, 1e-6);
        Assert.Near(0, Vec3d.Distance(new Vec3d(0, 0, (12000 * 5 + 1000 * 12.5) / 13000), both.Centroid), 1e-6, $"combined centroid {both.Centroid}");
        // A stored component move counts too.
        Kernels.Ok(s.Call("component.move", new { Component = AssemblySolver.FindComponent(s.Doc, "Base")!.Id, X = 0.0, Y = 0.0, Z = -100.0 }), s);
        Kernels.Ok(s.Call("select.item", new { Kind = "Body", Key = s.State.Bodies.Single(b => b.Key != block.Key).Key }), s);
        Assert.Near(0, Vec3d.Distance(new Vec3d(0, 0, -95), Inspect().Centroid), 1e-6, "moved base");
    });

    [Test]
    public static void RevoluteHingeOnEdgesDrivesAndClamps() => Kernels.ForEach((s, _) =>
    {
        Part(s, "Housing", 0, 0, 0, 40, 30, 10, grounded: true);
        Part(s, "Lid", 0, 0, 10, 40, 30, 2);
        var j = Joint(s, new()
        {
            ["name"] = "Lid hinge", ["type"] = "Revolute", ["component1"] = "Lid", ["origin1"] = "edge -Z +Y", ["component2"] = "Housing", ["origin2"] = "edge +Z +Y",
        });
        Healthy(j);
        // Edges line up: the lid stays where it was modelled.
        Box(Model(s, "Lid"), -20, -15, 10, 20, 15, 12, "closed lid");
        // Opening the hinge 90° stands the lid up at the back edge (the hinge runs along +X).
        Kernels.Ok(s.Call("assembly.drive_joint", new { Joint = "Lid hinge", Value = "-90 deg" }), s);
        Box(Model(s, "Lid"), -20, 15, 10, 20, 17, 40, "lid open 90°");
        // Limits clamp the drive value.
        Kernels.Ok(s.Call("timeline.set_property", new { Feature = "Lid hinge", Property = "rotation_limits", Value = "True" }), s);
        Kernels.Ok(s.Call("timeline.set_property", new { Feature = "Lid hinge", Property = "rotation_min", Value = "-110 deg" }), s);
        Kernels.Ok(s.Call("timeline.set_property", new { Feature = "Lid hinge", Property = "rotation_max", Value = "0 deg" }), s);
        Kernels.Ok(s.Call("assembly.drive_joint", new { Joint = "Lid hinge", Value = "-200 deg" }), s);
        var solved = s.State.Joints.Single(x => x.Id == j.Id);
        Assert.Near(MathX.Rad(-110), solved.Values.Rotation, 1e-9, "clamped to the lower limit");
        // A front point of the lid turned −110° about the hinge axis (y = 15, z = 10).
        var front = Ctx(s).ComponentToWorld(AssemblySolver.FindComponent(s.Doc, "Lid")!.Id).TransformPoint(new Vec3d(0, -15, 10));
        var expect = Mat4d.RotateAbout(new Vec3d(0, 15, 10), Vec3d.UnitX, MathX.Rad(-110)).TransformPoint(new Vec3d(0, -15, 10));
        Assert.Near(0, Vec3d.Distance(front, expect), 1e-6, $"front edge at {front}, expected {expect}");
        Kernels.Ok(s.Call("assembly.drive_joint", new { Joint = "Lid hinge", Value = "40 deg" }), s);
        Box(Model(s, "Lid"), -20, -15, 10, 20, 15, 12, "clamped to the closed limit");
    });

    [Test]
    public static void SliderCylindricalAndPlanarJoints() => Kernels.ForEach((s, _) =>
    {
        Part(s, "Table", 0, 0, 0, 60, 60, 10, grounded: true);
        Part(s, "Slide", 0, 0, 30, 20, 10, 4);
        var j = Joint(s, new() { ["name"] = "Rail", ["type"] = "Slider", ["component1"] = "Slide", ["origin1"] = "face -Z", ["component2"] = "Table", ["origin2"] = "face +Z", ["slide"] = "15 mm" });
        Healthy(j);
        Box(Model(s, "Slide"), -10, -5, 25, 10, 5, 29, "slid 15 mm along the face normal");
        // Slide along X of the joint origin instead.
        Kernels.Ok(s.Call("timeline.set_property", new { Feature = "Rail", Property = "axis", Value = "X" }), s);
        Box(Model(s, "Slide"), 5, -5, 10, 25, 5, 14, "slid 15 mm along X");
        // Cylindrical: turn and lift about the same axis.
        Kernels.Ok(s.Call("timeline.set_property", new { Feature = "Rail", Property = "axis", Value = "Z" }), s);
        Kernels.Ok(s.Call("timeline.set_property", new { Feature = "Rail", Property = "type", Value = "Cylindrical" }), s);
        Kernels.Ok(s.Call("timeline.set_property", new { Feature = "Rail", Property = "rotation", Value = "90 deg" }), s);
        Kernels.Ok(s.Call("timeline.set_property", new { Feature = "Rail", Property = "slide", Value = "5 mm" }), s);
        Box(Model(s, "Slide"), -5, -10, 15, 5, 10, 19, "cylindrical 90° + 5 mm");
        // Planar: move in the plane of the face and turn about its normal.
        Kernels.Ok(s.Call("timeline.set_property", new { Feature = "Rail", Property = "type", Value = "Planar" }), s);
        Kernels.Ok(s.Call("timeline.set_property", new { Feature = "Rail", Property = "rotation", Value = "0 deg" }), s);
        Kernels.Ok(s.Call("timeline.set_property", new { Feature = "Rail", Property = "slide", Value = "7 mm" }), s);
        Kernels.Ok(s.Call("timeline.set_property", new { Feature = "Rail", Property = "slide2", Value = "-3 mm" }), s);
        Box(Model(s, "Slide"), -3, -8, 10, 17, 2, 14, "planar (7, −3)");
        Healthy(j);
    });

    [Test]
    public static void JointGraphFromGroundLoopsAndFloatingGroups() => Kernels.ForEach((s, _) =>
    {
        Part(s, "A", 0, 0, 0, 40, 40, 10, grounded: true);
        Part(s, "B", 100, 0, 0, 20, 20, 10);
        Part(s, "C", -100, 0, 0, 10, 10, 10);
        // Component 2 closer to ground than component 1: C (joint 2) moves to B, even though B was jointed after.
        var jb = Joint(s, new() { ["name"] = "B on A", ["component1"] = "B", ["origin1"] = "face -Z", ["component2"] = "A", ["origin2"] = "face +Z" });
        var jc = Joint(s, new() { ["name"] = "C on B", ["component1"] = "C", ["origin1"] = "face -Z", ["component2"] = "B", ["origin2"] = "face +Z" });
        Healthy(jb); Healthy(jc);
        Box(Model(s, "B"), -10, -10, 10, 10, 10, 20, "B on A");
        Box(Model(s, "C"), -5, -5, 20, 5, 5, 30, "C on B");
        // A third joint closes the loop A–B–C: it is reported, nothing moves.
        var loop = Joint(s, new() { ["name"] = "C on A", ["component1"] = "C", ["origin1"] = "face +X", ["component2"] = "A", ["origin2"] = "face +X" });
        Assert.Equal(FeatureHealth.Error, loop.Health);
        Assert.True(loop.HealthMessage!.Contains("over-constrained"), loop.HealthMessage);
        Box(Model(s, "C"), -5, -5, 20, 5, 5, 30, "C unchanged by the failing joint");
        Healthy(jb); Healthy(jc);
        // Joining A and C the other way round from the component 1 side (now reversed: A is grounded, so C would move): still a loop.
        Kernels.Ok(s.Call("timeline.delete_feature", new { Feature = "C on A" }), s);
        // Grounding B as well over-constrains B on A.
        Kernels.Ok(s.Call("component.ground", new { Component = "B" }), s);
        Assert.Equal(FeatureHealth.Error, jb.Health);
        Assert.True(jb.HealthMessage!.Contains("grounded"), jb.HealthMessage);
        Kernels.Ok(s.Call("component.ground", new { Component = "B", Grounded = false }), s);
        Healthy(jb);
    });

    [Test]
    public static void FloatingComponentsMoveToTheSecondAndReverseTowardGround() => Kernels.ForEach((s, _) =>
    {
        Part(s, "P", 0, 0, 0, 10, 10, 10);
        Part(s, "Q", 50, 0, 0, 10, 10, 10);
        var j = Joint(s, new() { ["component1"] = "P", ["origin1"] = "face -Z", ["component2"] = "Q", ["origin2"] = "face +Z" });
        Healthy(j);
        // Nothing grounded: P moves onto Q, Q keeps its place.
        Box(Model(s, "Q"), 45, -5, 0, 55, 5, 10, "anchor Q");
        Box(Model(s, "P"), 45, -5, 10, 55, 5, 20, "P on Q");
        // Grounding P reverses the joint: Q moves under P (P stays at its own placement).
        Kernels.Ok(s.Call("component.ground", new { Component = "P" }), s);
        Healthy(j);
        Box(Model(s, "P"), -5, -5, 0, 5, 5, 10, "grounded P");
        Box(Model(s, "Q"), -5, -5, -10, 5, 5, 0, "Q under P");
    });

    [Test]
    public static void AsBuiltJointKeepsPositionsAndFollows() => Kernels.ForEach((s, _) =>
    {
        Part(s, "Frame", 0, 0, 0, 40, 40, 10, grounded: true);
        Part(s, "Arm", 30, 25, 4, 12, 8, 3);
        Part(s, "Knob", 30, 25, 7, 4, 4, 4);
        var before = Model(s, "Arm");
        var knobBefore = Model(s, "Knob");
        Kernels.Ok(s.Call("assembly.as_built_joint", new { Type = "Revolute", Component1 = "Arm", Component2 = "Frame", Origin = "edge +Z +Y", Name = "Arm pivot" }), s);
        var arm = (JointFeature)s.Doc.Features.Last();
        Healthy(arm);
        Assert.True(arm.AsBuilt && arm.BuiltRelative != null, "as-built joint is frozen");
        Kernels.Ok(s.Call("assembly.as_built_joint", new { Component1 = "Knob", Component2 = "Arm" }), s);
        Healthy(s.Doc.Features.Last());
        Box(Model(s, "Arm"), before.Min.X, before.Min.Y, before.Min.Z, before.Max.X, before.Max.Y, before.Max.Z, "arm stays put");
        Box(Model(s, "Knob"), knobBefore.Min.X, knobBefore.Min.Y, knobBefore.Min.Z, knobBefore.Max.X, knobBefore.Max.Y, knobBefore.Max.Z, "knob stays put");
        // Driving the as-built revolute turns the arm about the frame's back top edge; the knob rides along.
        Kernels.Ok(s.Call("assembly.drive_joint", new { Joint = "Arm pivot", Value = "90 deg" }), s);
        var rot = Mat4d.RotateAbout(new Vec3d(0, 20, 10), Vec3d.UnitX, MathX.Rad(90));
        var armCorner = Ctx(s).ComponentToWorld(AssemblySolver.FindComponent(s.Doc, "Arm")!.Id).TransformPoint(new Vec3d(24, 21, 4));
        Assert.Near(0, Vec3d.Distance(armCorner, rot.TransformPoint(new Vec3d(24, 21, 4))), 1e-6, "arm turned about the edge");
        var knobCorner = Ctx(s).ComponentToWorld(AssemblySolver.FindComponent(s.Doc, "Knob")!.Id).TransformPoint(new Vec3d(28, 23, 7));
        Assert.Near(0, Vec3d.Distance(knobCorner, rot.TransformPoint(new Vec3d(28, 23, 7))), 1e-6, "knob follows the arm");
        // Moving the grounded frame carries the as-built chain with it (the relative placement is frozen).
        Kernels.Ok(s.Call("assembly.drive_joint", new { Joint = "Arm pivot", Value = "0 deg" }), s);
        Kernels.Ok(s.Call("component.move", new { Component = AssemblySolver.FindComponent(s.Doc, "Frame")!.Id, X = 5.0, Y = 0.0, Z = 0.0 }), s);
        Box(Model(s, "Arm"), before.Min.X + 5, before.Min.Y, before.Min.Z, before.Max.X + 5, before.Max.Y, before.Max.Z, "arm follows the frame");
    });

    [Test]
    public static void DriveJointUndoAndSaveLoadRoundTrip() => Kernels.ForEach((s, kernel) =>
    {
        Part(s, "Housing", 0, 0, 0, 40, 30, 10, grounded: true);
        Part(s, "Lid", 0, 0, 10, 40, 30, 2);
        Joint(s, new() { ["name"] = "Lid hinge", ["type"] = "Revolute", ["component1"] = "Lid", ["origin1"] = "edge -Z +Y", ["component2"] = "Housing", ["origin2"] = "edge +Z +Y", ["min"] = "-110 deg", ["max"] = "0 deg" });
        var closed = Model(s, "Lid");
        Kernels.Ok(s.Call("assembly.drive_joint", new { Joint = "Lid hinge", Value = "-90 deg" }), s);
        var open = Model(s, "Lid");
        Assert.True(open.Max.Z > 35, "lid opened");
        Assert.True(s.UndoStep());
        Box(Model(s, "Lid"), closed.Min.X, closed.Min.Y, closed.Min.Z, closed.Max.X, closed.Max.Y, closed.Max.Z, "undo closes the lid");
        Assert.True(s.RedoStep());
        Box(Model(s, "Lid"), open.Min.X, open.Min.Y, open.Min.Z, open.Max.X, open.Max.Y, open.Max.Z, "redo opens it");
        Kernels.Ok(s.Call("assembly.explode_step", new { Components = new List<string> { "Lid" }, Direction = "+Z", Distance = "25 mm" }), s);
        Kernels.Ok(s.Call("assembly.explode", new { Amount = "40%" }), s);
        Part(s, "Knob", 5, 0, 13, 4, 4, 3);
        var knobBefore = Model(s, "Knob");
        Kernels.Ok(s.Call("assembly.as_built_joint", new { Component1 = "Knob", Component2 = "Lid", Name = "Knob fix" }), s);
        var frozen = AssemblyOpUtilJoint(s, "Knob fix").BuiltRelative!.Value;

        var path = Path.Combine(Path.GetTempPath(), $"tarazedcad_joints_{kernel}_{Environment.ProcessId}.apx");
        try
        {
            s.Save(path);
            using var t = new CadSession(s.Kernel);
            t.Open(path);
            var j = AssemblyOpUtilJoint(t, "Lid hinge");
            Assert.Equal(JointType.Revolute, j.Type);
            Assert.True(j.RotationLimits, "limits saved");
            Assert.Equal("-90 deg", j.Rotation.Text);
            Healthy(j);
            Assert.True(AssemblySolver.FindComponent(t.Doc, "Housing")!.Grounded, "grounding saved");
            var knob = AssemblyOpUtilJoint(t, "Knob fix");
            Healthy(knob);
            Assert.True(knob.AsBuilt && knob.BuiltRelative!.Value.ApproxEquals(frozen, 1e-12), "as-built placement saved");
            Box(Model(t, "Knob"), knobBefore.Min.X, knobBefore.Min.Y, knobBefore.Min.Z, knobBefore.Max.X, knobBefore.Max.Y, knobBefore.Max.Z, "as-built knob reloaded", 1e-3);
            Box(Model(t, "Lid"), open.Min.X, open.Min.Y, open.Min.Z, open.Max.X, open.Max.Y, open.Max.Z, "reloaded pose", 1e-3);
            Assert.Equal(1, t.Doc.Explode!.Steps.Count);
            Assert.Near(0.4, t.Doc.Explode.Amount, 1e-12);
            var shown = Shown(t, "Lid");
            Assert.Near(open.Max.Z + 10, shown.Max.Z, 1e-3, "40% of a 25 mm step");
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    });

    private static JointFeature AssemblyOpUtilJoint(CadSession s, string name) => s.Doc.Features.OfType<JointFeature>().Single(f => f.Name == name);

    [Test]
    public static void JointOriginsOnCylindersAndCircles() => Kernels.ForEach((s, _) =>
    {
        Part(s, "Plate", 0, 0, 0, 40, 40, 5, grounded: true);
        Kernels.Ok(s.Call("feature.cylinder", new Dictionary<string, object?> { ["center_x"] = "60 mm", ["diameter"] = "6 mm", ["height"] = "12 mm", ["name"] = "Pin body" }), s);
        Kernels.Ok(s.Call("component.from_bodies", new Dictionary<string, object?> { ["name"] = "Pin", ["bodies"] = new List<string> { "Pin body" } }), s);
        // The pin's bottom rim (circle, outward normal −Z) mates with the plate's top face centre; turning it spins it in place.
        var j = Joint(s, new() { ["name"] = "Pin seat", ["type"] = "Revolute", ["component1"] = "Pin", ["origin1"] = "circle -Z", ["component2"] = "Plate", ["origin2"] = "face +Z" });
        Healthy(j);
        Box(Model(s, "Pin"), -3, -3, 5, 3, 3, 17, "pin standing on the plate centre", 2e-2);
        // The axis of the cylindrical face at its end lines up with the plate's Z axis.
        Kernels.Ok(s.Call("timeline.set_property", new { Feature = "Pin seat", Property = "origin1", Value = "{\"Kind\":\"OriginZ\"}" }), s);
        Kernels.Ok(s.Call("timeline.set_property", new { Feature = "Pin seat", Property = "component1", Value = AssemblySolver.FindComponent(s.Doc, "Pin")!.Id }), s);
        Healthy(j);
    });

    // ---------------- exploded views ----------------

    [Test]
    public static void ExplodeStepsComposeAndPlayInSequence() => Kernels.ForEach((s, _) =>
    {
        Part(s, "A", 0, 0, 0, 10, 10, 10);
        Part(s, "B", 30, 0, 0, 10, 10, 10);
        Kernels.Ok(s.Call("assembly.explode_step", new { Components = new List<string> { "A" }, Direction = "+Z", Distance = "10 mm" }), s);
        Kernels.Ok(s.Call("assembly.explode_step", new { Components = new List<string> { "A", "B" }, Direction = "+X", Distance = "20 mm" }), s);
        Kernels.Ok(s.Call("assembly.explode_step", new { Components = new List<string> { "B" }, Direction = "0;-1;0", Distance = "5 mm", Rotation = "90 deg", Axis = "+Z" }), s);
        var a0 = Model(s, "A"); var b0 = Model(s, "B");
        void At(string amount, Vec3d da, Vec3d db)
        {
            Kernels.Ok(s.Call("assembly.explode", new { Amount = amount }), s);
            var a = Shown(s, "A"); var b = Shown(s, "B");
            Box(a, a0.Min.X + da.X, a0.Min.Y + da.Y, a0.Min.Z + da.Z, a0.Max.X + da.X, a0.Max.Y + da.Y, a0.Max.Z + da.Z, $"A at {amount}");
            Box(b, b0.Min.X + db.X, b0.Min.Y + db.Y, b0.Min.Z + db.Z, b0.Max.X + db.X, b0.Max.Y + db.Y, b0.Max.Z + db.Z, $"B at {amount}");
            // Presentation only: the model does not move.
            Box(Model(s, "A"), a0.Min.X, a0.Min.Y, a0.Min.Z, a0.Max.X, a0.Max.Y, a0.Max.Z, "model A unchanged");
        }
        At("0%", Vec3d.Zero, Vec3d.Zero);
        At("33.3333333333%", new Vec3d(0, 0, 10), Vec3d.Zero);
        At("50%", new Vec3d(10, 0, 10), new Vec3d(10, 0, 0));
        At("100%", new Vec3d(20, 0, 10), new Vec3d(20, -5, 0));   // a 90° turn of a square block keeps its box
        // Trail lines run from the assembled to the exploded position, through each step's end.
        var pose = AssemblyPresentation.For(s).Pose(s);
        var ta = pose.Trails.Single(t => t.ComponentId == AssemblySolver.FindComponent(s.Doc, "A")!.Id);
        Assert.Equal(3, ta.Points.Count);
        Assert.Near(0, Vec3d.Distance(ta.Points[0], a0.Center), 1e-6);
        Assert.Near(0, Vec3d.Distance(ta.Points[^1], a0.Center + new Vec3d(20, 0, 10)), 1e-6);
        // Live preview from the player overrides the stored amount without touching the document.
        var live = AssemblyPresentation.For(s);
        live.LiveExplode = 0; live.Touch();
        Box(Shown(s, "A"), a0.Min.X, a0.Min.Y, a0.Min.Z, a0.Max.X, a0.Max.Y, a0.Max.Z, "live 0%");
        Assert.Near(1, s.Doc.Explode!.Amount, 1e-12);
        live.ClearLive();
        // Driving a joint shows the assembled pose (the joint glyphs sit on the parts); a live explode still wins.
        live.Assembled = true; live.Touch();
        Box(Shown(s, "A"), a0.Min.X, a0.Min.Y, a0.Min.Z, a0.Max.X, a0.Max.Y, a0.Max.Z, "assembled while a joint is driven");
        live.LiveExplode = 1; live.Touch();
        Box(Shown(s, "A"), a0.Min.X + 20, a0.Min.Y, a0.Min.Z + 10, a0.Max.X + 20, a0.Max.Y, a0.Max.Z + 10, "live explode over assembled");
        live.Assembled = false; live.ClearLive();
        // The renderer gets the exploded pose, and the trail lines when asked.
        var cam = RenderService.FrameAll(s, new Vec3d(-1, -1, -0.6), 0.6, 1.5);
        var scene = RenderService.BuildScene(s, cam, TarazedCad.Kernel.TessellationOptions.Default);
        Assert.False(scene.Instances.Any(i => i.Name == "Trail lines"), "trail lines are off in renders by default");
        Kernels.Ok(s.Call("assembly.trail_lines", new { Show = true, Render = true }), s);
        scene = RenderService.BuildScene(s, cam, TarazedCad.Kernel.TessellationOptions.Default);
        var trail = scene.Instances.Single(i => i.Name == "Trail lines");
        Assert.True(trail.Mesh.TriangleCount > 0, "dashed trail tubes");
        var aId = AssemblySolver.FindComponent(s.Doc, "A")!.Id;
        var aBody = s.State.Bodies.First(b => b.ComponentId == aId);
        var inst = scene.Instances.First(i => i.Name == Ctx(s).BodyName(aBody));
        Assert.Near(20, inst.Transform.Translation.X, 1e-9, "render instance exploded");
        // Reset collapses (the steps stay); undo brings the explode back.
        Kernels.Ok(s.Call("assembly.explode_reset"), s);
        Box(Shown(s, "A"), a0.Min.X, a0.Min.Y, a0.Min.Z, a0.Max.X, a0.Max.Y, a0.Max.Z, "reset");
        Assert.Equal(3, s.Doc.Explode!.Steps.Count);
        Assert.True(s.UndoStep());
        Assert.Near(1, s.Doc.Explode!.Amount, 1e-12);
        Kernels.Ok(s.Call("assembly.explode_reset", new { Clear = true }), s);
        Assert.Null(s.Doc.Explode);
    });

    [Test]
    public static void ExplodeFollowsJointPoseAndParents() => Kernels.ForEach((s, _) =>
    {
        Part(s, "Housing", 0, 0, 0, 40, 30, 10, grounded: true);
        Part(s, "Lid", 0, 0, 10, 40, 30, 2);
        Joint(s, new() { ["name"] = "Lid hinge", ["type"] = "Revolute", ["component1"] = "Lid", ["origin1"] = "edge -Z +Y", ["component2"] = "Housing", ["origin2"] = "edge +Z +Y" });
        Kernels.Ok(s.Call("assembly.drive_joint", new { Joint = "Lid hinge", Value = "-90 deg" }), s);
        Kernels.Ok(s.Call("assembly.explode_step", new { Components = new List<string> { "Lid" }, Direction = "+Z", Distance = "20 mm", Show = true }), s);
        // Explode starts from the joint pose (lid standing up at the back).
        Box(Shown(s, "Lid"), -20, 15, 30, 20, 17, 60, "open lid lifted 20 mm");
        // Live joint drive (motion preview) re-poses without touching the document.
        var live = AssemblyPresentation.For(s);
        live.LiveDrives[s.Doc.Features.OfType<JointFeature>().Single().Id] = new JointValues(0, 0, 0);
        live.Touch();
        Box(Shown(s, "Lid"), -20, -15, 30, 20, 15, 32, "live closed + explode");
        Assert.Equal("-90 deg", s.Doc.Features.OfType<JointFeature>().Single().Rotation.Text);
        live.ClearLive();
    });

    [Test]
    public static void ExplodeStepTurnsItsComponentsAsAGroupAndCarriesSubComponents() => Kernels.ForEach((s, _) =>
    {
        Part(s, "Plate", 0, 0, 0, 40, 20, 2);
        Part(s, "Pin", 15, 0, 2, 2, 2, 6);
        // Both turn 90° about +Z through the centre of their joint outline: the pin stays on its spot of the plate.
        Kernels.Ok(s.Call("assembly.explode_step", new { Components = new List<string> { "Plate", "Pin" }, Direction = "+Z", Distance = "10 mm", Rotation = "90 deg", Axis = "+Z", Show = true }), s);
        var plate = Shown(s, "Plate"); var pin = Shown(s, "Pin");
        Box(plate, -10, -20, 10, 10, 20, 12, "plate turned about the group centre");
        Box(pin, -1, 14, 12, 1, 16, 18, "pin turned with the plate");
        // A sub-component rides on its parent's explode and adds its own.
        Kernels.Ok(s.Call("assembly.explode_reset", new { Clear = true }), s);
        Kernels.Ok(s.Call("feature.box", new Dictionary<string, object?> { ["center_x"] = "-30 mm", ["length"] = "4 mm", ["width"] = "4 mm", ["height"] = "4 mm", ["name"] = "Nut box" }), s);
        Kernels.Ok(s.Call("component.from_bodies", new Dictionary<string, object?> { ["name"] = "Nut", ["bodies"] = new List<string> { "Nut box" }, ["parent"] = "Plate" }), s);
        Assert.Equal(AssemblySolver.FindComponent(s.Doc, "Plate")!.Id, AssemblySolver.FindComponent(s.Doc, "Nut")!.ParentId);
        var nut0 = Model(s, "Nut");
        Kernels.Ok(s.Call("assembly.explode_step", new { Components = new List<string> { "Plate" }, Direction = "+X", Distance = "5 mm" }), s);
        Kernels.Ok(s.Call("assembly.explode_step", new { Components = new List<string> { "Nut" }, Direction = "-Z", Distance = "7 mm", Show = true }), s);
        Box(Shown(s, "Nut"), nut0.Min.X + 5, nut0.Min.Y, nut0.Min.Z - 7, nut0.Max.X + 5, nut0.Max.Y, nut0.Max.Z - 7, "nut = plate move + own move");
        // A step naming a parent and its child moves the child once.
        Kernels.Ok(s.Call("assembly.explode_step", new { Components = new List<string> { "Plate", "Nut" }, Direction = "+Y", Distance = "3 mm", Show = true }), s);
        Box(Shown(s, "Nut"), nut0.Min.X + 5, nut0.Min.Y + 3, nut0.Min.Z - 7, nut0.Max.X + 5, nut0.Max.Y + 3, nut0.Max.Z - 7, "child moved once with its parent");
    });

    [Test]
    public static void OriginSpecsSnapsAndDriveUnits() => Kernels.ForEach((s, _) =>
    {
        Part(s, "Rail", 0, 0, 0, 60, 10, 10, grounded: true);
        Part(s, "Car", 0, 40, 0, 10, 10, 10);
        // Edge snaps: the car's bottom-left edge start meets the rail's top-back edge end.
        var j = Joint(s, new() { ["name"] = "Car slide", ["type"] = "Cylindrical", ["component1"] = "Car", ["origin1"] = "edge -Z -X start", ["component2"] = "Rail", ["origin2"] = "edge +Z +Y end" });
        Healthy(j);
        Assert.Equal(JointSnap.Start, j.Snap1); Assert.Equal(JointSnap.End, j.Snap2);
        Assert.Equal("", j.Component1);   // implied by the picked edge
        // Car edge (x = −5, z = 0) runs along Y: start at y = 35; rail edge (y = 5, z = 10) runs along X: end at x = 30.
        // Both edges are axes: Z lines up (edge directions +Y and +X), so the car turns −90° about Z… check one corner.
        var corner = Ctx(s).ComponentToWorld(AssemblySolver.FindComponent(s.Doc, "Car")!.Id).TransformPoint(new Vec3d(-5, 35, 0));
        Assert.Near(0, Vec3d.Distance(corner, new Vec3d(30, 5, 10)), 1e-6, $"snapped corner at {corner}");
        // Drive values pick the degree of freedom from their unit.
        Kernels.Ok(s.Call("assembly.drive_joint", new { Joint = "Car slide", Value = "-12 mm" }), s);
        Kernels.Ok(s.Call("assembly.drive_joint", new { Joint = "Car slide", Value = "30 deg" }), s);
        var solved = s.State.Joints.Single(x => x.Id == j.Id);
        Assert.Near(-12, solved.Values.Slide, 1e-9); Assert.Near(MathX.Rad(30), solved.Values.Rotation, 1e-9);
        Assert.Equal(OpStatus.Cancelled, s.Call("assembly.drive_joint", new { Joint = "Car slide", Value = "3 kg" }));
        // A point origin (component coordinates) and an origin axis.
        Kernels.Ok(s.Call("timeline.delete_feature", new { Feature = "Car slide" }), s);
        var p = Joint(s, new() { ["name"] = "Car point", ["component1"] = "Car", ["origin1"] = "point 0 40 0", ["component2"] = "Rail", ["origin2"] = "z" });
        Healthy(p);
        Box(Model(s, "Car"), -5, -5, 0, 5, 5, 10, "car centre moved to the rail origin");
        Assert.Equal(OpStatus.Cancelled, s.Call("assembly.joint", new Dictionary<string, object?> { ["component1"] = "Car", ["origin1"] = "face +W", ["component2"] = "Rail", ["origin2"] = "z" }));
    });

    [Test]
    public static void AutoExplodeSeparatesAStackWithoutOverlaps() => Kernels.ForEach((s, _) =>
    {
        Part(s, "Base", 0, 0, 0, 40, 40, 10, grounded: true);
        Part(s, "Middle", 0, 0, 10, 30, 30, 5);
        Part(s, "Top", 0, 0, 15, 20, 20, 5);
        Part(s, "Cap", 0, 0, 20, 6, 6, 3);
        Kernels.Ok(s.Call("assembly.auto_explode"), s);
        var steps = s.Doc.Explode!.Steps;
        Assert.Equal(3, steps.Count);
        Assert.True(steps.All(st => Math.Abs(st.Direction.Z) > 0.999), "along the stacking axis");
        // Disassembly order: the outermost part first.
        Assert.Equal("Cap", s.Doc.FindComponent(steps[0].Components[0])!.Name);
        Assert.Near(1, s.Doc.Explode.Amount, 1e-12);
        var names = new[] { "Base", "Middle", "Top", "Cap" };
        var boxes = names.Select(n => Shown(s, n)).ToList();
        for (int i = 0; i < boxes.Count; i++)
            for (int k = i + 1; k < boxes.Count; k++)
                Assert.False(boxes[i].Overlaps(boxes[k], -1e-6), $"{names[i]} and {names[k]} overlap after auto explode");
        Box(boxes[0], -20, -20, 0, 20, 20, 10, "base stays");
        Assert.True(boxes[1].Min.Z > 10 + 1e-3 && boxes[2].Min.Z > boxes[1].Max.Z && boxes[3].Min.Z > boxes[2].Max.Z, "stacked upwards in order");
        Assert.True(s.UndoStep());
        Assert.True(s.Doc.Explode == null || s.Doc.Explode.Steps.Count == 0, "undo removes the auto explode");
    });

    [Test]
    public static void AutoExplodeLiftsPartsOutOfAnOpenBox() => Kernels.ForEach((s, _) =>
    {
        Kernels.Ok(s.Call("feature.box", new Dictionary<string, object?> { ["length"] = "60 mm", ["width"] = "40 mm", ["height"] = "20 mm", ["name"] = "Housing box" }), s);
        Kernels.Ok(s.Call("select.faces", new { Body = s.State.Bodies[0].Key, Normal = "+Z" }), s);
        Kernels.Ok(s.Call("feature.shell", new Dictionary<string, object?> { ["thickness"] = "2 mm" }), s);
        Kernels.Ok(s.Call("component.from_bodies", new Dictionary<string, object?> { ["name"] = "Housing", ["bodies"] = new List<string> { "Housing box" } }), s);
        Part(s, "Board", 0, 0, 5, 50, 30, 1.6);
        Part(s, "Lid", 0, 0, 20, 60, 40, 2);
        Kernels.Ok(s.Call("assembly.auto_explode", new { Levels = "All" }), s);
        var board = Shown(s, "Board"); var lid = Shown(s, "Lid"); var housing = Shown(s, "Housing");
        Assert.True(board.Min.Z > housing.Max.Z, $"the board comes out of the open top (board {board.Min.Z:F2}, housing top {housing.Max.Z:F2})");
        Assert.True(lid.Min.Z > board.Max.Z, "the lid goes above the board");
        Assert.False(board.Overlaps(lid, -1e-6) || board.Overlaps(housing, -1e-6) || lid.Overlaps(housing, -1e-6), "no overlaps");
    });

    [Test]
    public static void SampleAirplaneBuildsAndAutoExplodes()
    {
        // The shipped sample: every feature and joint healthy, the stored explode moves parts, and auto explode takes the
        // airplane apart: every part that sits in or against another gets a step and moves; the grounded fuselage stays.
        var dir = AppContext.BaseDirectory;
        string? path = null;
        for (var d = new DirectoryInfo(dir); d != null && path == null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "samples", "airplane.apxs"))) path = Path.Combine(d.FullName, "samples", "airplane.apxs");
        Assert.NotNull(path, "samples/airplane.apxs not found");
        var (name, create) = Kernels.All().Last();   // OpenCascade when available
        using var s = new CadSession(create());
        var output = new TarazedCad.Core.Scripting.ConsoleInterpreter(s).ExecuteScript(File.ReadAllText(path!));
        Assert.False(output.Contains("Error"), output);
        Assert.Empty(s.Doc.Features.Where(f => f.Health is FeatureHealth.Error or FeatureHealth.Warning).Select(f => $"{f.Name}: {f.HealthMessage}"));
        Assert.Equal(6, s.State.Joints.Count);
        Assert.Equal(6, s.Doc.Explode!.Steps.Count);
        var propModel = Model(s, "Propeller");
        Assert.True(Shown(s, "Propeller").Max.X < propModel.Min.X - 20, $"[{name}] the stored explode pulls the propeller off the nose");
        Assert.True(Shown(s, "Wing").Max.Z < Model(s, "Wing").Min.Z - 20, $"[{name}] the stored explode drops the wing");
        Kernels.Ok(s.Call("assembly.auto_explode"), s);
        var steps = s.Doc.Explode.Steps;
        var stepped = steps.SelectMany(st => st.Components).Select(c => s.Doc.FindComponent(c)!.Name).Distinct().ToList();
        // (The propeller touches nothing it has to clear, so auto explode leaves it on the nose.)
        foreach (var n in new[] { "Canopy", "Wing", "Tail", "Rudder", "Landing Gear" })
            Assert.True(stepped.Contains(n), $"[{name}] auto explode gives {n} a step (it stepped: {string.Join(", ", stepped)})");
        foreach (var n in stepped)
        {
            var m = Model(s, n); var shown = Shown(s, n);
            Assert.True(Vec3d.Distance(m.Min, shown.Min) > 1, $"[{name}] {n} moves in the auto explode");
        }
        var fuselage = Model(s, "Fuselage");
        Assert.Near(0, Vec3d.Distance(fuselage.Min, Shown(s, "Fuselage").Min), 1e-9, $"[{name}] the grounded fuselage stays");
    }

    [Test]
    public static void ComponentFromBodiesKeepsPlacementAndUndo() => Kernels.ForEach((s, _) =>
    {
        Kernels.Ok(s.Call("feature.box", new Dictionary<string, object?> { ["center_x"] = "15 mm", ["name"] = "Block" }), s);
        var key = s.State.Bodies[0].Key;
        var before = Ctx(s).WorldBounds(s.State.Bodies[0]);
        Kernels.Ok(s.Call("component.from_bodies", new Dictionary<string, object?> { ["name"] = "Part", ["bodies"] = new List<string> { "Block" } }), s);
        var c = AssemblySolver.FindComponent(s.Doc, "Part")!;
        Assert.Equal(c.Id, s.State.Body(key)!.ComponentId);
        var after = Ctx(s).WorldBounds(s.State.Body(key)!);
        Assert.Near(0, Vec3d.Distance(before.Min, after.Min) + Vec3d.Distance(before.Max, after.Max), 1e-6, "body stays in place");
        Kernels.Ok(s.Call("component.move", new { Component = c.Id, X = 0.0, Y = 0.0, Z = 7.0 }), s);
        Assert.Near(before.Min.Z + 7, Ctx(s).WorldBounds(s.State.Body(key)!).Min.Z, 1e-6, "the component carries the body");
        s.UndoStep(); s.UndoStep();
        Assert.Equal("root", s.State.Body(key)!.ComponentId);
        Assert.Null(AssemblySolver.FindComponent(s.Doc, "Part"));
    });
}
