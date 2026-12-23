using TarazedCad.Core.Eval;
using TarazedCad.Core.Features;
using TarazedCad.Core.Rna;
using TarazedCad.Core.Scripting;
using TarazedCad.Core.Session;
using TarazedCad.Kernel;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>
/// The hollow Box and Cone (the author's list of 22 Dec, items 5 and 7), the hollow Cylinder's way: Wall Thickness,
/// Ends, End Thickness following the wall until typed, and inner walls, each a body of its own; on every kernel and held
/// to formulas. A box's wall is its box less the box of its hollow. A cone's surfaces are its slanted side moved in
/// square to itself (radius r(z) − depth·L/h, L the side's length), so a wall is a frustum less a frustum, each ending
/// in a point of its own where it reaches the axis: V = πΔz/3·(a² + ab + b²).
/// </summary>
/// <remarks>Tolerances as for the hollow cylinder: exact kernels to rounding (1e-7), the mesh kernel 1e-2 (its facets).</remarks>
public static class HollowBoxConeTests
{
    private static Dictionary<string, object?> Args(params (string Key, object? Value)[] kv) => kv.ToDictionary(x => x.Key, x => x.Value);
    private static bool Exact(CadSession s) => (s.Kernel.Capabilities & KernelCaps.ExactBrep) != 0;
    private static double Tol(CadSession s) => Exact(s) ? 1e-7 : 1e-2;

