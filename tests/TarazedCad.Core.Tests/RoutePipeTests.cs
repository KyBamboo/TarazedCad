using TarazedCad.Core.Eval;
using TarazedCad.Core.Features;
using TarazedCad.Core.Session;
using TarazedCad.Kernel;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>
/// Route Pipe: a pipe of round or many-sided section along a list of points in space, added or cut. The volumes
/// are against Pappus: a section carried along a line with no corners, square to it, sweeps its own area times the
/// line's length, whatever the line does in space.
/// </summary>
public static class RoutePipeTests
{
    private static RoutePipeFeature Pipe(CadSession s, string points, string operation = "NewBody", string section = "Round", string size = "6 mm", bool keepGirth = true, string bend = "0 mm")
    {
        Kernels.Ok(s.Call("feature.route_pipe", new Dictionary<string, object?> { ["points"] = points, ["operation"] = operation, ["section"] = section, ["size"] = size, ["keep_girth"] = keepGirth, ["bend_radius"] = bend }), s);
        return s.Doc.Features.OfType<RoutePipeFeature>().Last();
    }

    private static double Length(string points, double size, bool keepGirth = true, double bend = 0) =>
        RoutePipeFeature.Route(RoutePipeFeature.Parse(points), size, keepGirth, Math.Max(bend, 0.75 * size)).Sum(p => p.Length);

    [Test]
    public static void AStraightRunIsACylinder()
    {
        Kernels.ForEach((s, name) =>
        {
            var f = Pipe(s, "0 0 0\n10 20 30");
            Assert.Equal(FeatureHealth.Ok, f.Health, f.HealthMessage);
            Assert.RelNear(Math.PI * 9 * Math.Sqrt(1400), Kernels.Volume(s), name != "mesh" ? 1e-6 : 0.02);
        });
    }

    /// <summary>Up, a corner, along: with Keep Girth the corner is a bend of three quarters of the size, and the pipe is its section times its length.</summary>
    [Test]
    public static void ACornerIsRoundedAndThePipeKeepsItsSize()
    {
        string route = "0 0 0\n0 0 40\n30 0 40";
        double length = (40 - 4.5) + (30 - 4.5) + 4.5 * Math.PI / 2;
        Assert.Near(length, Length(route, 6), 1e-9, "the middle line's length");
        Kernels.ForEach((s, name) =>
        {
            var f = Pipe(s, route);
            Assert.Equal(FeatureHealth.Ok, f.Health, f.HealthMessage);
            Assert.RelNear(Math.PI * 9 * length, Kernels.Volume(s), name != "mesh" ? 1e-5 : 0.02, "round");
        });
        Kernels.ForEach((s, name) =>
        {
            // A square of 6 across its corners has an area of 18; a bend asked for at 10 is 10.
            var f = Pipe(s, route, section: "Square", bend: "10 mm");
            Assert.Equal(FeatureHealth.Ok, f.Health, f.HealthMessage);
            Assert.RelNear(18 * ((40 - 10) + (30 - 10) + 10 * Math.PI / 2), Kernels.Volume(s), name != "mesh" ? 1e-5 : 0.02, "square");
        });
    }

    /// <summary>Out of one plane: up, then three tangent arcs that climb and turn. No corner anywhere, so again area times length.</summary>
    [Test]
    public static void ARouteThroughSpaceWithTangentArcs()
    {
        string route = "0 0 0\n0 0 30\n20 0 50 tangent\n50 25 60 tangent\n80 25 70 tangent";
        var pieces = RoutePipeFeature.Route(RoutePipeFeature.Parse(route), 6, true, 4.5);
        Assert.Equal(4, pieces.Count, "one straight run and three arcs");
        for (int i = 0; i + 1 < pieces.Count; i++)
            Assert.True(Vec3d.Distance(pieces[i].EndWay, pieces[i + 1].StartWay) < 1e-9, $"pieces {i + 1} and {i + 2} run into each other");
        double length = pieces.Sum(p => p.Length);
        Kernels.ForEach((s, name) =>
        {
            var f = Pipe(s, route, section: "Pentagon");
            Assert.Equal(FeatureHealth.Ok, f.Health, f.HealthMessage);
            Assert.RelNear(2.5 * 9 * Math.Sin(2 * Math.PI / 5) * length, Kernels.Volume(s), name != "mesh" ? 1e-5 : 0.03);
        });
    }

