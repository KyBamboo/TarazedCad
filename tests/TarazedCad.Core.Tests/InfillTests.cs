using TarazedCad.Core.Data;
using TarazedCad.Core.Features;
using TarazedCad.Core.Session;
using TarazedCad.Geometry;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>
/// Wall Infill: small hollow cells cut inside a flat wall, each turned towards a place. The volumes are worked out
/// by hand: a cell's outline area times the depth between the two skins (a ball: the ball), times the number of
/// cells. The number of cells does not depend on their shape or on where they point (the layout is by cell size
/// and web alone), so the same count has to come out for every shape and every aim.
/// </summary>
public static class InfillTests
{
    private static Dictionary<string, object?> Args(string cell, string aim = "0, 0, 0", string size = "4 mm", string skin = "0.8 mm") =>
        new() { ["cell"] = cell, ["form"] = "Flat", ["size"] = size, ["web"] = "0.8 mm", ["skin"] = skin, ["aim"] = aim, ["name"] = "Infill" };

    /// <summary>A plate 60 by 40 by 6 with triangles of 4 in it from its top face, aimed at the origin.</summary>
    private static Feature Plate(CadSession s)
    {
        Kernels.Ok(s.Call("feature.box", new Dictionary<string, object?> { ["length"] = "60 mm", ["width"] = "40 mm", ["height"] = "6 mm", ["name"] = "Plate" }), s);
        Kernels.Ok(s.Call("select.faces", new { Body = s.State.Bodies[0].Key, Normal = "+Z" }), s);
        Kernels.Ok(s.Call("feature.infill", Args("Triangle")), s);
        return s.Doc.Features.Last();
    }
    private static void Set(CadSession s, string property, string value) =>
        Kernels.Ok(s.Call("timeline.set_property", new { Feature = "Infill", Property = property, Value = value }), s);

    [Test]
    public static void EveryCellShapeInAPlate() => Kernels.ForEach((s, name) =>
    {
        if (name == "mesh") return;
        // Between skins of 0.8 a wall of 6 has 4.4 of room. A triangle 4 long: base 2.4, height 2 + 1.6, area 4.32.
        // A diamond 4 by 2: area 4. An oval 4 by 2: pi times 2 times 1. A round hole 4 across: pi times 4.
        const double room = 4.4;
        var cases = new (string Cell, double One, int Faces)[] { ("Triangle", 4.32 * room, 5), ("Diamond", 4 * room, 6), ("Oval", Math.PI * 2 * room, 3), ("Ball", Math.PI * 4 * room, 3) };
        int count = 0;
        var infill = Plate(s);
        foreach (var (cell, one, faces) in cases)
        {
            Set(s, "Cell", cell);
            Assert.Equal(FeatureHealth.Ok, infill.Health, $"{cell}: {infill.HealthMessage}");
            double gone = 60 * 40 * 6 - Kernels.Volume(s), cells = gone / one;
            Assert.Near(Math.Round(cells), cells, 1e-6, $"{cell}: a whole number of cells");
            if (count == 0) count = (int)Math.Round(cells);
            Assert.Equal(count, (int)Math.Round(cells), $"{cell}: as many cells as of the first shape");
            if (faces > 0) Assert.Equal(6 + faces * count, s.Kernel.FaceCount(s.State.Bodies[0].Shape!), $"{cell}: the plate's faces and every cell's");
        }
        Assert.Equal(92, count, "cells of 4 with webs of 0.8 on a face 60 by 40");
    });

    /// <summary>Where the cells point does not change how many there are or how much they take away; two places share the cells between them.</summary>
    [Test]
    public static void AimedAtOnePlaceOrTwo() => Kernels.ForEach((s, name) =>
    {
        if (name == "mesh") return;
        var infill = Plate(s);
        foreach (string aim in new[] { "", "0, 0, 0", "-20, 0, 0; 20, 0, 0", "100, 100, 50" })
        {
            Set(s, "Aim", aim);
            Assert.Equal(FeatureHealth.Ok, infill.Health, $"aimed at \"{aim}\": {infill.HealthMessage}");
            Assert.Near(60 * 40 * 6 - 92 * 4.32 * 4.4, Kernels.Volume(s), 1e-6, $"aimed at \"{aim}\"");
        }
        // The outline itself: the triangle's point is the corner farthest along the way it is turned, and every
        // corner is within half the size of the centre.
        foreach (var along in new[] { new Vec2d(1, 0), new Vec2d(0, -1), new Vec2d(0.6, 0.8) })
        {
            var c = new Vec2d(3, 7);
            var corners = InfillFeature.Outline(InfillCell.Triangle, c, along, 4).ToPolygon();
            Assert.Equal(3, corners.Count);
            var tip = corners.OrderByDescending(p => Vec2d.Dot(p - c, along)).First();
            Assert.Near(0, (tip - (c + along * 2)).Length, 1e-12, "the point is half the size ahead of the centre");
            foreach (var p in corners) Assert.True((p - c).Length <= 2 + 1e-12, "inside the cell's circle");
        }
        var places = InfillFeature.Places(" -20, 0, 0 ; 20 0 5.5 ");
        Assert.Equal(2, places.Count);
        Assert.Near(5.5, places[1].Z, 0);
    });

