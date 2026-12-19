using TarazedCad.Core.Eval;
using TarazedCad.Core.Features;
using TarazedCad.Core.Rna;
using TarazedCad.Core.Scripting;
using TarazedCad.Core.Session;
using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>
/// The hollow Cylinder (a tube, a cup, a cover, a sealed can) and the inner walls of a hollow Cylinder or Dome, each
/// wall a body of its own, on every kernel and held to formulas: a wall is its cylinder less its hollow,
/// π(R²·h − r²·(h − ends)); a dome's wall is 2π/3·(R³ − r³).
/// </summary>
/// <remarks>
/// Tolerances. Exact kernels: the faces are planes, round cylinders and balls, so the volume is the formula's to
/// rounding (1e-7). Mesh kernel: facets within its 0.02 mm chord, 1e-2 of a thin wall's volume at these sizes.
/// </remarks>
public static class HollowCylinderTests
{
    private static Dictionary<string, object?> Args(params (string Key, object? Value)[] kv) => kv.ToDictionary(x => x.Key, x => x.Value);
    private static bool Exact(CadSession s) => (s.Kernel.Capabilities & KernelCaps.ExactBrep) != 0;
    private static double Tol(CadSession s) => Exact(s) ? 1e-7 : 1e-2;

    /// <summary>Volume by formula of a wall: outside radius, inside radius, height, and how much of the height its closed ends take.</summary>
    private static double Wall(double R, double r, double h, double ends) => Math.PI * (R * R * h - r * r * (h - ends));
    private static double DomeWall(double R, double r) => 2 * Math.PI / 3 * (R * R * R - r * r * r);

    /// <summary>Makes the feature (which must be sound) and gives the bodies it made, in order.</summary>
    private static List<EvalBody> Made(CadSession s, string op, params (string Key, object? Value)[] kv)
    {
        int before = s.State.Bodies.Count;
        Kernels.Ok(s.Call(op, Args(kv)), s);
        var f = s.Doc.Features.Last();
        Assert.Equal(FeatureHealth.Ok, f.Health, $"{f.Name}: {f.HealthMessage}");
        return s.State.Bodies.Where(b => b.CreatedBy == f.Id && b.Shape != null).ToList();
    }

    private static double Volume(CadSession s, EvalBody b) => s.Kernel.MassProperties(b.Shape!).Volume;

    private static void Sound(CadSession s, EvalBody b, string what)
    {
        Assert.True(s.Kernel.IsValid(b.Shape!, out var problem), $"{what}: {problem}");
        Assert.Equal(1, s.Kernel.Solids(b.Shape!).Count, $"{what}: one solid");
    }

    private static void Box(CadSession s, EvalBody b, Vec3d min, Vec3d max, string what)
    {
        var box = s.Kernel.Bounds(b.Shape!);
        // (The mesh kernel's round faces are facets: their corners are on the circle, the box of them a little inside it.)
        double tol = Exact(s) ? 1e-4 : 0.05;
        Assert.True(box.Min.ApproxEquals(min, tol) && box.Max.ApproxEquals(max, tol), $"{what}: bounds {box.Min} .. {box.Max}, expected {min} .. {max}");
    }