    /// <summary>An arc given by its height and the angle it is turned to: at 0 it bows up, at 90 a quarter turn on.</summary>
    [Test]
    public static void AnArcByItsHeightAndAngle()
    {
        var up = RoutePipeFeature.Route(RoutePipeFeature.Parse("0 0 0\n20 0 0 arc 10 0"), 2, true, 2)[0];
        Assert.Near(10, up.Radius, 1e-9, "a half circle on a chord of 20");
        Assert.True(Vec3d.Distance(up.Centre, new Vec3d(10, 0, 0)) < 1e-9 && Vec3d.Distance(up.StartWay, Vec3d.UnitZ) < 1e-9, "it leaves upwards");
        var side = RoutePipeFeature.Route(RoutePipeFeature.Parse("0 0 0\n20 0 0 arc 10 90"), 2, true, 2)[0];
        Assert.True(Vec3d.Distance(side.StartWay, -Vec3d.UnitY) < 1e-9, "a quarter turn on, anticlockwise looking along the line: it leaves towards -Y");
        Kernels.ForEach((s, name) =>
        {
            var f = Pipe(s, "0 0 0\n20 0 0 arc 10 0", size: "2 mm");
            Assert.Equal(FeatureHealth.Ok, f.Health, f.HealthMessage);
            Assert.RelNear(Math.PI * 1 * Math.PI * 10, Kernels.Volume(s), name != "mesh" ? 1e-5 : 0.03);
        });
    }

    /// <summary>Keep Girth off: a size at each point, the pipe tapering between them (a cone's frustum), corners left sharp.</summary>
    [Test]
    public static void WithoutKeepGirthThePipeTapers()
    {
        Kernels.ForEach((s, name) =>
        {
            var f = Pipe(s, "0 0 0 size 6\n0 0 30 size 10", keepGirth: false);
            Assert.Equal(FeatureHealth.Ok, f.Health, f.HealthMessage);
            Assert.RelNear(Math.PI * 30 / 3 * (9 + 15 + 25), Kernels.Volume(s), name != "mesh" ? 1e-5 : 0.02);
        });
    }