    private static List<EvalBody> Made(CadSession s, string op, params (string Key, object? Value)[] kv)
    {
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

    private static void Bounds(CadSession s, EvalBody b, Vec3d min, Vec3d max, string what)
    {
        var box = s.Kernel.Bounds(b.Shape!);
        double tol = Exact(s) ? 1e-4 : 0.05;
        Assert.True(box.Min.ApproxEquals(min, tol) && box.Max.ApproxEquals(max, tol), $"{what}: bounds {box.Min} .. {box.Max}, expected {min} .. {max}");
    }

    // ---- formulas ----

    /// <summary>A box wall by formula: outside l × w, inside li × wi, height h, of which the closed ends take <paramref name="ends"/>.</summary>
    private static double BoxWall(double l, double w, double li, double wi, double h, double ends) => l * w * h - li * wi * (h - ends);

    private static double Frustum(double dz, double a, double b) => Math.PI * dz / 3 * (a * a + a * b + b * b);

    /// <summary>A cone r1 → r2 over h: the radius at z of the surface <paramref name="depth"/> in from its side, square to it.</summary>
    private sealed record Cone(double R1, double R2, double H)
    {
        public double K => Math.Sqrt((R1 - R2) * (R1 - R2) + H * H) / H;
        public double R(double depth, double z) => R1 + (R2 - R1) * z / H - depth * K;
        /// <summary>The surface as a solid from z0 to z1, cut off where it reaches the axis.</summary>
        public double Solid(double depth, double z0, double z1)
        {
            if (R1 != R2)
            {
                double p = (R1 * H - depth * K * H) / (R1 - R2);
                if (R1 > R2) z1 = Math.Min(z1, p); else z0 = Math.Max(z0, p);
            }
            return z1 <= z0 ? 0 : Frustum(z1 - z0, Math.Max(0, R(depth, z0)), Math.Max(0, R(depth, z1)));
        }
    }

    // ---- the box ----

    [Test]
    public static void ABoxsEndsMeetTheirFormula() => Kernels.ForEach((s, _) =>
    {
        // 60 × 40 × 30 with a 2 mm wall: the hollow 56 × 36.
        (string Ends, double Take, int Faces)[] kinds = { ("OpenBoth", 0, 10), ("ClosedBottom", 2, 11), ("ClosedTop", 2, 11), ("ClosedBoth", 4, 12) };
        double x = 0;
        foreach (var (ends, take, faces) in kinds)
        {
            var b = Made(s, "feature.box", ("length", "60 mm"), ("width", "40 mm"), ("height", "30 mm"), ("hollow", true), ("wall_thickness", "2 mm"), ("ends", ends), ("x", $"{x} mm")).Single();
            Sound(s, b, ends);
            Assert.RelNear(BoxWall(60, 40, 56, 36, 30, take), Volume(s, b), Tol(s), $"{ends}: the box less its hollow");
            Bounds(s, b, new Vec3d(x - 30, -20, 0), new Vec3d(x + 30, 20, 30), ends);
            if (Exact(s)) Assert.Equal(faces, s.Kernel.FaceCount(b.Shape!), $"{ends}: its faces are the outside's, the hollow's and the rims");
            double z = s.Kernel.MassProperties(b.Shape!).Centroid.Z;
            if (ends == "ClosedBottom") Assert.True(z < 14.5, $"a tray's floor is at the bottom: centre at {z:F3}");
            else if (ends == "ClosedTop") Assert.True(z > 15.5, $"a lid's top is at the top: centre at {z:F3}");
            else Assert.True(Math.Abs(z - 15) < (Exact(s) ? 1e-6 : 1e-2), $"{ends}: centre in the middle, {z:F6}");
            x += 80;
        }
        // An End Thickness of its own: the floor 5 thick, the wall still 2.
        var tray = Made(s, "feature.box", ("length", "60 mm"), ("width", "40 mm"), ("height", "30 mm"), ("hollow", true), ("wall_thickness", "2 mm"), ("ends", "ClosedBottom"), ("end_thickness", "5 mm"), ("y", "60 mm")).Single();
        Assert.RelNear(BoxWall(60, 40, 56, 36, 30, 5), Volume(s, tray), Tol(s), "a floor of its own thickness");
        Assert.False(((BoxFeature)s.Doc.Features.Last()).EndFollows, "typed: it no longer follows the wall");
        // A negative height hangs it below its plane; the bottom is still the low end along the axis.
        var hung = Made(s, "feature.box", ("length", "60 mm"), ("width", "40 mm"), ("height", "-30 mm"), ("hollow", true), ("wall_thickness", "2 mm"), ("ends", "ClosedBottom"), ("y", "120 mm")).Single();
        Bounds(s, hung, new Vec3d(-30, 100, -30), new Vec3d(30, 140, 0), "hung below the plane");
        Assert.True(s.Kernel.MassProperties(hung.Shape!).Centroid.Z < -15.5, "its floor is at the low end");
        // Along another axis: a tube along X, 30 long, its hollow 56 × 36 across.
        var alongX = Made(s, "feature.box", ("length", "60 mm"), ("width", "40 mm"), ("height", "30 mm"), ("axis", "X"), ("hollow", true), ("wall_thickness", "2 mm"), ("y", "-80 mm")).Single();
        Assert.RelNear(BoxWall(60, 40, 56, 36, 30, 0), Volume(s, alongX), Tol(s), "along X");
        // A solid box is what it always was.
        var solid = Made(s, "feature.box", ("length", "60 mm"), ("width", "40 mm"), ("height", "30 mm"), ("wall_thickness", "50 mm"), ("y", "-160 mm")).Single();
        Assert.RelNear(72000, Volume(s, solid), Tol(s), "solid: the wall is not looked at");
    });

    [Test]
    public static void ABoxsInnerWallsAreBodiesOfTheirOwnByFormula() => Kernels.ForEach((s, _) =>
    {
        // 80 × 60 × 40, wall 3: hollow 74 × 54. Inner "4 2; 3 1.5": 66 × 46 (inside 62 × 42), then 56 × 36 (inside 53 × 33).
        var boxes = Made(s, "feature.box", ("length", "80 mm"), ("width", "60 mm"), ("height", "40 mm"), ("hollow", true), ("wall_thickness", "3 mm"), ("inner_walls", "4 2; 3 1.5"));
        (double L, double W, double Li, double Wi)[] sizes = { (80, 60, 74, 54), (66, 46, 62, 42), (56, 36, 53, 33) };
        Assert.Equal(3, boxes.Count, "the wall and two inside it");
        for (int i = 0; i < 3; i++)
        {
            Sound(s, boxes[i], $"box {i}");
            Assert.RelNear(BoxWall(sizes[i].L, sizes[i].W, sizes[i].Li, sizes[i].Wi, 40, 0), Volume(s, boxes[i]), Tol(s), $"box {i}");
            Bounds(s, boxes[i], new Vec3d(-sizes[i].L / 2, -sizes[i].W / 2, 0), new Vec3d(sizes[i].L / 2, sizes[i].W / 2, 40), $"box {i}: open ends flush with the outer wall's");
        }
        string outer = boxes[0].DefaultName;
        Assert.True(boxes.Skip(1).Select(b => b.DefaultName).SequenceEqual(new[] { $"{outer} inner 1", $"{outer} inner 2" }), string.Join(", ", boxes.Select(b => b.DefaultName)));
        // One inner wall with each kind of closed end: the gap left at the closed ends too (ends 3 thick, as the wall).
        (string Ends, double Z0, double Z1, double Take)[] kinds = { ("ClosedBottom", 7, 40, 3), ("ClosedTop", 0, 33, 3), ("ClosedBoth", 7, 33, 6) };
        double x = 100;
        foreach (var (ends, z0, z1, take) in kinds)
        {
            var pair = Made(s, "feature.box", ("length", "80 mm"), ("width", "60 mm"), ("height", "40 mm"), ("hollow", true), ("wall_thickness", "3 mm"), ("ends", ends), ("inner_walls", "4 2"), ("x", $"{x} mm"));
            Assert.Equal(2, pair.Count, $"{ends}: two bodies");
            Sound(s, pair[0], ends); Sound(s, pair[1], ends + " inner");
            Assert.RelNear(BoxWall(80, 60, 74, 54, 40, ends == "ClosedBoth" ? 6 : 3), Volume(s, pair[0]), Tol(s), $"{ends}: the outer wall");
            Assert.RelNear(BoxWall(66, 46, 62, 42, z1 - z0, take), Volume(s, pair[1]), Tol(s), $"{ends}: the inner wall");
            Bounds(s, pair[1], new Vec3d(x - 33, -23, z0), new Vec3d(x + 33, 23, z1), $"{ends}: the inner wall, the gap at its closed ends");
            x += 100;
        }
        Assert.True(((BoxFeature)s.Doc.Features.Last()).DialogNote!.Contains("1 inner wall: every wall is a body of its own"), ((BoxFeature)s.Doc.Features.Last()).DialogNote);
    });

    [Test]
    public static void ABoxsWallsAreJoinedAndCut() => Kernels.ForEach((s, _) =>
    {
        // Cut: a plate 100 × 100 × 10 loses two square rings right through it.
        Kernels.Ok(s.Call("feature.box", Args(("length", "100 mm"), ("width", "100 mm"), ("height", "10 mm"))), s);
        Kernels.Ok(s.Call("feature.box", Args(("length", "60 mm"), ("width", "40 mm"), ("height", "20 mm"), ("hollow", true), ("wall_thickness", "3 mm"), ("inner_walls", "4 2"), ("operation", "Cut"))), s);
        Assert.Equal(FeatureHealth.Ok, s.Doc.Features.Last().Health, s.Doc.Features.Last().HealthMessage);
        double rings = BoxWall(60, 40, 54, 34, 10, 0) + BoxWall(46, 26, 42, 22, 10, 0);
        Assert.RelNear(100000 - rings, Kernels.Volume(s), Tol(s), "the plate less both rings");
        Assert.Equal(3, s.State.Bodies.Count(b => b.Shape != null), "the rings cut the plate in three");
        s.Call("ed.undo");
        // Join: both walls standing on the plate become one body with it.
        Kernels.Ok(s.Call("feature.box", Args(("length", "60 mm"), ("width", "40 mm"), ("height", "20 mm"), ("z", "10 mm"), ("hollow", true), ("wall_thickness", "3 mm"), ("inner_walls", "4 2"), ("operation", "Join"))), s);
        Assert.Equal(FeatureHealth.Ok, s.Doc.Features.Last().Health, s.Doc.Features.Last().HealthMessage);
        Assert.Equal(1, s.State.Bodies.Count(b => b.Shape != null), "every wall joined to the plate");
        Assert.RelNear(100000 + BoxWall(60, 40, 54, 34, 20, 0) + BoxWall(46, 26, 42, 22, 20, 0), Kernels.Volume(s), Tol(s), "the plate and both walls");
    });

    // ---- the cone ----

    [Test]
    public static void AConesWallIsTheSameThicknessSquareToItsSide() => Kernels.ForEach((s, _) =>
    {
        // A truncated cone r 30 → 15 over 40, wall 2: every end choice.
        var c = new Cone(30, 15, 40);
        double outside = c.Solid(0, 0, 40);
        (string Ends, double A, double B)[] kinds = { ("OpenBoth", 0, 40), ("ClosedBottom", 2, 40), ("ClosedTop", 0, 38), ("ClosedBoth", 2, 38) };
        double x = 0;
        foreach (var (ends, a, b) in kinds)
        {
            var w = Made(s, "feature.cone", ("base_diameter", "60 mm"), ("top_diameter", "30 mm"), ("height", "40 mm"), ("hollow", true), ("wall_thickness", "2 mm"), ("ends", ends), ("x", $"{x} mm")).Single();
            Sound(s, w, ends);
            Assert.RelNear(outside - c.Solid(2, a, b), Volume(s, w), Tol(s), $"{ends}: the frustum less its hollow, 2 in from the side square to it");
            Bounds(s, w, new Vec3d(x - 30, -30, 0), new Vec3d(x + 30, 30, 40), ends);
            x += 80;
        }
        // A pointed cone r 30 over 40 (the side 50 long): its point closes the top whatever Ends says, and the hollow
        // comes to a point of its own, 2·50/30 below the cone's (36.667 from the base).
        var p = new Cone(30, 0, 40);
        (string Ends, double A)[] pointed = { ("OpenBoth", 0), ("ClosedTop", 0), ("ClosedBottom", 2), ("ClosedBoth", 2) };
        foreach (var (ends, a) in pointed)
        {
            var w = Made(s, "feature.cone", ("base_diameter", "60 mm"), ("height", "40 mm"), ("hollow", true), ("wall_thickness", "2 mm"), ("ends", ends), ("x", $"{x} mm")).Single();
            Sound(s, w, "pointed " + ends);
            Assert.RelNear(p.Solid(0, 0, 40) - p.Solid(2, a, 40), Volume(s, w), Tol(s), $"pointed, {ends}: the hollow ends in its own point");
            x += 80;
        }
        Assert.Near(36.6666667, (30 * 40 - 2 * 50) / 30.0, 1e-6, "the hollow's point");
        // Upside down (the point at the base, r 0 → 30): the base is the point; a closed top 2 thick.
        var u = new Cone(0, 30, 40);
        var up = Made(s, "feature.cone", ("base_diameter", "0 mm"), ("top_diameter", "60 mm"), ("height", "40 mm"), ("hollow", true), ("wall_thickness", "2 mm"), ("ends", "ClosedTop"), ("y", "100 mm")).Single();
        Sound(s, up, "upside down");
        Assert.RelNear(u.Solid(0, 0, 40) - u.Solid(2, 0, 38), Volume(s, up), Tol(s), "upside down, closed at the top");
        // A solid cone is what it always was.
        var solid = Made(s, "feature.cone", ("base_diameter", "60 mm"), ("height", "40 mm"), ("wall_thickness", "50 mm"), ("y", "-100 mm")).Single();
        Assert.RelNear(Frustum(40, 30, 0), Volume(s, solid), Exact(s) ? 1e-7 : 2e-2, "solid: the wall is not looked at");
    });

    [Test]
    public static void AConesInnerWallsAreBodiesOfTheirOwnByFormula() => Kernels.ForEach((s, _) =>
    {
        // A pointed cone r 40 over 60, wall 3, inner "4 2": its surfaces 0, 3, 7 and 9 in from the side.
        var c = new Cone(40, 0, 60);
        var two = Made(s, "feature.cone", ("base_diameter", "80 mm"), ("height", "60 mm"), ("hollow", true), ("wall_thickness", "3 mm"), ("inner_walls", "4 2"));
        Assert.Equal(2, two.Count, "the wall and one inside it");
        Sound(s, two[0], "outer"); Sound(s, two[1], "inner");
        Assert.RelNear(c.Solid(0, 0, 60) - c.Solid(3, 0, 60), Volume(s, two[0]), Tol(s), "the outer wall");
        Assert.RelNear(c.Solid(7, 0, 60) - c.Solid(9, 0, 60), Volume(s, two[1]), Tol(s), "the inner wall: points one inside the other, the gap 4 between them");
        Assert.Equal($"{two[0].DefaultName} inner 1", two[1].DefaultName);
        // Closed at the base: the inner wall stands the gap above the outer one's floor (3 + 4), its own floor 3 thick.
        var cups = Made(s, "feature.cone", ("base_diameter", "80 mm"), ("height", "60 mm"), ("hollow", true), ("wall_thickness", "3 mm"), ("ends", "ClosedBottom"), ("inner_walls", "4 2"), ("x", "100 mm"));
        Assert.RelNear(c.Solid(0, 0, 60) - c.Solid(3, 3, 60), Volume(s, cups[0]), Tol(s), "the outer wall, its floor 3 thick");
        Assert.RelNear(c.Solid(7, 7, 60) - c.Solid(9, 10, 60), Volume(s, cups[1]), Tol(s), "the inner wall, from 7 up, its floor 3 thick");
        // A truncated cone open at both ends, r 40 → 20 over 30, wall 2, inner "3 1.5; 1 1": surfaces 0, 2, 5, 6.5, 7.5, 8.5.
        var t = new Cone(40, 20, 30);
        var rings = Made(s, "feature.cone", ("base_diameter", "80 mm"), ("top_diameter", "40 mm"), ("height", "30 mm"), ("hollow", true), ("wall_thickness", "2 mm"), ("inner_walls", "3 1.5; 1 1"), ("y", "100 mm"));
        (double O, double I)[] depths = { (0, 2), (5, 6.5), (7.5, 8.5) };
        Assert.Equal(3, rings.Count);
        for (int i = 0; i < 3; i++)
        {
            Sound(s, rings[i], $"ring {i}");
            Assert.RelNear(t.Solid(depths[i].O, 0, 30) - t.Solid(depths[i].I, 0, 30), Volume(s, rings[i]), Tol(s), $"ring {i}");
            double r0 = t.R(depths[i].O, 0);
            Bounds(s, rings[i], new Vec3d(-r0, 100 - r0, 0), new Vec3d(r0, 100 + r0, 30), $"ring {i}: open ends flush");
        }
    });

    [Test]
    public static void WhatDoesNotFitIsSaidWithTheMostThatFits()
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
        (string, object?)[] Box(params (string, object?)[] more) => new (string, object?)[] { ("length", "60 mm"), ("width", "40 mm"), ("height", "30 mm"), ("hollow", true) }.Concat(more).ToArray();
        Fails("feature.box", "Wall Thickness must be less than 20 mm (half the narrower side)", Box(("wall_thickness", "20 mm")));
        Fails("feature.box", "Wall Thickness must be positive", Box(("wall_thickness", "0 mm")));
        Fails("feature.box", "Wall Thickness must be less than 15 mm (half the height", Box(("wall_thickness", "15 mm"), ("ends", "ClosedBoth")));
        Fails("feature.box", "End Thickness must be less than 30 mm (the height)", Box(("wall_thickness", "2 mm"), ("ends", "ClosedBottom"), ("end_thickness", "30 mm")));
        Fails("feature.box", "Gap 1 and Thickness 1 leave no room: together they must be less than 18 mm (half the narrower side of the space inside the outer wall). With this gap, Thickness 1 must be less than 1 mm.", Box(("wall_thickness", "2 mm"), ("inner_walls", "17 2")));
        Fails("feature.box", "Gap 2 and Thickness 2 leave no room: together they must be less than 12 mm (half the narrower side of the space inside inner wall 1)", Box(("wall_thickness", "2 mm"), ("inner_walls", "4 2; 20 1")));
        Fails("feature.box", "Gap 1 must be less than 26 mm", ("length", "100 mm"), ("width", "100 mm"), ("height", "30 mm"), ("hollow", true), ("wall_thickness", "2 mm"), ("ends", "ClosedBottom"), ("inner_walls", "28 0.5"));
        // The cone: r 30 over 40, its side 50 long, so the axis is 24 in from the side at the base, square to it.
        (string, object?)[] Cone(params (string, object?)[] more) => new (string, object?)[] { ("base_diameter", "60 mm"), ("height", "40 mm"), ("hollow", true) }.Concat(more).ToArray();
        Fails("feature.cone", "Wall Thickness must be less than 24 mm (how far the slanted side stands from the axis at the base, measured square to the side)", Cone(("wall_thickness", "24 mm")));
        Fails("feature.cone", "Wall Thickness must be positive", Cone(("wall_thickness", "0 mm")));
        Fails("feature.cone", "No room for a hollow: the outer wall's inside, measured square to the slanted side, comes to its point 36.667 mm above the base, before its closed end", Cone(("wall_thickness", "2 mm"), ("ends", "ClosedBottom"), ("end_thickness", "37 mm")));
        Fails("feature.cone", "Gap 1 and Thickness 1 leave no room: together they must be less than 22 mm (how far the inside of the outer wall stands from the axis at the base, measured square to the side)", Cone(("wall_thickness", "2 mm"), ("inner_walls", "21 2")));
        // A truncated cone whose small top is to stay open: r 30 → 15 over 40 (the axis 14.045 in from the side at the top).
        (string, object?)[] Frustum(params (string, object?)[] more) => new (string, object?)[] { ("base_diameter", "60 mm"), ("top_diameter", "30 mm"), ("height", "40 mm"), ("hollow", true) }.Concat(more).ToArray();
        Fails("feature.cone", "Wall Thickness must be less than 14.045 mm for the top to stay open", Frustum(("wall_thickness", "14.5 mm")));
        Fails("feature.cone", "Gap 1 and Thickness 1 leave no room at the top, which is open: together they must be less than 12.045 mm", Frustum(("wall_thickness", "2 mm"), ("inner_walls", "8 6")));
        // Closed, the same top is fine: the hollow comes to its own point under the cap.
        s.Call("feature.cone", Args(Frustum(("wall_thickness", "14.5 mm"), ("ends", "ClosedTop"))));
        Assert.Equal(FeatureHealth.Ok, s.Doc.Features.Last().Health, s.Doc.Features.Last().HealthMessage);
        s.Call("ed.undo");

        // What the dialog shows, in what order: the Cylinder's rows, the same names.
        foreach (var rna in new[] { RnaStruct.For<BoxFeature>(), RnaStruct.For<ConeFeature>() })
        {
            var ids = rna.Properties.Select(p => p.Identifier).ToList();
            string[] order = { "height", "hollow", "wall_thickness", "ends", "end_thickness", "inner_walls", "operation" };
            for (int i = 1; i < order.Length; i++) Assert.True(ids.IndexOf(order[i - 1]) >= 0 && ids.IndexOf(order[i - 1]) < ids.IndexOf(order[i]), $"{rna.Identifier}: {order[i - 1]} before {order[i]}: {string.Join(", ", ids)}");
        }
        var box = new BoxFeature();
        var boxRna = RnaStruct.For<BoxFeature>();
        foreach (var id in new[] { "wall_thickness", "ends", "end_thickness", "inner_walls" }) Assert.False(boxRna.Get(id).IsVisible(box), $"{id} hidden on a solid box");
        box.Hollow = true; box.Ends = CylinderEnds.ClosedTop; box.WallThickness = "3 mm";
        Assert.True(boxRna.Get("end_thickness").IsVisible(box) && box.EndThickness.Text == "3 mm", "a lid's End Thickness follows the wall");
        Assert.True(box.DialogNote!.Contains("End Thickness is the same as Wall Thickness (3 mm) until another is typed"), box.DialogNote);
    }