    [Test]
    public static void EachEndsChoiceMeetsItsFormula() => Kernels.ForEach((s, _) =>
    {
        // Ø40 × 30 with a 2 mm wall: outside radius 20, inside 18.
        (string Ends, double EndsTake, int Faces)[] kinds = { ("OpenBoth", 0, 4), ("ClosedBottom", 2, 5), ("ClosedTop", 2, 5), ("ClosedBoth", 4, 6) };
        double x = 0;
        foreach (var (ends, take, faces) in kinds)
        {
            var b = Made(s, "feature.cylinder", ("diameter", "40 mm"), ("height", "30 mm"), ("hollow", true), ("wall_thickness", "2 mm"), ("ends", ends), ("x", $"{x} mm")).Single();
            Sound(s, b, ends);
            Assert.RelNear(Wall(20, 18, 30, take), Volume(s, b), Tol(s), $"{ends}: the cylinder less its hollow");
            Box(s, b, new Vec3d(x - 20, -20, 0), new Vec3d(x + 20, 20, 30), ends);
            if (Exact(s)) Assert.Equal(faces, s.Kernel.FaceCount(b.Shape!), $"{ends}: its faces are the two cylinders and the flat ends");
            // Which end is closed: a cup is heavy at the bottom, a cover at the top; a tube and a can in the middle.
            double z = s.Kernel.MassProperties(b.Shape!).Centroid.Z;
            if (ends == "ClosedBottom") Assert.True(z < 14.5, $"a cup's floor is at the bottom: centre at {z:F3}");
            else if (ends == "ClosedTop") Assert.True(z > 15.5, $"a cover's top is at the top: centre at {z:F3}");
            else Assert.True(Math.Abs(z - 15) < (Exact(s) ? 1e-6 : 1e-2), $"{ends}: centre in the middle, {z:F6}");
            x += 60;
        }
        // An End Thickness of its own: the floor 5 thick, the wall still 2.
        var cup = Made(s, "feature.cylinder", ("diameter", "40 mm"), ("height", "30 mm"), ("hollow", true), ("wall_thickness", "2 mm"), ("ends", "ClosedBottom"), ("end_thickness", "5 mm"), ("y", "60 mm")).Single();
        Assert.RelNear(Wall(20, 18, 30, 5), Volume(s, cup), Tol(s), "a floor of its own thickness");
        Assert.False(((CylinderFeature)s.Doc.Features.Last()).EndFollows, "typed: it no longer follows the wall");
        // A negative height hangs the cylinder below its plane; the bottom is still the low end along the axis.
        var hung = Made(s, "feature.cylinder", ("diameter", "40 mm"), ("height", "-30 mm"), ("hollow", true), ("wall_thickness", "2 mm"), ("ends", "ClosedBottom"), ("y", "120 mm")).Single();
        Box(s, hung, new Vec3d(-20, 100, -30), new Vec3d(20, 140, 0), "hung below the plane");
        Assert.True(s.Kernel.MassProperties(hung.Shape!).Centroid.Z < -15.5, "its floor is at the low end");
        // A solid cylinder is what it always was.
        var solid = Made(s, "feature.cylinder", ("diameter", "40 mm"), ("height", "30 mm"), ("wall_thickness", "50 mm"), ("y", "-60 mm")).Single();
        Assert.RelNear(Math.PI * 400 * 30, Volume(s, solid), Tol(s), "solid: the wall is not looked at");
    });