    /// <summary>
    /// The pipe cut through two blocks standing apart, one of them hidden when the pipe is made: the hidden one is
    /// left whole, then and after it is shown again and everything is worked out afresh.
    /// </summary>
    [Test]
    public static void AHiddenBodyIsLeftAlone()
    {
        Kernels.ForEach((s, name) =>
        {
            foreach (var (x, label) in new[] { (0.0, "Near"), (50.0, "Far") })
                Kernels.Ok(s.Call("feature.box", new Dictionary<string, object?> { ["x"] = $"{x} mm", ["length"] = "20 mm", ["width"] = "20 mm", ["height"] = "20 mm", ["name"] = label }), s);
            double both = Kernels.Volume(s);
            Assert.RelNear(16000, both, name != "mesh" ? 1e-9 : 1e-3, "two blocks");
            var far = s.State.Bodies.First(b => s.Kernel.Bounds(b.Shape!).Center.X > 25);
            s.Doc.Meta(far.Key).Visible = false;
            var f = Pipe(s, "-20 0 10\n80 0 10", operation: "Cut");
            Assert.Equal(FeatureHealth.Ok, f.Health, f.HealthMessage);
            double hole = Math.PI * 9 * 20;
            Assert.RelNear(both - hole, Kernels.Volume(s), name != "mesh" ? 1e-6 : 0.01, "one block cut, the hidden one whole");
            s.Doc.Meta(far.Key).Visible = true;
            s.Recompute();
            Assert.RelNear(both - hole, Kernels.Volume(s), name != "mesh" ? 1e-6 : 0.01, "still whole after it is shown again");
            // Which body was hidden at OK is kept with the design: saved, opened again, worked out afresh, the far
            // block is still whole. (It was not kept at first; a design opened again went by what was hidden that day.)
            string path = Path.Combine(Path.GetTempPath(), $"route-{Guid.NewGuid():N}.apx");
            try
            {
                s.Save(path); s.Open(path); s.Recompute();
                Assert.True(s.Doc.Features.OfType<RoutePipeFeature>().Single().HiddenNoted, "the record came back with the file");
                Assert.RelNear(both - hole, Kernels.Volume(s), name != "mesh" ? 1e-6 : 0.01, "still whole after the design is saved and opened again");
            }
            finally { File.Delete(path); }
            // And with nothing hidden, a second pipe goes through both.
            var g = Pipe(s, "-20 5 4\n80 5 4", operation: "Cut", size: "2 mm");
            Assert.Equal(FeatureHealth.Ok, g.Health, g.HealthMessage);
            Assert.RelNear(both - hole - Math.PI * 1 * 40, Kernels.Volume(s), name != "mesh" ? 1e-6 : 0.01, "the second through both");
        });
    }

    /// <summary>
    /// What it is for: two shells one inside the other, and a pipe cut in one feature that punches through the
    /// outer shell, runs round between the two on an arc, and punches through the inner one a quarter of the way
    /// round. Both shells lose material and stay one body each, and every kernel takes the same amount away.
    /// </summary>
    [Test]
    public static void ThroughOneShellRoundBetweenAndThroughTheNext()
    {
        var taken = new Dictionary<string, double>();
        Kernels.ForEach((s, name) =>
        {
            // (Not the mesh kernel: it cannot subtract a pipe that ends in the open between two shells, "the
            // operands are too degenerate", and says so. It is the kernel of last resort, not the one a design uses.)
            if (name == "mesh") return;
            foreach (var (outside, inside) in new[] { (80, 72), (60, 54) })
            {
                Kernels.Ok(s.Call("feature.sphere", new Dictionary<string, object?> { ["diameter"] = $"{outside} mm" }), s);
                Kernels.Ok(s.Call("feature.sphere", new Dictionary<string, object?> { ["diameter"] = $"{inside} mm", ["operation"] = "Cut" }), s);
            }
            double before = Kernels.Volume(s);
            Assert.RelNear(4.0 / 3 * Math.PI * (64000 - 46656 + 27000 - 19683), before, 1e-6, "two shells");
            // In at (60, 0, 10) to the gap between the shells, a quarter of the way round in the gap, in through the inner shell.
            var f = Pipe(s, "60 0 10\n33 0 10\n0 33 10 arc 9.665 90\n0 20 10", operation: "Cut", size: "3 mm");
            Assert.Equal(FeatureHealth.Ok, f.Health, f.HealthMessage);
            Assert.Equal(2, s.State.Bodies.Count(b => b.Shape != null), "still two shells");
            taken[name] = before - Kernels.Volume(s);
            // Through 4 mm of the outer shell and 3 mm of the inner, give or take the shells' curve: about pi 1.5^2 7.
            Assert.True(taken[name] > 0.9 * Math.PI * 2.25 * 7 && taken[name] < 1.3 * Math.PI * 2.25 * 7, $"{name}: {taken[name]} mm3 taken");
        });
        foreach (var (name, volume) in taken)
            Assert.RelNear(taken.Values.First(), volume, 1e-4, $"{name} takes what {taken.Keys.First()} takes");
    }