    [Test]
    public static void ADesignFromBeforeOpensTheSame() => Kernels.ForEach((s, _) =>
    {
        // Saved by main's build before there was a hollow box or cone (v193, e984a2f): a box 60 × 40 × 30, one 20 × 20
        // hung 10 below its plane, a truncated cone Ø40 → Ø10 × 30 and a pointed one Ø30 × 40.
        s.Open(Path.Combine(AppContext.BaseDirectory, "Data", "box_cone_v193.apx"));
        Assert.True(s.Doc.Features.All(f => f.Health == FeatureHealth.Ok), string.Join(" | ", s.Doc.Features.Select(f => f.HealthMessage)));
        Assert.True(s.Doc.Features.OfType<HollowPrimitiveFeature>().All(f => !f.Hollow && f.InnerWalls == "" && f.EndFollows && f.Ends == CylinderEnds.OpenBoth), "solid, as they were");
        var bodies = s.State.Bodies.Where(b => b.Shape != null).ToList();
        Assert.Equal(4, bodies.Count);
        double[] was = { 72000, 4000, Frustum(30, 20, 5), Frustum(40, 15, 0) };
        for (int i = 0; i < 4; i++) Assert.RelNear(was[i], Volume(s, bodies[i]), Exact(s) ? 1e-7 : 2e-2, $"body {i} as before");
        Bounds(s, bodies[1], new Vec3d(90, -10, -10), new Vec3d(110, 10, 0), "the hung box where it was");
    });