    [Test]
    public static void InnerWallsAreBodiesOfTheirOwnByFormula() => Kernels.ForEach((s, _) =>
    {
        // A tube Ø60 × 40, wall 3, with three tubes inside it: (gap, thickness) 4 2; 3 1.5; 2 1.
        // Radii outside/inside: 30/27, 23/21, 18/16.5, 14.5/13.5.
        var tubes = Made(s, "feature.cylinder", ("diameter", "60 mm"), ("height", "40 mm"), ("hollow", true), ("wall_thickness", "3 mm"), ("inner_walls", "4 2; 3 1.5; 2 1"));
        (double R, double r)[] radii = { (30, 27), (23, 21), (18, 16.5), (14.5, 13.5) };
        Assert.Equal(4, tubes.Count, "the wall and three inside it: four bodies");
        for (int i = 0; i < 4; i++)
        {
            Sound(s, tubes[i], $"tube {i}");
            Assert.RelNear(Wall(radii[i].R, radii[i].r, 40, 0), Volume(s, tubes[i]), Tol(s), $"tube {i}");
            Box(s, tubes[i], new Vec3d(-radii[i].R, -radii[i].R, 0), new Vec3d(radii[i].R, radii[i].R, 40), $"tube {i}: open ends flush with the outer wall's");
        }
        // Named so they can be told apart: the outer one as any body, the inner ones after it.
        string outer = tubes[0].DefaultName;
        Assert.True(outer.StartsWith("Body"), outer);
        Assert.True(tubes.Skip(1).Select(b => b.DefaultName).SequenceEqual(new[] { $"{outer} inner 1", $"{outer} inner 2", $"{outer} inner 3" }), string.Join(", ", tubes.Select(b => b.DefaultName)));

        // One inner wall with each kind of closed end: the gap is left at the closed ends too, open ends are flush.
        // Outer Ø60 × 40 wall 3 (ends 3); inner "4 2": radius 23/21, its ends 3 thick as every closed end is.
        (string Ends, double Z0, double Z1, double Take)[] kinds = { ("ClosedBottom", 7, 40, 3), ("ClosedTop", 0, 33, 3), ("ClosedBoth", 7, 33, 6) };
        double x = 80;
        foreach (var (ends, z0, z1, take) in kinds)
        {
            var pair = Made(s, "feature.cylinder", ("diameter", "60 mm"), ("height", "40 mm"), ("hollow", true), ("wall_thickness", "3 mm"), ("ends", ends), ("inner_walls", "4 2"), ("x", $"{x} mm"));
            Assert.Equal(2, pair.Count, $"{ends}: two bodies");
            Sound(s, pair[0], ends); Sound(s, pair[1], ends + " inner");
            Assert.RelNear(Wall(30, 27, 40, ends == "ClosedBoth" ? 6 : 3), Volume(s, pair[0]), Tol(s), $"{ends}: the outer wall");
            Assert.RelNear(Wall(23, 21, z1 - z0, take), Volume(s, pair[1]), Tol(s), $"{ends}: the inner wall");
            Box(s, pair[1], new Vec3d(x - 23, -23, z0), new Vec3d(x + 23, 23, z1), $"{ends}: the inner wall, the gap at its closed ends");
            x += 80;
        }

        // An igloo's layers: a dome Ø80 wall 3 with three domes inside, "5 2; 4 2; 3 1": radii 40/37, 32/30, 26/24, 21/20.
        var domes = Made(s, "feature.dome", ("diameter", "80 mm"), ("hollow", true), ("wall_thickness", "3 mm"), ("inner_walls", "5 2; 4 2; 3 1"), ("y", "100 mm"));
        (double R, double r)[] layers = { (40, 37), (32, 30), (26, 24), (21, 20) };
        Assert.Equal(4, domes.Count, "four domes");
        for (int i = 0; i < 4; i++)
        {
            Sound(s, domes[i], $"dome {i}");
            Assert.RelNear(DomeWall(layers[i].R, layers[i].r), Volume(s, domes[i]), Exact(s) ? 1e-7 : 2e-2, $"dome {i}");
            Box(s, domes[i], new Vec3d(-layers[i].R, 100 - layers[i].R, 0), new Vec3d(layers[i].R, 100 + layers[i].R, layers[i].R), $"dome {i}: on the same base plane");
        }
        Assert.Equal($"{domes[0].DefaultName} inner 3", domes[3].DefaultName);
        // One inner dome.
        var two = Made(s, "feature.dome", ("diameter", "40 mm"), ("hollow", true), ("wall_thickness", "2 mm"), ("inner_walls", "3 1.5"), ("y", "-80 mm"));
        Assert.Equal(2, two.Count);
        Assert.RelNear(DomeWall(15, 13.5), Volume(s, two[1]), Exact(s) ? 1e-7 : 2e-2, "one dome inside");
        // A gap of 0 is taken as typed: the walls touch and are still two bodies.
        var touching = Made(s, "feature.cylinder", ("diameter", "40 mm"), ("height", "20 mm"), ("hollow", true), ("wall_thickness", "2 mm"), ("inner_walls", "0 2"), ("x", "-80 mm"));
        Assert.Equal(2, touching.Count, "touching walls stay two bodies");
        Assert.RelNear(Wall(18, 16, 20, 0), Volume(s, touching[1]), Tol(s), "the touching inner wall");
        Assert.True(((CylinderFeature)s.Doc.Features.Last()).DialogNote!.Contains("inner wall 1 touches the wall outside it"), ((CylinderFeature)s.Doc.Features.Last()).DialogNote);
    });