    /// <summary>
    /// A corner where an arc meets a straight run, and one where two arcs meet out of each other's planes: with
    /// Keep Girth each is rounded with two arcs, and the whole middle line then runs on with no corner anywhere, so
    /// the pipe is again its section times its length.
    /// </summary>
    [Test]
    public static void ACornerAtAnArcIsRoundedToo()
    {
        foreach (string route in new[] { "0 0 0; 20 0 0 arc 5 0; 20 0 30", "0 0 0; 0 0 20; 25 0 30 arc 4 40; 40 20 30 arc -5 100; 40 20 60" })
        {
            var pieces = RoutePipeFeature.Route(RoutePipeFeature.Parse(route), 4, true, 4);
            for (int i = 0; i + 1 < pieces.Count; i++)
            {
                Assert.True(Vec3d.Distance(pieces[i].B, pieces[i + 1].A) < 1e-9, $"{route}: piece {i + 2} starts where piece {i + 1} ends");
                Assert.True(Vec3d.Distance(pieces[i].EndWay, pieces[i + 1].StartWay) < 1e-7, $"{route}: pieces {i + 1} and {i + 2} run into each other");
            }
            double length = pieces.Sum(x => x.Length);
            Kernels.ForEach((s, name) =>
            {
                var f = Pipe(s, route, size: "4 mm", bend: "4 mm");
                Assert.Equal(FeatureHealth.Ok, f.Health, f.HealthMessage);
                Assert.RelNear(Math.PI * 4 * length, Kernels.Volume(s), name != "mesh" ? 1e-5 : 0.03, route);
            });
        }
    }

    /// <summary>
    /// A twist at a point: a square pipe that turns 30 degrees over its first run and stays turned over the second.
    /// Its volume is the same as untwisted (the section turns about its own middle). Which way it turned is asked
    /// with a small ball put just inside where a corner of the square has to be at the far end, 30 degrees round
    /// from where it started, anticlockwise seen looking back down the pipe: what the pipe and the ball have in
    /// common is the ball. Turned the other way, or not carried into the second run, the ball would be outside.
    /// </summary>
    [Test]
    public static void ATwistAtAPoint()
    {
        Kernels.ForEach((s, name) =>
        {
            var f = Pipe(s, "0 0 0; 0 0 20 twist 30; 0 0 40", section: "Square");
            Assert.Equal(FeatureHealth.Ok, f.Health, f.HealthMessage);
            Assert.RelNear(18 * 40, Kernels.Volume(s), name != "mesh" ? 1e-5 : 0.03, "the volume");
            // An upright pipe's section starts with a corner towards +X.
            double a = 30 * Math.PI / 180;
            Kernels.Ok(s.Call("feature.sphere", new Dictionary<string, object?> { ["x"] = $"{2.7 * Math.Cos(a)} mm", ["y"] = $"{2.7 * Math.Sin(a)} mm", ["z"] = "39.6 mm", ["diameter"] = "0.2 mm", ["operation"] = "Intersect" }), s);
            Assert.RelNear(4.0 / 3 * Math.PI * 0.001, Kernels.Volume(s), name != "mesh" ? 1e-3 : 0.2, "the ball is inside the turned corner");
        });
    }

    [Test]
    public static void WhatCannotBeMadeIsSaid()
    {
        Kernels.ForEach((s, name) =>
        {
            s.Call("feature.route_pipe", new Dictionary<string, object?> { ["points"] = "0 0 0\n0 0 3\n3 0 3", ["operation"] = "NewBody" });
            var f = s.Doc.Features.OfType<RoutePipeFeature>().Last();
            Assert.Equal(FeatureHealth.Error, f.Health, "points too close for the bend");
            Assert.True(f.HealthMessage!.Contains("too close together"), f.HealthMessage);
        });
        Assert.True(Throws(() => RoutePipeFeature.Parse("0 0 0; 1 2")).Contains("point 2"), "a point that cannot be read is named");
        // One after another with semicolons, as the dialog's one line takes them, or one to a line: the same route.
        Assert.Equal(4, RoutePipeFeature.Parse("0 0 0; 0 0 30; 20 0 50 tangent; 50 0 50 arc 4 90 size 8").Count, "four points on one line");
        Assert.Equal("arc", RoutePipeFeature.Parse("0 0 0\n0,0,30\n50 0 50 arc 4 90")[2].Arrives, "and one to a line, with commas");
        Assert.True(Throws(() => RoutePipeFeature.Parse("0 0 0\n1 2 3 wiggly")).Contains("wiggly"), "a word that is not understood is named");
    }

