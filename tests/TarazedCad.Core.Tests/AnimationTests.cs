using System.Diagnostics;
using TarazedCad.Core.Assemble;
using TarazedCad.Core.Data;
using TarazedCad.Core.Features;
using TarazedCad.Core.Ops;
using TarazedCad.Core.RenderBridge;
using TarazedCad.Core.Session;
using TarazedCad.Imaging.Video;
using TarazedCad.Kernel;
using TarazedCad.Mathematics;
using TarazedCad.Rendering;
using TarazedCad.Testing;

/// <summary>Animation export: frame states, cameras, poses, document state, the operator and the CLI.</summary>
public static class AnimationTests
{
    private static string TempDir()
    {
        var d = Path.Combine(Path.GetTempPath(), "tarazedcad-anim-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(d);
        return d;
    }

    private static void Box(CadSession s, string name, double cx, double cy, double z0, double l, double w, double h)
    {
        var plane = "XY";
        if (Math.Abs(z0) > 1e-12)
        {
            Kernels.Ok(s.Call("feature.construction_plane", new Dictionary<string, object?> { ["mode"] = "Offset", ["reference"] = "XY", ["distance"] = $"{z0} mm", ["name"] = name + " plane" }), s);
            plane = s.Doc.Features.Last().Id;
        }
        Kernels.Ok(s.Call("feature.box", new Dictionary<string, object?>
        {
            ["plane"] = plane, ["center_x"] = $"{cx} mm", ["center_y"] = $"{cy} mm", ["length"] = $"{l} mm", ["width"] = $"{w} mm", ["height"] = $"{h} mm", ["name"] = name,
        }), s);
    }

    /// <summary>Housing (grounded), lid hinged on the back edge (−110°…0°), a part exploded up; explode shown at 100 %.</summary>
    private static void Assembly(CadSession s)
    {
        Box(s, "Housing", 0, 0, 0, 40, 30, 10);
        Box(s, "Lid", 0, 0, 10, 40, 30, 2);
        Box(s, "Chip", 5, 0, 12, 6, 6, 2);
        foreach (var n in new[] { "Housing", "Lid", "Chip" })
            Kernels.Ok(s.Call("component.from_bodies", new Dictionary<string, object?> { ["name"] = n, ["bodies"] = new List<string> { n } }), s);
        Kernels.Ok(s.Call("component.ground", new { Component = "Housing" }), s);
        Kernels.Ok(s.Call("assembly.joint", new Dictionary<string, object?>
        {
            ["name"] = "Lid hinge", ["type"] = "Revolute", ["component1"] = "Lid", ["origin1"] = "edge -Z +Y", ["component2"] = "Housing", ["origin2"] = "edge +Z +Y",
            ["min"] = "-110 deg", ["max"] = "0 deg",
        }), s);
        Kernels.Ok(s.Call("assembly.explode_step", new { Components = new List<string> { "Lid" }, Direction = "+Z", Distance = "30 mm" }), s);
        Kernels.Ok(s.Call("assembly.explode_step", new { Components = new List<string> { "Chip" }, Direction = "+X", Distance = "20 mm" }), s);
        Kernels.Ok(s.Call("assembly.explode", new { Amount = "100%" }), s);
    }

    private static string BodyKey(CadSession s, string name) => s.State.Bodies.Single(b => (s.Doc.Bodies.TryGetValue(b.Key, out var m) && m.Name == name) || b.DefaultName == name
        || s.Doc.FindFeature(b.CreatedBy)?.Name == name).Key;

    private static string Snapshot(CadSession s) => TarazedCad.Core.Serialization.Json.Serialize(s.Doc, compact: true);

    private static double Azimuth(Vec3d p, Vec3d c) => Math.Atan2(p.Y - c.Y, p.X - c.X);

    [Test]
    public static void TurntableOrbitsAtFixedDistanceAndLoops() => Kernels.ForEach((s, _) =>
    {
        Box(s, "Block", 0, 0, 0, 40, 20, 10);
        const int n = 8;
        var plan = AnimationPlan.Create(s, new AnimationOptions { Kind = AnimationKind.Turntable, Frames = n, Width = 32, Height = 24, Samples = 1, ElevationDegrees = 30 });
        Assert.Equal(n, plan.FrameCount);
        Assert.False(plan.MovesParts);
        var c = plan.LayoutBounds.Center;
        var d0 = Vec3d.Distance(plan.Camera(0).Position, c);
        double step = 2 * Math.PI / n;
        for (int i = 0; i < n; i++)
        {
            var cam = plan.Camera(i);
            Assert.Near(d0, Vec3d.Distance(cam.Position, c), 1e-6, $"distance frame {i}");
            Assert.True(cam.Target.ApproxEquals(c, 1e-9), "looks at the centre");
            Assert.Near(MathX.Rad(30), Math.Asin((cam.Position.Z - c.Z) / d0), 1e-9, "elevation");
            // The model turns counter-clockwise, so the camera's azimuth falls by 360°/N each frame — and from the last
            // frame on to frame 0 (frame N = frame 0: a seamless loop).
            var next = plan.Camera((i + 1) % n);
            var dAz = Math.IEEERemainder(Azimuth(next.Position, c) - Azimuth(cam.Position, c), 2 * Math.PI);
            Assert.Near(-step, dAz, 1e-9, $"azimuth step after frame {i}");
        }
        Assert.Near(2 * Math.PI * (n - 1) / n, plan.States[n - 1].TurnRadians, 1e-12);
        // An arc ends exactly on its last angle.
        var arc = AnimationPlan.Create(s, new AnimationOptions { Kind = AnimationKind.Turntable, Frames = 5, TurnDegrees = 90, Width = 32, Height = 24 });
        Assert.Near(MathX.Rad(90), arc.States[4].TurnRadians, 1e-12);
        // Orbiting the 3D view's camera keeps its framing at frame 0.
        var view = new RenderCamera { Position = new Vec3d(120, -80, 60), Target = new Vec3d(5, 2, 3), Up = Vec3d.UnitZ, FovY = 0.5 };
        var orbit = AnimationPlan.Create(s, new AnimationOptions { Kind = AnimationKind.Turntable, Frames = 4, ViewCamera = view, Width = 32, Height = 24 });
        Assert.True(orbit.Camera(0).Position.ApproxEquals(view.Position, 1e-9) && orbit.Camera(0).Target.ApproxEquals(view.Target, 1e-9));
        Assert.Near(view.Position.Z, orbit.Camera(2).Position.Z, 1e-9, "orbit about the vertical axis");
        Assert.Near(0.5, orbit.Camera(3).FovY, 1e-12);
        // Frames differ, and a frame rendered twice is identical (the scene of frame i depends on i only).
        var tracer = new SequenceTracer(plan.Settings);
        var f0 = tracer.Render(plan.Scene(0), default);
        var f2 = tracer.Render(plan.Scene(2), default);
        var f0b = new SequenceTracer(plan.Settings).Render(plan.Scene(0), default);
        Assert.True(f0.Pixels.AsSpan().SequenceEqual(f0b.Pixels), "frame 0 is deterministic");
        Assert.False(f0.Pixels.AsSpan().SequenceEqual(f2.Pixels), "frames 0 and 2 differ");
        Assert.Equal(1, tracer.ModelBuilds);
    });

    [Test]
    public static void ExplodeFramesMatchAssemblyExplodeAndLeaveTheDocumentAlone() => Kernels.ForEach((s, _) =>
    {
        Assembly(s);
        var before = Snapshot(s);
        var plan = AnimationPlan.Create(s, new AnimationOptions { Kind = AnimationKind.Explode, Frames = 5, Hold = 0, Width = 32, Height = 24, Samples = 1 });
        Assert.Equal(before, Snapshot(s));
        Assert.True(plan.MovesParts);
        Assert.Near(0, plan.States[0].Explode!.Value, 1e-12);
        Assert.Near(0.5, plan.States[2].Explode!.Value, 1e-12);
        Assert.Near(1, plan.States[4].Explode!.Value, 1e-12);
        Assert.True(plan.States[1].Explode < 0.25, "eased start");
        string lid = BodyKey(s, "Lid"), chip = BodyKey(s, "Chip");
        var lidComp = s.State.Body(lid)!.ComponentId; var chipComp = s.State.Body(chip)!.ComponentId;
        // The same placements assembly.explode gives at 0 %, 50 % and 100 %.
        foreach (var (frame, amount) in new[] { (0, "0%"), (2, "50%"), (4, "100%") })
        {
            Kernels.Ok(s.Call("assembly.explode", new { Amount = amount }), s);
            var pose = AssemblyPresentation.For(s).Pose(s);
            Assert.True(plan.BodyWorld(frame, lid)!.Value.ApproxEquals(pose.World(lidComp), 1e-9), $"lid at {amount}");
            Assert.True(plan.BodyWorld(frame, chip)!.Value.ApproxEquals(pose.World(chipComp), 1e-9), $"chip at {amount}");
        }
        Assert.Near(30, plan.BodyWorld(4, lid)!.Value.Translation.Z - plan.BodyWorld(0, lid)!.Value.Translation.Z, 1e-9);
        while (Snapshot(s) != before && s.UndoStep()) { }
        Assert.Equal(before, Snapshot(s));
        // The studio stays fitted to the whole motion; held and repeated poses keep the same transforms.
        Assert.True(plan.LayoutBounds.Max.Z >= 40 - 1e-6, "layout includes the lifted lid");
        var held = AnimationPlan.Create(s, new AnimationOptions { Kind = AnimationKind.Explode, Frames = 8, Hold = 3, Width = 32, Height = 24, Samples = 1 });
        Assert.True(held.States.Skip(4).All(x => x.Explode == 1), "held at 100 %");
        var tracer = new SequenceTracer(held.Settings);
        for (int i = 3; i < 8; i++) tracer.Render(held.Scene(i), default);
        Assert.Equal(2, tracer.ModelBuilds); // frame 3 (moving) and frame 4 (100 %); the held frames reuse it
        Assert.Equal(1, tracer.StudioBuilds);
        // Play back: out, hold, back without repeating frame 0.
        var loop = AnimationPlan.Create(s, new AnimationOptions { Kind = AnimationKind.Explode, Frames = 10, Hold = 2, Return = true, Ease = false, Width = 32, Height = 24 });
        var curve = loop.States.Select(x => Math.Round(x.Explode!.Value, 9)).ToArray();
        Assert.True(new[] { 0, 0.25, 0.5, 0.75, 1, 1, 1, 0.75, 0.5, 0.25 }.SequenceEqual(curve), "ping-pong curve: " + string.Join(", ", curve));
    });

    [Test]
    public static void JointMotionRunsBetweenTheLimits() => Kernels.ForEach((s, _) =>
    {
        Assembly(s);
        Kernels.Ok(s.Call("assembly.explode", new { Amount = "0%" }), s);
        var live = AssemblyPresentation.For(s);
        var before = Snapshot(s);
        var plan = AnimationPlan.Create(s, new AnimationOptions { Kind = AnimationKind.Joint, Source = "lid HINGE", Frames = 5, Hold = 0, Width = 32, Height = 24, Samples = 1 });
        Assert.Equal("joint Lid hinge", plan.SourceLabel);
        Assert.Near(MathX.Rad(-110), plan.States[0].JointValue!.Value, 1e-9);
        Assert.Near(0, plan.States[4].JointValue!.Value, 1e-9);
        string lid = BodyKey(s, "Lid");
        var lidComp = s.State.Body(lid)!.ComponentId;
        // Frame 0 = the lid driven to −110°, frame 4 = closed, as assembly.drive_joint places it.
        Kernels.Ok(s.Call("assembly.drive_joint", new { Joint = "Lid hinge", Value = "-110 deg" }), s);
        Assert.True(plan.BodyWorld(0, lid)!.Value.ApproxEquals(AssemblyPresentation.For(s).Pose(s).World(lidComp), 1e-6), "open at frame 0");
        Kernels.Ok(s.Call("assembly.drive_joint", new { Joint = "Lid hinge", Value = "0 deg" }), s);
        Assert.True(plan.BodyWorld(4, lid)!.Value.ApproxEquals(AssemblyPresentation.For(s).Pose(s).World(lidComp), 1e-6), "closed at frame 4");
        while (Snapshot(s) != before && s.UndoStep()) { }
        Assert.False(live.IsLive, "no live preview left behind");
        Assert.Throws<InvalidOperationException>(() => AnimationPlan.Create(s, new AnimationOptions { Kind = AnimationKind.Joint, Source = "nope" }));
    });

    [Test]
    public static void GltfAnimationPosesFramesWithoutStoringThePose()
    {
        using var s = new CadSession(KernelFactory.CreateMeshKernel());
        Kernels.Ok(s.Call("insert.file", new Dictionary<string, object?> { ["file_path"] = Path.Combine(AppContext.BaseDirectory, "Data", "features.glb") }), s);
        var f = s.Doc.Features.OfType<ImportFeature>().Single();
        var plan = AnimationPlan.Create(s, new AnimationOptions { Kind = AnimationKind.Gltf, Source = "Bend", Frames = 3, Width = 32, Height = 24, Samples = 1 });
        Assert.True(plan.MovesParts);
        Assert.Near(1, plan.States[2].GltfTime!.Value, 1e-9);
        TarazedCad.Geometry.ShapeMesh Arm(int frame) => plan.Scene(frame).Instances.Single(i => i.Tag is TarazedCad.Core.Eval.EvalBody b && b.SourceName == "Arm").Mesh;
        Assert.True(Arm(0).Positions.Any(p => p.ApproxEquals(new Vec3d(20, -50, 0), 1e-4)), "rest pose at frame 0");
        Assert.True(Arm(2).Positions.Any(p => p.ApproxEquals(new Vec3d(10, -50, 10), 1e-4)), "bent at the end of the clip");
        Assert.Equal("", f.Animation);
        Assert.Equal(0.0, f.AnimationTime);
        Assert.Equal(3, AnimationPlan.Create(s, new AnimationOptions { Kind = AnimationKind.Gltf, Fps = 2 }).FrameCount); // 1 s clip at 2 fps, both ends
    }

    [Test]
    public static void RenderAnimationOperatorWritesFilesAndReportsTiming() => Kernels.ForEach((s, kernel) =>
    {
        Assembly(s);
        var dir = TempDir();
        try
        {
            var before = Snapshot(s);
            string report = "";
            s.Reported += (_, msg) => report = msg;
            var avi = Path.Combine(dir, "spin.avi");
            Kernels.Ok(s.Call("render.animation", new Dictionary<string, object?>
            {
                ["kind"] = "turntable", ["frames"] = 3, ["fps"] = 10.0, ["file_path"] = avi, ["width"] = 32, ["height"] = 24, ["samples"] = 1, ["elevation"] = 20.0,
            }), s);
            var info = AviInfo.Read(avi);
            Assert.Equal(3, info.Frames.Count);
            Assert.Equal((10u, 1u), (info.Rate, info.Scale));
            Assert.Equal((32u, 24u), (info.Width, info.Height));
            Assert.True(report.Contains("model BVH built 1×") && report.Contains("3 frames"), report);
            // Explode into a GIF and a PNG sequence; combined explode + turntable into an AVI.
            Kernels.Ok(s.Call("render.animation", new Dictionary<string, object?> { ["kind"] = "explode", ["frames"] = 4, ["hold"] = 1, ["file_path"] = Path.Combine(dir, "x.gif"), ["width"] = 32, ["height"] = 24, ["samples"] = 1 }), s);
            Assert.True(new FileInfo(Path.Combine(dir, "x.gif")).Length > 100);
            Kernels.Ok(s.Call("render.animation", new Dictionary<string, object?> { ["kind"] = "joint", ["frames"] = 3, ["file_path"] = Path.Combine(dir, "frames", "%03d.png"), ["width"] = 32, ["height"] = 24, ["samples"] = 1 }), s);
            Assert.True(File.Exists(Path.Combine(dir, "frames", "002.png")) && !File.Exists(Path.Combine(dir, "frames", "003.png")));
            Kernels.Ok(s.Call("render.animation", new Dictionary<string, object?> { ["kind"] = "explode+turntable", ["frames"] = 6, ["file_path"] = Path.Combine(dir, "both.avi"), ["width"] = 32, ["height"] = 24, ["samples"] = 1 }), s);
            Assert.Equal(6, AviInfo.Read(Path.Combine(dir, "both.avi")).Frames.Count);
            // Nothing in the design changed (explode amount, drives, settings).
            Assert.Equal(before, Snapshot(s));
            // Unsupported containers fail with advice.
            Assert.Equal(OpStatus.Cancelled, s.Call("render.animation", new Dictionary<string, object?> { ["file_path"] = Path.Combine(dir, "x.mp4") }));
            Assert.True(report.Contains(".avi") && report.Contains("re-encode"), report);
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    });

    [Test]
    public static void AnimationSetupDrivesTheOperatorDefaults()
    {
        using var s = new CadSession(KernelFactory.CreateMeshKernel());
        Box(s, "Block", 0, 0, 0, 30, 20, 10);
        Kernels.Ok(s.Call("render.animation_setup", new Dictionary<string, object?> { ["kind"] = "turntable", ["frames"] = 4, ["fps"] = 12.0, ["width"] = 24, ["height"] = 16, ["samples"] = 1, ["degrees"] = 90.0, ["format"] = "Gif" }), s);
        var a = s.Doc.Animation;
        Assert.Equal(AnimationKind.Turntable, a.Kind);
        Assert.Equal(4, a.Frames);
        Assert.Near(Math.PI / 2, a.Turn, 1e-12);
        Assert.Equal(AnimationFormat.Gif, a.Format);
        Assert.True(s.UndoStep(), "settings are undoable");
        Assert.Equal(120, s.Doc.Animation.Frames);
        Assert.True(s.RedoStep());
        var dir = TempDir();
        try
        {
            var gif = Path.Combine(dir, "turn.gif");
            Kernels.Ok(s.Call("render.animation", new Dictionary<string, object?> { ["file_path"] = gif }), s);
            var bytes = File.ReadAllBytes(gif);
            Assert.Equal((24, 16), (bytes[6] | bytes[7] << 8, bytes[8] | bytes[9] << 8));
            int frames = 0;
            for (int i = 0; i + 1 < bytes.Length; i++) if (bytes[i] == 0x21 && bytes[i + 1] == 0xF9 && i + 2 < bytes.Length && bytes[i + 2] == 4) frames++;
            Assert.Equal(4, frames);
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
        Assert.Equal(OpStatus.Cancelled, s.Call("render.animation_setup", new Dictionary<string, object?> { ["kind"] = "wobble" }));
    }

    /// <summary>The built app next to the test (same configuration), or null outside the repository.</summary>
    private static string? AppDll()
    {
        var dir = AppContext.BaseDirectory;
        while (dir != null && !File.Exists(Path.Combine(dir, "TarazedCad.sln"))) dir = Path.GetDirectoryName(dir);
        if (dir == null) return null;
        var config = AppContext.BaseDirectory.Contains($"{Path.DirectorySeparatorChar}Debug{Path.DirectorySeparatorChar}") ? "Debug" : "Release";
        var dll = Path.Combine(dir, "src", "TarazedCad.App", "bin", config, "net8.0", "TarazedCad.dll");
        return File.Exists(dll) ? dll : null;
    }

    [Test]
    public static void ExecRunsAfterTheScriptInBatchMode()
    {
        var app = AppDll();
        if (app == null) { Console.WriteLine("    (TarazedCad app not built; skipped)"); return; }
        var dir = TempDir();
        try
        {
            var script = Path.Combine(dir, "block.apxs");
            File.WriteAllText(script, "ops.feature.box(length=\"30 mm\", width=\"20 mm\", height=\"10 mm\", name=\"Block\")\n");
            var avi = Path.Combine(dir, "spin.avi");
            var saved = Path.Combine(dir, "out.apx");
            var psi = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            foreach (var a in new[] { app, "--kernel", "mesh", "--script", script,
                         "--exec", "param depth = 7 mm",
                         "--exec", $"ops.render.animation(kind=\"turntable\", frames=2, fps=5, width=16, height=12, samples=1, file_path=\"{avi.Replace("\\", "/")}\")",
                         "--save", saved })
                psi.ArgumentList.Add(a);
            using var p = Process.Start(psi)!;
            var stdout = p.StandardOutput.ReadToEndAsync();
            var stderr = p.StandardError.ReadToEndAsync();
            Assert.True(p.WaitForExit(180_000), "app timed out");
            Assert.Equal(0, p.ExitCode, $"exit code; stdout: {stdout.Result} stderr: {stderr.Result}");
            // The --exec lines ran after the script (the box exists to be rendered) and before --save.
            Assert.Equal(2, AviInfo.Read(avi).Frames.Count);
            using var check = new CadSession(KernelFactory.CreateMeshKernel());
            check.Open(saved);
            Assert.True(check.Doc.Parameters.Any(x => x.Name == "depth"), "param from --exec saved");
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }
}