    [Test]
    public static void SweepingTheWallPastEndThicknessMovesOnlyTheWalls() => Kernels.ForEach((s, _) =>
    {
        // The cover that showed it (v185): Ø100 × 50, closed at the top, End Thickness 6, and two walls inside it,
        // "0.25 20; 2 2". With the wall at 5.92 or 6.07 the inner caps were 6 thick; at exactly 6 they jumped to 20
        // and 2 (each wall's own thickness), because an End Thickness reading the same as Wall Thickness was taken
        // for one nobody typed. Now every closed end is End Thickness thick whatever the wall is.
        double x = 0;
        foreach (var wall in new[] { 5.92, 6.0, 6.07 })
        {
            string w = wall.ToString(System.Globalization.CultureInfo.InvariantCulture) + " mm";
            var made = Made(s, "feature.cylinder", ("diameter", "100 mm"), ("height", "50 mm"), ("hollow", true), ("wall_thickness", w), ("ends", "ClosedTop"), ("end_thickness", "6 mm"), ("inner_walls", "0.25 20; 2 2"), ("x", $"{x} mm"));
            Assert.Equal(3, made.Count, $"wall {w}: three bodies");
            Assert.False(((CylinderFeature)s.Doc.Features.Last()).EndFollows, $"wall {w}: a typed End Thickness stays typed, also when it equals the wall");
            double r1 = 50 - wall - 0.25, r2 = r1 - 20 - 2;
            Assert.RelNear(Wall(50, 50 - wall, 50, 6), Volume(s, made[0]), Tol(s), $"wall {w}: the outer wall, its top 6 thick");
            Assert.RelNear(Wall(r1, r1 - 20, 43.75, 6), Volume(s, made[1]), Tol(s), $"wall {w}: inner wall 1, its top 6 thick");
            Assert.RelNear(Wall(r2, r2 - 2, 35.75, 6), Volume(s, made[2]), Tol(s), $"wall {w}: inner wall 2, its top 6 thick");
            Box(s, made[1], new Vec3d(x - r1, -r1, 0), new Vec3d(x + r1, r1, 43.75), $"wall {w}: inner wall 1 ends the gap under the 6 mm top");
            Box(s, made[2], new Vec3d(x - r2, -r2, 0), new Vec3d(x + r2, r2, 35.75), $"wall {w}: inner wall 2 ends the gap under inner wall 1's 6 mm top");
            x += 120;
        }
        // Nothing typed: End Thickness follows the outer wall, and every wall's closed end is that thick. Sweeping
        // the wall moves the caps with it smoothly: at w they are w thick, with no jump on the way.
        x = 0;
        foreach (var wall in new[] { 5.92, 6.0, 6.07 })
        {
            string w = wall.ToString(System.Globalization.CultureInfo.InvariantCulture) + " mm";
            var made = Made(s, "feature.cylinder", ("diameter", "100 mm"), ("height", "50 mm"), ("hollow", true), ("wall_thickness", w), ("ends", "ClosedTop"), ("inner_walls", "0.25 20; 2 2"), ("x", $"{x} mm"), ("y", "140 mm"));
            var f = (CylinderFeature)s.Doc.Features.Last();
            Assert.True(f.EndFollows && f.EndThickness.Text == w, "it follows, and reads what it comes to");
            double r1 = 50 - wall - 0.25, r2 = r1 - 20 - 2, top1 = 50 - wall - 0.25, top2 = top1 - wall - 2;
            Assert.RelNear(Wall(r1, r1 - 20, top1, wall), Volume(s, made[1]), Tol(s), $"following, wall {w}: inner wall 1's top is as thick as the outer wall");
            Assert.RelNear(Wall(r2, r2 - 2, top2, wall), Volume(s, made[2]), Tol(s), $"following, wall {w}: inner wall 2's top too");
            x += 120;
        }
        // Typed equal, then the wall changed: the end stays what was typed. Emptied: it follows again.
        var cup = (CylinderFeature)s.Doc.Features.Last();
        Kernels.Ok(s.Call("timeline.set_property", Args(("feature", cup.Id), ("property", "end_thickness"), ("value", "6.07 mm"))), s);
        Assert.False(cup.EndFollows, "typed, though equal to the wall");
        Kernels.Ok(s.Call("timeline.set_property", Args(("feature", cup.Id), ("property", "wall_thickness"), ("value", "4 mm"))), s);
        Assert.Equal("6.07 mm", cup.EndThickness.Text, "the typed end stays when the wall changes");
        var after = s.State.Bodies.Where(b => b.CreatedBy == cup.Id).ToList();
        Assert.RelNear(Wall(46 - 0.25, 46 - 20.25, 50 - 6.07 - 0.25, 6.07), Volume(s, after[1]), Tol(s), "inner wall 1 under a 6.07 top, the wall now 4");
        Kernels.Ok(s.Call("timeline.set_property", Args(("feature", cup.Id), ("property", "end_thickness"), ("value", ""))), s);
        Assert.True(cup.EndFollows && cup.EndThickness.Text == "4 mm", "emptied: it follows the wall again");
        after = s.State.Bodies.Where(b => b.CreatedBy == cup.Id).ToList();
        Assert.RelNear(Wall(46 - 0.25, 46 - 20.25, 50 - 4 - 0.25, 4), Volume(s, after[1]), Tol(s), "inner wall 1 under a 4 mm top");
    });