    /// <summary>
    /// The wall of a box hollowed from the top, 4 thick: cells go only where the body is 4 thick behind the face,
    /// not over the ends of the walls either side or over the floor, and none breaks through.
    /// </summary>
    [Test]
    public static void TheWallOfAHollowedBox() => Kernels.ForEach((s, name) =>
    {
        if (name == "mesh") return;
        Kernels.Ok(s.Call("feature.box", new Dictionary<string, object?> { ["length"] = "60 mm", ["width"] = "40 mm", ["height"] = "30 mm", ["name"] = "Box" }), s);
        Kernels.Ok(s.Call("select.faces", new { Body = s.State.Bodies[0].Key, Normal = "+Z" }), s);
        Kernels.Ok(s.Call("feature.shell", new Dictionary<string, object?> { ["thickness"] = "4 mm" }), s);
        double before = Kernels.Volume(s);
        int faces = s.Kernel.FaceCount(s.State.Bodies[0].Shape!);
        Kernels.Ok(s.Call("select.faces", new { Body = s.State.Bodies[0].Key, Normal = "+X" }), s);
        Kernels.Ok(s.Call("feature.infill", Args("Diamond", "0, 0, 100")), s);
        var infill = s.Doc.Features.Last();
        Assert.Equal(FeatureHealth.Ok, infill.Health, infill.HealthMessage);
        // (A wall of 4 has 2.4 of room between skins of 0.8.)
        double cells = (before - Kernels.Volume(s)) / (4 * 2.4);
        Assert.Near(Math.Round(cells), cells, 1e-6, "a whole number of cells");
        Assert.True(cells > 20, $"cells in the wall ({cells:0.#})");
        Assert.Equal(faces + 6 * (int)Math.Round(cells), s.Kernel.FaceCount(s.State.Bodies[0].Shape!), "the box's faces and every cell's");
        // The cells stand over the hollow only: 4 from each end of the face and 4 up from the bottom. Counted from
        // the body's size: no part of the body within 0.8 of its outside is gone.
        var box = s.Kernel.Bounds(s.State.Bodies[0].Shape!);
        Assert.Near(60, box.Max.X - box.Min.X, 1e-9); Assert.Near(30, box.Max.Z - box.Min.Z, 1e-9);
    });

    /// <summary>
    /// Round cells, each a shape of its own that points anywhere in space. In a plate 6 thick with skins of 0.8 a
    /// cell of 4 fits in one layer, at the same 92 places as the flat ones. Half its size is r = 2: the cone is
    /// 1.2 at its base and 3.6 long, the double cone 4 long and 2 across, the egg an ellipse 4 by 2 turned about
    /// its long way, the ball 4 across.
    /// </summary>
    [Test]
    public static void RoundCellsThatPointAnywhereInSpace() => Kernels.ForEach((s, name) =>
    {
        if (name == "mesh") return;
        var infill = Plate(s);
        Set(s, "Form", "Round");
        double cone = Math.PI * 1.2 * 1.2 * 3.6 / 3;
        var cases = new (string Cell, double One)[] { ("Triangle", cone), ("Diamond", 2 * Math.PI * 1 * 1 * 2 / 3), ("Oval", 4.0 / 3 * Math.PI * 2 * 1 * 1), ("Ball", 4.0 / 3 * Math.PI * 8) };
        foreach (var (cell, one) in cases)
        {
            Set(s, "Cell", cell);
            Assert.Equal(FeatureHealth.Ok, infill.Health, $"{cell}: {infill.HealthMessage}");
            Assert.Near(60 * 40 * 6 - 92 * one, Kernels.Volume(s), 1e-5, $"{cell}: 92 cells");
        }
        // Which way they point shows in where the body's weight is. A cone's own middle is 0.7 behind the middle of
        // its ball (a quarter of its length from its base). Aimed at a place far above the plate every cone points
        // up, so what is missing sits 0.7 below half way and the plate's middle is higher than half way; aimed
        // far below, lower by the same; aimed far along the plate, neither.
        Set(s, "Cell", "Triangle");
        double plate = 60 * 40 * 6, gone = 92 * cone;
        double mid = s.Kernel.Bounds(s.State.Bodies[0].Shape!).Center.Z;
        foreach (var (aim, behind) in new[] { ("0, 0, 1e7", -0.7), ("0, 0, -1e7", 0.7), ("1e7, 0, 3", 0.0) })
        {
            Set(s, "Aim", aim);
            Assert.Equal(FeatureHealth.Ok, infill.Health, $"aimed at {aim}: {infill.HealthMessage}");
            double z = s.Kernel.MassProperties(s.State.Bodies[0].Shape!).Centroid.Z - mid;
            Assert.Near(-gone * behind / (plate - gone), z, 1e-5, $"aimed at {aim}: where the plate's weight is");
        }
    });

