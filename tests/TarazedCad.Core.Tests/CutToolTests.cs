using TarazedCad.Core.Eval;
using TarazedCad.Core.Features;
using TarazedCad.Core.Session;
using TarazedCad.Kernel;
using TarazedCad.Testing;

/// <summary>
/// The tool of a Cut or an Intersect. It is not in the result, so the evaluation notes it (EvalState.Tools) for the
/// feature's dialog to draw see-through while it is open. One place does this for every feature with an Operation
/// (EvalContext.ApplyOperation): the primitives, a hollow cylinder with its inner walls as one tool, a polyhedron,
/// an extrusion, a routed pipe.
/// </summary>
public static class CutToolTests
{
    private static Dictionary<string, object?> D(params (string Key, object? Value)[] kv) => kv.ToDictionary(x => x.Key, x => x.Value);

    [Test]
    public static void ACutOrIntersectNotesItsWholeToolAndTheOtherOperationsNone() => Kernels.ForEach((s, _) =>
    {
        bool exact = (s.Kernel.Capabilities & KernelCaps.ExactBrep) != 0;
        double tol = exact ? 1e-7 : 2e-2;
        (string Op, (string, object?)[] Args)[] makes =
        {
            ("feature.box", new (string, object?)[] { ("length", "20 mm"), ("width", "20 mm"), ("height", "30 mm") }),
            ("feature.cylinder", new (string, object?)[] { ("diameter", "20 mm"), ("height", "30 mm") }),
            ("feature.cylinder", new (string, object?)[] { ("diameter", "60 mm"), ("height", "30 mm"), ("hollow", true), ("wall_thickness", "3 mm"), ("inner_walls", "4 2") }),
            ("feature.sphere", new (string, object?)[] { ("diameter", "30 mm") }),
            ("feature.cone", new (string, object?)[] { ("base_diameter", "30 mm"), ("top_diameter", "10 mm"), ("height", "30 mm") }),
            ("feature.polyhedron", new (string, object?)[] { ("faces", 8), ("size", "30 mm") }),
            ("feature.route_pipe", new (string, object?)[] { ("points", "-30 0 10\n0 0 10\n0 30 10"), ("section", "Round"), ("size", "8 mm") }),
        };
        foreach (var (op, args) in makes)
        {
            string what = op + (args.Any(a => a.Item1 == "hollow") ? " (hollow, an inner wall)" : "");
            // The tool on its own: what the feature makes as a new body in an empty design.
            s.New();
            Kernels.Ok(s.Call(op, D(args.Append(("operation", "NewBody")).ToArray())), s);
            Assert.Equal(FeatureHealth.Ok, s.Doc.Features.Last().Health, $"{what}: {s.Doc.Features.Last().HealthMessage}");
            Assert.Equal(0, s.State.Tools.Count, $"{what}: a new body is in the result, there is no tool to show");
            double whole = Kernels.Volume(s);

            foreach (var operation in new[] { "Cut", "Intersect", "Join" })
            {
                s.New();
                Kernels.Ok(s.Call("feature.box", D(("length", "80 mm"), ("width", "80 mm"), ("height", "20 mm"))), s);
                double plate = Kernels.Volume(s);
                Kernels.Ok(s.Call(op, D(args.Append(("operation", operation)).ToArray())), s);
                var f = s.Doc.Features.Last();
                Assert.True(f.Health != FeatureHealth.Error, $"{what}, {operation}: {f.HealthMessage}");
                if (operation == "Join") { Assert.Equal(0, s.State.Tools.Count, $"{what}, Join: the tool is in the result"); continue; }
                Assert.Equal(1, s.State.Tools.Count, $"{what}, {operation}: its tool is noted, as one");
                var tool = s.State.Tools[0];
                Assert.Equal(f.Id, tool.FeatureId);
                Assert.Equal(operation, tool.Operation.ToString());
                // The whole tool, also the part of it outside the plate (which the result has nothing of).
                Assert.RelNear(whole, s.Kernel.MassProperties(tool.Shape).Volume, tol, $"{what}, {operation}: the tool is the whole shape");
                Assert.True(Math.Abs(Kernels.Volume(s) - plate) > 1, $"{what}, {operation}: and the plate was changed by it");
                var mesh = tool.Mesh(s.Kernel, s.Evaluator.Tessellation);
                Assert.True(mesh.TriangleCount > 0 && ReferenceEquals(mesh, tool.Mesh(s.Kernel, s.Evaluator.Tessellation)), $"{what}: its mesh is made once");
                // The feature after it starts with none: each state has its own feature's tools.
                Kernels.Ok(s.Call("feature.box", D(("length", "5 mm"), ("width", "5 mm"), ("height", "5 mm"), ("x", "100 mm"))), s);
                Assert.Equal(0, s.State.Tools.Count, $"{what}: the next feature's state carries no tool");
                Assert.Equal(1, s.Result!.Before[s.Doc.Features.Last().Id].Tools.Count, "the cut's own state still has it");
            }
        }

        // A sketched profile extruded as a Cut: the tool is the whole extrusion (30 high), the plate loses 20 of it.
        s.New();
        Kernels.Ok(s.Call("feature.box", D(("length", "80 mm"), ("width", "80 mm"), ("height", "20 mm"))), s);
        Kernels.Ok(s.Call("sketch.create", new { Plane = "XY" }), s);
        Kernels.Ok(s.Call("sketch.rectangle", new { X1 = 0.0, Y1 = 0.0, X2 = 20.0, Y2 = 20.0 }), s);
        var sketchId = s.ActiveSketchId!;
        Kernels.Ok(s.Call("sketch.finish"), s);
        Kernels.Ok(s.Call("select.item", new { Kind = "Profile", Key = sketchId, Index = 0 }), s);
        Kernels.Ok(s.Call("feature.extrude", D(("distance", "30 mm"), ("operation", "Cut"))), s);
        Assert.Equal(FeatureHealth.Ok, s.Doc.Features.Last().Health, s.Doc.Features.Last().HealthMessage);
        Assert.Equal(1, s.State.Tools.Count, "an extruded cut notes its tool");
        Assert.RelNear(20 * 20 * 30, s.Kernel.MassProperties(s.State.Tools[0].Shape).Volume, tol, "the whole extrusion");
        Assert.RelNear(80 * 80 * 20 - 20 * 20 * 20, Kernels.Volume(s), tol, "the plate less what was inside it");
    });
}