    [Test]
    public static void JoinAndCutTakeEveryWall() => Kernels.ForEach((s, _) =>
    {
        // Cut: a plate 80 × 80 × 10 loses two rings right through it (the tubes are 20 high from its base).
        Kernels.Ok(s.Call("feature.box", Args(("length", "80 mm"), ("width", "80 mm"), ("height", "10 mm"))), s);
        Kernels.Ok(s.Call("feature.cylinder", Args(("diameter", "60 mm"), ("height", "20 mm"), ("hollow", true), ("wall_thickness", "3 mm"), ("inner_walls", "4 2"), ("operation", "Cut"))), s);
        Assert.Equal(FeatureHealth.Ok, s.Doc.Features.Last().Health, s.Doc.Features.Last().HealthMessage);
        double rings = Wall(30, 27, 10, 0) + Wall(23, 21, 10, 0);
        Assert.RelNear(64000 - rings, Kernels.Volume(s), Tol(s), "the plate less both rings");
        Assert.Equal(3, s.State.Bodies.Count(b => b.Shape != null), "the rings cut the plate in three");
        s.Call("ed.undo");
        // Join: both walls standing on the plate become one body with it.
        Kernels.Ok(s.Call("feature.cylinder", Args(("diameter", "60 mm"), ("height", "20 mm"), ("z", "10 mm"), ("hollow", true), ("wall_thickness", "3 mm"), ("inner_walls", "4 2"), ("operation", "Join"))), s);
        Assert.Equal(FeatureHealth.Ok, s.Doc.Features.Last().Health, s.Doc.Features.Last().HealthMessage);
        Assert.Equal(1, s.State.Bodies.Count(b => b.Shape != null), "every wall joined to the plate");
        Assert.RelNear(64000 + Wall(30, 27, 20, 0) + Wall(23, 21, 20, 0), Kernels.Volume(s), Tol(s), "the plate and both walls");
        Assert.True(s.Kernel.IsValid(s.State.Bodies.Single(b => b.Shape != null).Shape!, out var problem), problem);
        Assert.True(((CylinderFeature)s.Doc.Features.Last()).DialogNote!.Contains("every wall is joined"), ((CylinderFeature)s.Doc.Features.Last()).DialogNote);
    });