    /// <summary>
    /// A wall with room for more than one layer gets them, each set into the hollows of the one before; and cells
    /// that shrink towards the place they point at are packed more closely there.
    /// </summary>
    [Test]
    public static void LayersAndCellsThatShrink() => Kernels.ForEach((s, name) =>
    {
        if (name == "mesh") return;
        Kernels.Ok(s.Call("feature.box", new Dictionary<string, object?> { ["length"] = "60 mm", ["width"] = "40 mm", ["height"] = "12 mm", ["name"] = "Plate" }), s);
        Kernels.Ok(s.Call("select.faces", new { Body = s.State.Bodies[0].Key, Normal = "+Z" }), s);
        var args = Args("Ball"); args["form"] = "Round";
        Kernels.Ok(s.Call("feature.infill", args), s);
        var infill = s.Doc.Features.Last();
        Assert.Equal(FeatureHealth.Ok, infill.Health, infill.HealthMessage);
        // Between skins of 0.8 a wall of 12 has 10.4 of room: balls of 4 a web of 0.8 apart stack 3.92 apart, two layers.
        double ball = 4.0 / 3 * Math.PI * 8, balls = (60 * 40 * 12 - Kernels.Volume(s)) / ball;
        Assert.Near(Math.Round(balls), balls, 1e-6, "a whole number of balls");
        Assert.True(Math.Round(balls) > 92 + 60 && Math.Round(balls) <= 2 * 92, $"two layers of balls ({balls:0.#})");
        int faces = s.Kernel.FaceCount(s.State.Bodies[0].Shape!);

        // Shrinking to 1.5 at a place in the middle of the plate, full size again 20 away: more cells, each between
        // the two sizes.
        Set(s, "Aim", "0, 0, 6"); Set(s, "Smallest", "1.5 mm"); Set(s, "Within", "20 mm");
        Assert.Equal(FeatureHealth.Ok, infill.Health, infill.HealthMessage);
        int count = s.Kernel.FaceCount(s.State.Bodies[0].Shape!) - 6;
        Assert.True(count > faces - 6, $"more cells when they shrink ({count} against {faces - 6})");
        double taken = 60 * 40 * 12 - Kernels.Volume(s);
        Assert.True(taken > count * 4.0 / 3 * Math.PI * 0.75 * 0.75 * 0.75 && taken < count * ball, "every cell between the smallest and the largest");
    });