    [Test]
    public static void HollowBoxesAndConesSaveAndOpen() => Kernels.ForEach((s, _) =>
    {
        Made(s, "feature.box", ("length", "80 mm"), ("width", "60 mm"), ("height", "40 mm"), ("hollow", true), ("wall_thickness", "3 mm"), ("ends", "ClosedBottom"), ("end_thickness", "5 mm"), ("inner_walls", "4 2"));
        Made(s, "feature.cone", ("base_diameter", "80 mm"), ("height", "60 mm"), ("hollow", true), ("wall_thickness", "3 mm"), ("ends", "ClosedBottom"), ("inner_walls", "4 2"), ("x", "120 mm"));
        var names = s.State.Bodies.Select(b => b.DefaultName).ToList();
        var volumes = s.State.Bodies.Select(b => Volume(s, b)).ToList();
        Assert.Equal(4, names.Count);
        var path = Path.Combine(Path.GetTempPath(), $"hollow_box_cone_{Guid.NewGuid():N}.apx");
        s.Save(path);
        try { s.Open(path); } finally { File.Delete(path); }
        Assert.True(s.Doc.Features.All(f => f.Health == FeatureHealth.Ok), "all sound after opening");
        Assert.True(s.State.Bodies.Select(b => b.DefaultName).SequenceEqual(names), string.Join(", ", s.State.Bodies.Select(b => b.DefaultName)));
        for (int i = 0; i < volumes.Count; i++) Assert.True(Math.Abs(Volume(s, s.State.Bodies[i]) - volumes[i]) < 1e-9 * volumes[i], $"body {i}: the same volume after opening");
        var box = s.Doc.Features.OfType<BoxFeature>().Single();
        var cone = s.Doc.Features.OfType<ConeFeature>().Single();
        Assert.True(box.Hollow && !box.EndFollows && box.EndThickness.Text == "5 mm" && box.InnerWalls == "4 2" && box.Ends == CylinderEnds.ClosedBottom, "the tray as saved");
        Assert.True(cone.Hollow && cone.EndFollows && cone.EndThickness.Text == "3 mm" && cone.InnerWalls == "4 2", "the cone as saved, its end following");
        // Changing the wall carries an end that follows: the cone's floor is 4 thick now.
        Kernels.Ok(s.Call("timeline.set_property", Args(("feature", cone.Id), ("property", "wall_thickness"), ("value", "4 mm"))), s);
        var c = new Cone(40, 0, 60);
        var outer = s.State.Bodies.First(b => b.CreatedBy == cone.Id);
        Assert.RelNear(c.Solid(0, 0, 60) - c.Solid(4, 4, 60), Volume(s, outer), Tol(s), "the cone's floor followed its wall");
    });

    [Test]
    public static void FromAScript() => Kernels.ForEach((s, _) =>
    {
        var output = new ConsoleInterpreter(s).ExecuteScript("ops.feature.box(length=\"80 mm\", width=\"60 mm\", height=\"40 mm\", hollow=True, wall_thickness=\"3 mm\", ends=\"ClosedBottom\", inner_walls=\"4 2\")\nops.feature.cone(base_diameter=\"80 mm\", top_diameter=\"40 mm\", height=\"30 mm\", hollow=True, wall_thickness=\"2 mm\", inner_walls=\"3 1.5\", x=\"120 mm\")\n");
        Assert.False(output.Contains("Error"), output);
        Assert.Equal(4, s.State.Bodies.Count(b => b.Shape != null), "two trays and two rings");
        var t = new Cone(40, 20, 30);
        double trays = BoxWall(80, 60, 74, 54, 40, 3) + BoxWall(66, 46, 62, 42, 33, 3);
        double rings = t.Solid(0, 0, 30) - t.Solid(2, 0, 30) + t.Solid(5, 0, 30) - t.Solid(6.5, 0, 30);
        Assert.RelNear(trays + rings, Kernels.Volume(s), Exact(s) ? 1e-7 : 2e-2, "all four by formula");
    });
}