    [Test]
    public static void LimitsAreSaidWithTheMostThatFits()
    {
        using var s = new CadSession(KernelFactory.CreateMeshKernel());
        void Fails(string op, string expected, params (string, object?)[] args)
        {
            s.Call(op, Args(args));
            var feat = s.Doc.Features.Last();
            Assert.Equal(FeatureHealth.Error, feat.Health, $"{op} {string.Join(", ", args)} should fail");
            Assert.True(feat.HealthMessage?.Contains(expected) == true, $"{op}: \"{feat.HealthMessage}\" should say \"{expected}\"");
            Assert.Equal(0, s.State.Bodies.Count(b => b.CreatedBy == feat.Id), "nothing is made");
            s.Call("ed.undo");
        }
        (string, object?)[] Tube(params (string, object?)[] more) => new (string, object?)[] { ("diameter", "40 mm"), ("height", "30 mm"), ("hollow", true) }.Concat(more).ToArray();
        Fails("feature.cylinder", "Wall Thickness must be less than 20 mm (the radius)", Tube(("wall_thickness", "20 mm")));
        Fails("feature.cylinder", "Wall Thickness must be positive", Tube(("wall_thickness", "0 mm")));
        Fails("feature.cylinder", "Wall Thickness must be less than 15 mm (half the height", Tube(("wall_thickness", "15 mm"), ("ends", "ClosedBoth")));
        Fails("feature.cylinder", "End Thickness must be less than 30 mm (the height)", Tube(("wall_thickness", "2 mm"), ("ends", "ClosedBottom"), ("end_thickness", "30 mm")));
        Fails("feature.cylinder", "End Thickness must be less than 15 mm (half the height)", Tube(("wall_thickness", "2 mm"), ("ends", "ClosedBoth"), ("end_thickness", "15 mm")));
        // Inside the 2 mm wall the space is 18 in radius.
        Fails("feature.cylinder", "Gap 1 and Thickness 1 leave no room: together they must be less than 18 mm (the radius of the space inside the outer wall). With this gap, Thickness 1 must be less than 1 mm.", Tube(("wall_thickness", "2 mm"), ("inner_walls", "17 2")));
        Fails("feature.cylinder", "Gap 2 and Thickness 2 leave no room: together they must be less than 12 mm (the radius of the space inside inner wall 1)", Tube(("wall_thickness", "2 mm"), ("inner_walls", "4 2; 20 1")));
        Fails("feature.cylinder", "Gap 1 cannot be less than 0", Tube(("wall_thickness", "2 mm"), ("inner_walls", "-1 2")));
        Fails("feature.cylinder", "Thickness 1 must be more than 0", Tube(("wall_thickness", "2 mm"), ("inner_walls", "3 0")));
        Fails("feature.cylinder", "Write each wall as its gap and its thickness", Tube(("wall_thickness", "2 mm"), ("inner_walls", "3")));
        // A cup 30 high with a 2 mm floor: an inner cup with a gap of 28 has its floor at the mouth.
        Fails("feature.cylinder", "Gap 1 must be less than 26 mm: inner wall 1 has 28 mm of height inside the wall outside it, for its closed end (2 mm) and the gap beyond it.", ("diameter", "100 mm"), ("height", "30 mm"), ("hollow", true), ("wall_thickness", "2 mm"), ("ends", "ClosedBottom"), ("inner_walls", "28 0.5"));
        Fails("feature.cylinder", "Gap 1 must be less than 26 mm: inner wall 1 has 28 mm of height inside the wall outside it, for its closed end (2 mm) and the gap beyond it.", ("diameter", "100 mm"), ("height", "30 mm"), ("hollow", true), ("wall_thickness", "2 mm"), ("ends", "ClosedBottom"), ("inner_walls", "27 3"));
        // A closed end thicker than the height there is inside (End Thickness following a 10 mm wall: 10 at the outer
        // floor, 20 left, and the inner floor 10 more with nothing over for a second inner wall's); a can in a can
        // (two closed ends, two gaps); and End Thickness typed, which every wall's closed ends take.
        Fails("feature.cylinder", "Wall Thickness (which End Thickness follows) must be less than 9 mm: inner wall 2 has 9 mm of height inside the wall outside it, and its closed end is that thick.", ("diameter", "100 mm"), ("height", "30 mm"), ("hollow", true), ("wall_thickness", "10 mm"), ("ends", "ClosedBottom"), ("inner_walls", "1 3; 1 3"));
        Fails("feature.cylinder", "Gap 1 must be less than 11 mm: inner wall 1 has 26 mm of height inside the wall outside it, for its two closed ends (2 mm each) and the gap beyond each.", ("diameter", "100 mm"), ("height", "30 mm"), ("hollow", true), ("wall_thickness", "2 mm"), ("ends", "ClosedBoth"), ("inner_walls", "12 1"));
        Fails("feature.cylinder", "Gap 1 must be less than 1 mm: inner wall 1 has 16 mm of height inside the wall outside it, for its two closed ends (7 mm each) and the gap beyond each.", ("diameter", "100 mm"), ("height", "30 mm"), ("hollow", true), ("wall_thickness", "2 mm"), ("ends", "ClosedBoth"), ("end_thickness", "7 mm"), ("inner_walls", "1 2"));
        Fails("feature.cylinder", "End Thickness must be less than 7.4 mm: inner wall 1 has 14.8 mm of height inside the wall outside it, and each of its two closed ends is that thick.", ("diameter", "100 mm"), ("height", "30 mm"), ("hollow", true), ("wall_thickness", "2 mm"), ("ends", "ClosedBoth"), ("end_thickness", "7.6 mm"), ("inner_walls", "1 2"));
        Fails("feature.dome", "Gap 1 and Thickness 1 leave no room: together they must be less than 18 mm", ("diameter", "40 mm"), ("hollow", true), ("wall_thickness", "2 mm"), ("inner_walls", "17 2"));

        // What the dialog shows, and in what order: the dome's way, then Ends, End Thickness and Inner Walls.
        var rna = RnaStruct.For<CylinderFeature>();
        var f = new CylinderFeature();
        foreach (var id in new[] { "wall_thickness", "ends", "end_thickness", "inner_walls" }) Assert.False(rna.Get(id).IsVisible(f), $"{id} hidden on a solid cylinder");
        f.Hollow = true;
        foreach (var id in new[] { "wall_thickness", "ends", "inner_walls" }) Assert.True(rna.Get(id).IsVisible(f), $"{id} shown when hollow");
        Assert.False(rna.Get("end_thickness").IsVisible(f), "a tube has no closed end");
        f.Ends = CylinderEnds.ClosedBottom;
        Assert.True(rna.Get("end_thickness").IsVisible(f), "a cup has one");
        var ids = rna.Properties.Select(p => p.Identifier).ToList();
        string[] order = { "diameter", "height", "hollow", "wall_thickness", "ends", "end_thickness", "inner_walls", "operation" };
        for (int i = 1; i < order.Length; i++) Assert.True(ids.IndexOf(order[i - 1]) >= 0 && ids.IndexOf(order[i - 1]) < ids.IndexOf(order[i]), $"{order[i - 1]} before {order[i]}: {string.Join(", ", ids)}");
        var dome = RnaStruct.For<DomeFeature>(); var d = new DomeFeature();
        Assert.False(dome.Get("inner_walls").IsVisible(d)); d.Hollow = true; Assert.True(dome.Get("inner_walls").IsVisible(d), "a hollow dome has Inner Walls");
        // End Thickness reads as Wall Thickness until one is typed, and the note says so.
        f.WallThickness = "3 mm";
        Assert.Equal("3 mm", f.EndThickness.Text);
        Assert.True(f.DialogNote!.Contains("End Thickness is the same as Wall Thickness (3 mm) until another is typed"), f.DialogNote);
        f.EndThickness = "5 mm"; f.WallThickness = "4 mm";
        Assert.Equal("5 mm", f.EndThickness.Text);
        // The text and the list are one another's.
        Assert.Equal("5 2; 3 1.5", InnerWallList.Format(InnerWallList.Parse(" 5 2 ;3mm 1.5 mm; ")));
    }