    /// <summary>
    /// A wall that is not flat: a tube 60 across and 40 high with a wall of 6, open at the top. Both its round faces
    /// are picked (the outside and the inside of the one wall); the wall is filled once, with balls laid in rings
    /// round it. A wall 6 thick has room for one layer of balls of 4; half way through it is 27 from the middle
    /// line and about 31 high between the skins, which at a ball and a web apart is room for some 260.
    /// </summary>
    [Test]
    public static void ARoundWall() => Kernels.ForEach((s, name) =>
    {
        if (name == "mesh") return;
        Kernels.Ok(s.Call("feature.cylinder", new Dictionary<string, object?> { ["diameter"] = "60 mm", ["height"] = "40 mm", ["name"] = "Post" }), s);
        Kernels.Ok(s.Call("select.faces", new { Body = s.State.Bodies[0].Key, Normal = "+Z" }), s);
        Kernels.Ok(s.Call("feature.shell", new Dictionary<string, object?> { ["thickness"] = "6 mm" }), s);
        double before = Kernels.Volume(s);
        int faces = s.Kernel.FaceCount(s.State.Bodies[0].Shape!);
        Kernels.Ok(s.Call("select.faces", new { Body = s.State.Bodies[0].Key, Normal = "cylinder" }), s);
        var args = Args("Ball", "0, 0, 100"); args["form"] = "Round";
        Kernels.Ok(s.Call("feature.infill", args), s);
        var infill = s.Doc.Features.Last();
        Assert.Equal(FeatureHealth.Ok, infill.Health, infill.HealthMessage);
        double balls = (before - Kernels.Volume(s)) / (4.0 / 3 * Math.PI * 8);
        Assert.Near(Math.Round(balls), balls, 1e-5, "a whole number of balls");
        Assert.True(Math.Round(balls) >= 200 && Math.Round(balls) <= 290, $"balls in the tube's wall ({balls:0.#})");
        Assert.Equal(faces + (int)Math.Round(balls) * (s.Kernel.FaceCount(s.State.Bodies[0].Shape!) - faces) / (int)Math.Round(balls), s.Kernel.FaceCount(s.State.Bodies[0].Shape!), "every ball a hollow of its own");
        // Flat cells are cut straight through, which a round wall has no straight through for.
        Set(s, "Form", "Flat");
        Assert.Equal(FeatureHealth.Error, infill.Health);
        Assert.True((infill.HealthMessage ?? "").Contains("needs a flat wall"), infill.HealthMessage);
    });

    /// <summary>Cells aimed at a sketch point picked in the view: the same body as aimed at the same place typed.</summary>
    [Test]
    public static void AimedAtASketchPoint() => Kernels.ForEach((s, name) =>
    {
        if (name == "mesh") return;
        // A sketch 43 above the origin plane with a point at 12, -7.
        Kernels.Ok(s.Call("feature.construction_plane", new Dictionary<string, object?> { ["mode"] = "Offset", ["reference"] = "XY", ["distance"] = "43 mm" }), s);
        Kernels.Ok(s.Call("sketch.create", new { Plane = s.Doc.Features.Last().Id }), s);
        Kernels.Ok(s.Call("sketch.point", new { X = 12.0, Y = -7.0 }), s);
        var sketch = s.ActiveSketch!;
        Kernels.Ok(s.Call("sketch.finish"), s);
        var infill = (InfillFeature)Plate(s);
        Set(s, "Form", "Round"); Set(s, "Aim", "12, -7, 43");
        var typed = s.Kernel.MassProperties(s.State.Bodies[0].Shape!);
        // The same place, picked instead of typed.
        infill.AimPoints.Add(new SketchPointRef(sketch.Id, sketch.Model.Points.Last().Id));
        Set(s, "Aim", "");
        Assert.Equal(FeatureHealth.Ok, infill.Health, infill.HealthMessage);
        var picked = s.Kernel.MassProperties(s.State.Bodies[0].Shape!);
        Assert.Near(typed.Volume, picked.Volume, 1e-6, "volume");
        Assert.Near(0, (typed.Centroid - picked.Centroid).Length, 1e-9, "where the weight is");
    });