    private static string Throws(Action what)
    {
        try { what(); } catch (FeatureException x) { return x.Message; }
        return "";
    }

    /// <summary>
    /// A pipe through the walls of an igloo (the author's Test.apx: a round post with an entrance, its top rounded into a
    /// dome, hollowed into shells) is made and cut by the Tarazed kernel alone, in a fraction of a second. It took 7 s
    /// while two things sent it to OpenCascade: the pipe's pieces could not be joined (it is now one sweep), and
    /// the dome's faces could not be cut at all, because the walk round such a face stopped at its pole. What is
    /// left of each body is what OpenCascade left of it then (435956.264, 258481.673 and 101508.077 mm³).
    /// </summary>
    [Test]
    public static void ThroughAnIgloosWallsByTheTarazedKernelAlone()
    {
        // A count is kept of what the Tarazed kernel did and what it handed over: from before the design is opened, so
        // the igloo itself (joined, rounded over, hollowed: the hollowing is where the dome's pole edge was left
        // behind, which the kernel's own check now refuses) counts as well as the pipe.
        long Handed() => TarazedCad.Kernel.Brep.KernelTally.Pending().Where(r => r.Outcome != TarazedCad.Kernel.Brep.KernelTally.ByTarazed).Sum(r => (long)r.Count);
        long before = Handed();
        using var s = new CadSession(KernelFactory.Create(KernelChoice.Auto, out _));
        s.Open(Path.Combine(AppContext.BaseDirectory, "Data", "igloo_route_pipe.apx"));
        var f = s.Doc.Features.OfType<RoutePipeFeature>().Single();
        Assert.Equal(FeatureHealth.Ok, f.Health, f.HealthMessage);
        Assert.Equal(before, Handed(), "the igloo and its pipe are made without OpenCascade");
        // And worked out again for a point moved.
        f.Points = f.Points.Replace("43 -12.5 50", "43 -12 50");
        s.Recompute();
        f.Points = f.Points.Replace("43 -12 50", "43 -12.5 50");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        s.Recompute();
        Assert.Equal(FeatureHealth.Ok, f.Health, f.HealthMessage);
        Assert.Equal(before, Handed(), "nothing is handed to OpenCascade");
        var volumes = s.State.Bodies.Select(b => s.Kernel.MassProperties(b.Shape!).Volume).OrderByDescending(v => v).ToList();
        Assert.Equal(3, volumes.Count, "three bodies");
        Assert.Near(435956.264, volumes[0], 0.05, "the outer shell");
        Assert.Near(258481.673, volumes[1], 0.05, "the inner shell");
        Assert.Near(101508.077, volumes[2], 0.05, "the core");
        Assert.True(clock.Elapsed.TotalSeconds < 3, $"and quickly: {clock.Elapsed.TotalMilliseconds:0} ms (7,000 by OpenCascade)");
    }