    [Test]
    public static void ADesignFromBeforeOpensTheSame() => Kernels.ForEach((s, _) =>
    {
        // Saved by main's build before there was a hollow cylinder (v184): a cylinder Ø40 × 30, one Ø20 hung 15
        // below its plane, and a hollow dome Ø40 with a 2 mm wall.
        s.Open(Path.Combine(AppContext.BaseDirectory, "Data", "cylinder_dome_v184.apx"));
        Assert.True(s.Doc.Features.All(f => f.Health == FeatureHealth.Ok), string.Join(" | ", s.Doc.Features.Select(f => f.HealthMessage)));
        var cylinders = s.Doc.Features.OfType<CylinderFeature>().ToList();
        Assert.True(cylinders.Count == 2 && cylinders.All(c => !c.Hollow && c.InnerWalls == "" && c.EndFollows && c.Ends == CylinderEnds.OpenBoth), "solid, as they were");
        Assert.Equal("", s.Doc.Features.OfType<DomeFeature>().Single().InnerWalls);
        var bodies = s.State.Bodies.Where(b => b.Shape != null).ToList();
        Assert.Equal(3, bodies.Count);
        double[] was = { Math.PI * 400 * 30, Math.PI * 100 * 15, DomeWall(20, 18) };
        for (int i = 0; i < 3; i++) Assert.RelNear(was[i], Volume(s, bodies[i]), Exact(s) ? 1e-7 : 2e-2, $"body {i} as before");

    });