    /// <summary>
    /// Printable. A ball's roof is the cap of it that is nearer level than 45 degrees, 0.71 of the ball across: a
    /// ball of 8 leaves 5.7 to bridge, more than the 5 allowed, and is refused; the Drop of the same size (a ball
    /// with a roof at 45 degrees) is made, at whatever limit. A cone has a flat roof only when it points down.
    /// </summary>
    [Test]
    public static void RoofsThePrinterCanBridge() => Kernels.ForEach((s, name) =>
    {
        if (name == "mesh") return;
        Kernels.Ok(s.Call("feature.box", new Dictionary<string, object?> { ["length"] = "60 mm", ["width"] = "40 mm", ["height"] = "12 mm", ["name"] = "Plate" }), s);
        Kernels.Ok(s.Call("select.faces", new { Body = s.State.Bodies[0].Key, Normal = "+Z" }), s);
        var args = Args("Ball", size: "8 mm"); args["form"] = "Round";
        s.Call("feature.infill", args);
        var infill = s.Doc.Features.Last();
        Assert.Equal(FeatureHealth.Error, infill.Health, "balls of 8 under a limit of 5");
        Assert.True((infill.HealthMessage ?? "").Contains("Longest Bridge"), infill.HealthMessage);
        // (8 times the sine of 45 degrees is 5.657.)
        Set(s, "Bridge", "5.65 mm");
        Assert.Equal(FeatureHealth.Error, infill.Health, "balls of 8 under a limit of 5.65");
        Set(s, "Bridge", "5.66 mm");
        Assert.Equal(FeatureHealth.Ok, infill.Health, infill.HealthMessage);
        Set(s, "Bridge", "0.5 mm"); Set(s, "Cell", "Drop");
        Assert.Equal(FeatureHealth.Ok, infill.Health, infill.HealthMessage);
        // The drop: a ball of radius R = 8 / (1 + root 2) up to where its side is at 45 degrees (R / root 2 above its
        // middle), and a cone from there to the point, R / root 2 higher.
        double R = 8 / (1 + Math.Sqrt(2)), cap = R - R / Math.Sqrt(2);
        double drop = 4.0 / 3 * Math.PI * R * R * R - Math.PI * cap * cap * (3 * R - cap) / 3 + Math.PI * (R * R / 2) * (R / Math.Sqrt(2)) / 3;
        double drops = (60 * 40 * 12 - Kernels.Volume(s)) / drop;
        Assert.Near(Math.Round(drops), drops, 1e-5, "a whole number of drops");
        Assert.True(drops > 10, $"drops ({drops:0.#})");
        // Printed the other way up the drops turn over with it; the body is the same but for that.
        double z = s.Kernel.MassProperties(s.State.Bodies[0].Shape!).Centroid.Z;
        Set(s, "PrintUp", "MinusZ");
        Assert.Equal(FeatureHealth.Ok, infill.Health, infill.HealthMessage);
        double mid = s.Kernel.Bounds(s.State.Bodies[0].Shape!).Center.Z;
        Assert.Near(mid - z, s.Kernel.MassProperties(s.State.Bodies[0].Shape!).Centroid.Z - mid, 1e-6, "turned over");
        // Cones 4 long: pointing up no roof at all; pointing down their flat base, 2.4 across, is the roof.
        Set(s, "PrintUp", "Z"); Set(s, "Size", "4 mm"); Set(s, "Cell", "Triangle"); Set(s, "Aim", "0, 0, 1e7");
        Assert.Equal(FeatureHealth.Ok, infill.Health, infill.HealthMessage);
        Set(s, "Aim", "0, 0, -1e7"); Set(s, "Bridge", "1 mm");
        Assert.Equal(FeatureHealth.Error, infill.Health, "cones pointing down under a limit of 1");
        Set(s, "Bridge", "2.39 mm");
        Assert.Equal(FeatureHealth.Error, infill.Health, "cones pointing down under a limit of 2.39");
        Set(s, "Bridge", "2.41 mm");
        Assert.Equal(FeatureHealth.Ok, infill.Health, infill.HealthMessage);
        // The same worked out for a cone lying level: the strip along its top is 0.4 of its size at the base.
        Assert.Near(0.6 * 4 * Math.Sqrt(1 - Math.Pow(0.70710678 / Math.Cos(Math.Atan(1.0 / 3)), 2)), InfillFeature.Roof(InfillCell.Triangle, true, 4, Vec3d.UnitX, Vec3d.UnitZ, 0), 1e-9);
        Assert.Near(0, InfillFeature.Roof(InfillCell.Drop, true, 4, Vec3d.UnitZ, Vec3d.UnitZ, 0), 0);
    });

    [Test]
    public static void WhatCannotBeDoneIsSaid() => Kernels.ForEach((s, name) =>
    {
        if (name == "mesh") return;
        var infill = Plate(s);
        string Refused(string property, string value, string back)
        {
            Set(s, property, value);
            Assert.Equal(FeatureHealth.Error, infill.Health, $"{property} = {value}");
            string said = infill.HealthMessage ?? "";
            Set(s, property, back);
            Assert.Equal(FeatureHealth.Ok, infill.Health, infill.HealthMessage);
            return said;
        }
        Assert.True(Refused("Skin", "3 mm", "0.8 mm").Contains("leaves no room"), "skins that meet");
        Assert.True(Refused("Size", "80 mm", "4 mm").Contains("no cell fits"), "a cell larger than the face");
        Assert.True(Refused("Aim", "1, 2", "").Contains("is not a place"), "an aim that is not three numbers");
    });
}