    /// <summary>
    /// A pipe made piece by piece (it changes size, so it is no one sweep): straight, a bend, a bend, and a straight
    /// that widens. The pieces stand end to end and are joined there by every kernel, the Tarazed kernel alone too,
    /// to the same body.
    /// </summary>
    [Test]
    public static void PiecesEndToEndAreJoinedByEveryKernel()
    {
        var volumes = new List<(string Kernel, double Volume)>();
        Kernels.ForEach((s, name) =>
        {
            if (name == "mesh") return;
            var f = Pipe(s, "0 0 0; 0 0 30; 20 0 50 tangent; 50 0 50 size 9", keepGirth: false);
            Assert.Equal(FeatureHealth.Ok, f.Health, $"[{name}] {f.HealthMessage}");
            volumes.Add((name, Kernels.Volume(s)));
        });
        // (With OpenCascade there, three kernels make it and are held against each other. Without it there is
        // the Tarazed kernel alone, so the body is also held against the figure the three agreed on, v155.)
        Assert.True(volumes.Count >= (Kernels.HasOpenCascade ? 2 : 1), "an exact kernel made it, and more than one where OpenCascade is there");
        foreach (var v in volumes) Assert.RelNear(volumes[0].Volume, v.Volume, 1e-6, $"{v.Kernel} against {volumes[0].Kernel}");
        foreach (var v in volumes) Assert.RelNear(3079.525272, v.Volume, 1e-6, $"{v.Kernel} against the figure the kernels agreed on");
    }

    /// <summary>
    /// A round pipe with sharp corners (Keep Girth off: a ball at each corner, where the pieces do not stand end to
    /// end) is made without OpenCascade, cutting and as a body of its own.
    /// </summary>
    [Test]
    public static void ARoundPipeWithSharpCornersWithoutOpenCascade()
    {
        long Handed() => TarazedCad.Kernel.Brep.KernelTally.Pending().Where(r => r.Outcome != TarazedCad.Kernel.Brep.KernelTally.ByTarazed).Sum(r => (long)r.Count);
        string Reasons() => string.Join("; ", TarazedCad.Kernel.Brep.KernelTally.Pending().Where(r => r.Outcome != TarazedCad.Kernel.Brep.KernelTally.ByTarazed).Select(r => $"{r.Count} {r.Operation}: {r.Reason}"));
        foreach (string operation in new[] { "NewBody", "Cut" })
        {
            using var s = new CadSession(KernelFactory.Create(KernelChoice.Auto, out _));
            Kernels.Ok(s.Call("feature.box", new Dictionary<string, object?> { ["length"] = "80 mm", ["width"] = "40 mm", ["height"] = "60 mm" }), s);
            long before = Handed();
            var f = Pipe(s, "0 0 -5; 0 0 30; 30 0 30; 30 10 50", operation: operation, keepGirth: false);
            Assert.Equal(FeatureHealth.Ok, f.Health, $"[{operation}] {f.HealthMessage}");
            Assert.Equal(before, Handed(), $"[{operation}] nothing is handed to OpenCascade ({Reasons()})");
        }
    }

    /// <summary>
    /// A tool nobody can find is no tool: every kind of feature has a button in the Design toolbar or an entry in a
    /// menu. (Route Pipe had neither from v124 to v127; it could only be made by a script.)
    /// </summary>
    [Test]
    public static void EveryFeatureCanBeReachedFromTheToolbarOrAMenu()
    {
        var reachable = new HashSet<string>(TarazedCad.Core.Registry.UiRegistry.Toolbar("Design").SelectMany(g => g.Operators));
        foreach (var id in TarazedCad.Core.Registry.UiRegistry.MenuIds)
            foreach (var item in TarazedCad.Core.Registry.UiRegistry.Menu(id)) if (item.OperatorId is { } op) reachable.Add(op);
        // (These six are made by a command of another name: New Component, Insert Hardware, Import, the KiCad board
        // import, Create Sketch and Insert Linked Model.)
        var byAnotherName = new[] { "feature.component_from_bodies", "feature.hardware", "feature.import", "feature.kicad_board", "feature.sketch", "feature.linked_model" };
        var missing = FeatureRegistry.All.Where(i => i.Type.Assembly == typeof(RoutePipeFeature).Assembly && !reachable.Contains(i.OperatorId) && !byAnotherName.Contains(i.OperatorId)).Select(i => i.OperatorId).ToList();
        Assert.True(missing.Count == 0, "no button or menu entry for: " + string.Join(", ", missing));
    }
}