    [Test]
    public static void HollowCylindersAndInnerWallsSaveAndOpen() => Kernels.ForEach((s, _) =>
    {
        // Through save and open: every wall, its name, what was typed and what follows.
        Made(s, "feature.cylinder", ("diameter", "60 mm"), ("height", "40 mm"), ("hollow", true), ("wall_thickness", "3 mm"), ("ends", "ClosedBottom"), ("end_thickness", "5 mm"), ("inner_walls", "4 2; 3 1.5"));
        Made(s, "feature.cylinder", ("diameter", "30 mm"), ("height", "40 mm"), ("hollow", true), ("wall_thickness", "3 mm"), ("ends", "ClosedTop"), ("x", "70 mm"));
        Made(s, "feature.dome", ("diameter", "80 mm"), ("hollow", true), ("wall_thickness", "3 mm"), ("inner_walls", "5 2"), ("y", "100 mm"));
        var names = s.State.Bodies.Select(b => b.DefaultName).ToList();
        var volumes = s.State.Bodies.Select(b => Volume(s, b)).ToList();
        Assert.Equal(6, names.Count);
        var path = Path.Combine(Path.GetTempPath(), $"hollow_{Guid.NewGuid():N}.apx");
        s.Save(path);
        try { s.Open(path); } finally { File.Delete(path); }
        Assert.True(s.Doc.Features.All(f => f.Health == FeatureHealth.Ok), "all sound after opening");
        Assert.True(s.State.Bodies.Select(b => b.DefaultName).SequenceEqual(names), string.Join(", ", s.State.Bodies.Select(b => b.DefaultName)));
        for (int i = 0; i < volumes.Count; i++) Assert.True(Math.Abs(Volume(s, s.State.Bodies[i]) - volumes[i]) < 1e-9 * volumes[i], $"body {i}: the same volume after opening");
        var opened = s.Doc.Features.OfType<CylinderFeature>().ToList();
        Assert.True(!opened[0].EndFollows && opened[0].EndThickness.Text == "5 mm" && opened[0].InnerWalls == "4 2; 3 1.5" && opened[0].Ends == CylinderEnds.ClosedBottom, "the cup as saved");
        Assert.True(opened[1].EndFollows && opened[1].EndThickness.Text == "3 mm", "the cover's end still follows its wall");
        // Changing the wall carries an end that follows, and leaves a typed one: the cover's top is 4 thick now.
        Kernels.Ok(s.Call("timeline.set_property", Args(("feature", opened[1].Id), ("property", "wall_thickness"), ("value", "4 mm"))), s);
        var cover = s.State.Bodies.Single(b => b.CreatedBy == opened[1].Id);
        Assert.RelNear(Wall(15, 11, 40, 4), Volume(s, cover), Tol(s), "the cover's top followed its wall");
    });

    [Test]
    public static void FromAScript() => Kernels.ForEach((s, _) =>
    {
        var output = new ConsoleInterpreter(s).ExecuteScript("ops.feature.cylinder(diameter=\"60 mm\", height=\"40 mm\", hollow=True, wall_thickness=\"3 mm\", ends=\"ClosedBottom\", inner_walls=\"4 2; 3 1.5\")\nops.feature.dome(diameter=\"80 mm\", hollow=True, wall_thickness=\"3 mm\", inner_walls=\"5 2\", y=\"100 mm\")\n");
        Assert.False(output.Contains("Error"), output);
        Assert.Equal(5, s.State.Bodies.Count(b => b.Shape != null), "three cups and two domes");
        var cup = s.Doc.Features.OfType<CylinderFeature>().Single();
        Assert.True(cup.Hollow && cup.Ends == CylinderEnds.ClosedBottom && cup.InnerWalls == "4 2; 3 1.5");
        // Cups, every floor 3 thick as the outer wall is: 30/27 from 0; 23/21 from 7; 18/16.5 from 13.
        double cups = Wall(30, 27, 40, 3) + Wall(23, 21, 33, 3) + Wall(18, 16.5, 27, 3), domes = DomeWall(40, 37) + DomeWall(32, 30);
        Assert.RelNear(cups + domes, Kernels.Volume(s), Exact(s) ? 1e-7 : 2e-2, "all five by formula");
    });
}
