using TarazedCad.Core.Data;
using TarazedCad.Core.Features;
using TarazedCad.Core.Serialization;
using TarazedCad.Core.Session;
using TarazedCad.Kernel;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>
/// Wall Infill, Cell: Struts. A wall's core emptied in bays and tied from skin to skin by slanted struts.
///
/// What matters is that it prints, and that is judged here from the finished body's mesh alone, knowing nothing of
/// how the struts were laid out: every triangle of the skin that faces down flatter than 45 degrees would have to
/// be printed over nothing. In a wall that stands there may be none (but the part's own underside on the bed);
/// in a wall that lies there is the skin on top, and no piece of it may be wider than Longest Bridge.
/// </summary>
public static class StrutTests
{
    private static Feature Wall(CadSession s, string length, string width, string height, string normal, string up = "Z")
    {
        Kernels.Ok(s.Call("feature.box", new Dictionary<string, object?> { ["length"] = length, ["width"] = width, ["height"] = height, ["name"] = "Wall" }), s);
        Kernels.Ok(s.Call("select.faces", new { Body = s.State.Bodies[0].Key, Normal = normal }), s);
        Kernels.Ok(s.Call("feature.infill", new Dictionary<string, object?> { ["cell"] = "Struts", ["name"] = "Infill" }), s);
        var infill = s.Doc.Features.Last();
        if (up != "Z") Set(s, "PrintUp", up);
        Assert.Equal(FeatureHealth.Ok, infill.Health, infill.HealthMessage);
        return infill;
    }
    private static void Set(CadSession s, string property, string value) =>
        Kernels.Ok(s.Call("timeline.set_property", new { Feature = "Infill", Property = property, Value = value }), s);

    /// <summary>
    /// The triangles of the body's skin that face down flatter than 45 degrees and are not on the bed: how many,
    /// and the widest of them measured along a direction.
    /// </summary>
    private static (int Count, double Widest) Overhangs(CadSession s, Vec3d up, Vec3d across, double limit = 45)
    {
        double flat = Math.Cos(limit * Math.PI / 180);
        var mesh = s.Kernel.Tessellate(s.State.Bodies[0].Shape!, TessellationOptions.Fine);
        double bed = double.MaxValue;
        for (int t = 0; t < mesh.TriangleCount; t++) { var (a, b, c) = mesh.Triangle(t); bed = Math.Min(bed, Math.Min(Vec3d.Dot(a, up), Math.Min(Vec3d.Dot(b, up), Vec3d.Dot(c, up)))); }
        int count = 0; double widest = 0;
        for (int t = 0; t < mesh.TriangleCount; t++)
        {
            var (a, b, c) = mesh.Triangle(t);
            var n = Vec3d.Cross(b - a, c - a);
            if (!(n.Length > 0) || Vec3d.Dot(n.Normalized(), up) > -flat - 1e-5) continue;
            if (Math.Max(Vec3d.Dot(a, up), Math.Max(Vec3d.Dot(b, up), Vec3d.Dot(c, up))) <= bed + 1e-6) continue;
            count++;
            double[] at = { Vec3d.Dot(a, across), Vec3d.Dot(b, across), Vec3d.Dot(c, across) };
            widest = Math.Max(widest, at.Max() - at.Min());
        }
        return (count, widest);
    }

    /// <summary>
    /// A wall 60 long, 40 high and 6 thick, standing. Worked out by hand: between skins of 0.8 the core is 4.4, so a
    /// strut at 45 degrees goes 4.4 up the wall as it crosses and stands on a skin for 0.8 times root 2 (1.131).
    /// Up the wall there is 40 less two skins less one lean, 34, which is one bay (three turns of the zigzag would
    /// be 36.9). Along it 58.4 for three bays and two webs: 18.933 each. A bay has five columns of struts 4 apart.
    /// A strut coming back takes 4.4 + 4.4 + 1.131 = 9.931 of the bay's height and one going in 1.131; a turn of
    /// both with a web of gap either side of each is 12.663, so 34 has room for two that come back and the one
    /// going in between them: three struts a column, fifteen a bay. Each strut is its foot times the core times
    /// its width. The bay's top slopes at 45 degrees with the struts, its floor is level: so seen from the side it
    /// is the slanted box 34 by 4.4 and, under it, the wedge 4.4 by 4.4 halved.
    /// </summary>
    [Test]
    public static void AStandingWallNeedsNoSupport() => Kernels.ForEach((s, name) =>
    {
        if (name == "mesh") return;
        Wall(s, "60 mm", "6 mm", "40 mm", "-Y");
        const double core = 4.4, web = 0.8;
        double foot = web * Math.Sqrt(2), up = 40 - 1.6 - core, along = (60 - 1.6 - 2 * web) / 3;
        double bay = (up * core + core * core / 2) * along - 15 * foot * core * web;
        Assert.Near(60 * 6 * 40 - 3 * bay, Kernels.Volume(s), 1e-6, "three bays, fifteen struts in each");
        Assert.Equal(6 + 3 * (6 + 4 * 15), s.Kernel.FaceCount(s.State.Bodies[0].Shape!), "a bay's six faces and four for each strut");
        Assert.Equal(0, Overhangs(s, Vec3d.UnitZ, Vec3d.UnitX).Count, "nothing faces down flatter than 45 degrees");
        // More than half of the wall is air, skins and all; of the core (what is inside the skin all round), nine tenths.
        Assert.True(3 * bay > 0.89 * 58.4 * 38.4 * core, "nine tenths of the core is empty");

        // Printed on its end instead (X up) it still stands, and the struts are turned to rise that way.
        Set(s, "PrintUp", "X");
        Assert.Equal(FeatureHealth.Ok, s.Doc.Features.Last().Health, s.Doc.Features.Last().HealthMessage);
        Assert.Equal(0, Overhangs(s, Vec3d.UnitX, Vec3d.UnitZ).Count, "X up: nothing faces down flatter than 45 degrees");
        Assert.Equal(1, Overhangs(s, Vec3d.UnitZ, Vec3d.UnitX).Count > 0 ? 1 : 0, "(and judged with Z up that one would not print: the struts did turn)");
    });

    /// <summary>
    /// The same wall lying flat. The skin on top is a roof: it is held up by ribs, not bars, and no piece of it is
    /// wider than Longest Bridge, whatever that is set to, down to a web.
    /// </summary>
    [Test]
    public static void ALyingWallIsBridgedFromRibToRib() => Kernels.ForEach((s, name) =>
    {
        if (name == "mesh") return;
        var infill = Wall(s, "60 mm", "40 mm", "6 mm", "+Z");
        double before = double.MaxValue;
        foreach (var (bridge, most) in new[] { ("5 mm", 5.0), ("3 mm", 3.0), ("1 mm", 1.0) })
        {
            Set(s, "Bridge", bridge);
            Assert.Equal(FeatureHealth.Ok, infill.Health, $"{bridge}: {infill.HealthMessage}");
            // (The ribs run along Y or along X: the roof's pieces are narrow one way.)
            double widest = Math.Min(Overhangs(s, Vec3d.UnitZ, Vec3d.UnitX).Widest, Overhangs(s, Vec3d.UnitZ, Vec3d.UnitY).Widest);
            Assert.True(Overhangs(s, Vec3d.UnitZ, Vec3d.UnitX).Count > 0, $"{bridge}: there is a roof");
            Assert.True(widest <= most + 1e-6, $"{bridge}: the widest piece of roof is {widest:0.###}");
            Assert.True(widest > 0.5 * most, $"{bridge}: and it is used ({widest:0.###})");
            double gone = 60 * 40 * 6 - Kernels.Volume(s);
            Assert.True(gone < before, $"{bridge}: closer ribs leave less air ({gone:0.#})");
            before = gone;
        }
        Set(s, "Bridge", "5 mm");
        Assert.True(60 * 40 * 6 - Kernels.Volume(s) > 0.74 * 58.4 * 38.4 * 4.4, "three quarters of the core is empty");
        // Narrower than the gap between two ribs it cannot be.
        Set(s, "Bridge", "0.5 mm");
        Assert.Equal(FeatureHealth.Error, infill.Health, "a bridge of half a web");
        Assert.True((infill.HealthMessage ?? "").Contains("has to be bridged for 0.8 mm"), infill.HealthMessage ?? "");
        // Printed the other way up the roof is the other skin; printed on edge there is none.
        Set(s, "Bridge", "5 mm"); Set(s, "PrintUp", "MinusZ");
        Assert.True(Overhangs(s, -Vec3d.UnitZ, Vec3d.UnitX).Count > 0 && Math.Min(Overhangs(s, -Vec3d.UnitZ, Vec3d.UnitX).Widest, Overhangs(s, -Vec3d.UnitZ, Vec3d.UnitY).Widest) <= 5 + 1e-6, "the other way up");
        Set(s, "PrintUp", "X");
        Assert.Equal(0, Overhangs(s, Vec3d.UnitX, Vec3d.UnitZ).Count, "on edge: nothing faces down flatter than 45 degrees");
    });

    /// <summary>
    /// A round plate: the bays are fitted to what is there, smaller towards the rim. Every corner of every hollow is
    /// a skin inside the rim.
    /// </summary>
    [Test]
    public static void BaysAreFittedToARoundPlate() => Kernels.ForEach((s, name) =>
    {
        if (name == "mesh") return;
        Kernels.Ok(s.Call("feature.cylinder", new Dictionary<string, object?> { ["diameter"] = "60 mm", ["height"] = "6 mm", ["name"] = "Disc" }), s);
        Kernels.Ok(s.Call("select.faces", new { Body = s.State.Bodies[0].Key, Normal = "+Z" }), s);
        Kernels.Ok(s.Call("feature.infill", new Dictionary<string, object?> { ["cell"] = "Struts", ["name"] = "Infill" }), s);
        var infill = s.Doc.Features.Last();
        Assert.Equal(FeatureHealth.Ok, infill.Health, infill.HealthMessage);
        var mesh = s.Kernel.Tessellate(s.State.Bodies[0].Shape!, TessellationOptions.Fine);
        var bounds = s.Kernel.Bounds(s.State.Bodies[0].Shape!);
        Vec3d middle = (bounds.Min + bounds.Max) * 0.5;
        double furthest = 0;
        for (int t = 0; t < mesh.TriangleCount; t++)
        {
            var (a, b, c) = mesh.Triangle(t);
            foreach (var p in new[] { a, b, c })
            {
                // (Inside the plate: not on its top, its bottom or its rim.)
                double out_ = Math.Sqrt((p.X - middle.X) * (p.X - middle.X) + (p.Y - middle.Y) * (p.Y - middle.Y));
                if (p.Z < bounds.Min.Z + 1e-6 || p.Z > bounds.Max.Z - 1e-6 || out_ > 30 - 0.02) continue;
                Assert.True(p.Z >= bounds.Min.Z + 0.8 - 1e-6 && p.Z <= bounds.Max.Z - 0.8 + 1e-6, "between the skins");
                furthest = Math.Max(furthest, out_);
            }
        }
        Assert.True(furthest <= 30 - 0.8 + 1e-6, $"a skin inside the rim ({furthest:0.###})");
        Assert.True(furthest > 30 - 0.8 - 6, $"and close up to it ({furthest:0.###})");
        double gone = Math.PI * 900 * 6 - Kernels.Volume(s);
        // (Rows one turn of the zigzag high, each as long as the rim lets it be: nearly three fifths of the core,
        // against three quarters in a square plate. With square bays cut in four where they did not fit it was two fifths.)
        Assert.True(gone > 0.55 * Math.PI * 29.2 * 29.2 * 4.4, $"more than half the core of a round plate is empty ({gone:0.#})");
        Assert.True(Math.Min(Overhangs(s, Vec3d.UnitZ, Vec3d.UnitX).Widest, Overhangs(s, Vec3d.UnitZ, Vec3d.UnitY).Widest) <= 5 + 1e-6, "the roof is bridged");
    });

    /// <summary>
    /// The wall of a hollowed box is emptied only where it is a wall: not where it runs into the next wall or the floor.
    /// </summary>
    [Test]
    public static void TheWallOfAHollowedBox() => Kernels.ForEach((s, name) =>
    {
        if (name == "mesh") return;
        Kernels.Ok(s.Call("feature.box", new Dictionary<string, object?> { ["length"] = "60 mm", ["width"] = "40 mm", ["height"] = "30 mm", ["name"] = "Box" }), s);
        Kernels.Ok(s.Call("select.faces", new { Body = s.State.Bodies[0].Key, Normal = "+Z" }), s);
        Kernels.Ok(s.Call("feature.shell", new Dictionary<string, object?> { ["thickness"] = "6 mm" }), s);
        double hollowed = Kernels.Volume(s);
        Kernels.Ok(s.Call("select.faces", new { Body = s.State.Bodies[0].Key, Normal = "-Y" }), s);
        Kernels.Ok(s.Call("feature.infill", new Dictionary<string, object?> { ["cell"] = "Struts", ["name"] = "Infill" }), s);
        var infill = s.Doc.Features.Last();
        Assert.Equal(FeatureHealth.Ok, infill.Health, infill.HealthMessage);
        double one = hollowed - Kernels.Volume(s);
        // The wall between the two side walls and above the floor is 48 by 24; its core, less skins all round, 46.4 by 22.4 by 4.4.
        Assert.True(one > 0.5 * 46.4 * 22.4 * 4.4 && one < 46.4 * 22.4 * 4.4, $"the wall's core, and no more ({one:0.#})");
        Assert.Equal(0, Overhangs(s, Vec3d.UnitZ, Vec3d.UnitX).Count, "nothing faces down flatter than 45 degrees");
    });

    /// <summary>
    /// The wall of an upright tube, 60 across, 40 high, 6 thick. By hand: the core runs from 24.8 to 29.2 from the
    /// middle line, its middle at 27. Up the wall there is 34 for one bay, as in the flat wall of the same height.
    /// Round it, eight bays (the middle of the core is 169.6 round, a bay and its web about 20.8), each the eighth
    /// of a turn less a web measured on the inner skin. A slanted box turned about a line takes up its outline's
    /// area times how far its middle travels (Pappus): 34 x 4.4, at 27 from the line, and under it the wedge that
    /// the level floor adds, 4.4 x 4.4 halved, whose middle is a third of the way out from the inner skin where
    /// two of its corners are: (29.2 + 24.8 + 24.8) / 3. A bay has five columns of five struts, and a strut turned
    /// through a web at its middle is, the same way, exactly the strut of the flat wall: foot x core x web.
    /// </summary>
    [Test]
    public static void ARoundPostStandingUp() => Kernels.ForEach((s, name) =>
    {
        if (name == "mesh") return;
        Kernels.Ok(s.Call("feature.cylinder", new Dictionary<string, object?> { ["diameter"] = "60 mm", ["height"] = "40 mm", ["name"] = "Post" }), s);
        Kernels.Ok(s.Call("select.faces", new { Body = s.State.Bodies[0].Key, Normal = "+Z" }), s);
        Kernels.Ok(s.Call("feature.shell", new Dictionary<string, object?> { ["thickness"] = "6 mm" }), s);
        double hollowed = Kernels.Volume(s);
        // (Both faces of the wall are picked, its outside and its inside: it is emptied once.)
        Kernels.Ok(s.Call("select.faces", new { Body = s.State.Bodies[0].Key, Normal = "cylinder" }), s);
        Kernels.Ok(s.Call("feature.infill", new Dictionary<string, object?> { ["cell"] = "Struts", ["name"] = "Infill" }), s);
        var infill = s.Doc.Features.Last();
        Assert.Equal(FeatureHealth.Ok, infill.Health, infill.HealthMessage);
        const double core = 4.4, web = 0.8, middle = 27;
        double turn = 2 * Math.PI / 8 - web / 24.8;
        double bay = (34 * core * middle + core * core / 2 * (29.2 + 24.8 + 24.8) / 3) * turn - 25 * (web * Math.Sqrt(2)) * core * web;
        Assert.Near(hollowed - 8 * bay, Kernels.Volume(s), 1e-5, "eight bays, twenty-five struts in each");
        // (A slope of exactly 45 degrees, drawn in flat triangles round a bend, comes out a tenth of a degree either side.)
        Assert.Equal(0, Overhangs(s, Vec3d.UnitZ, Vec3d.UnitX, 44.5).Count, "nothing faces down flatter than 45 degrees");
        // Lying on its side the wall is roof at the top and floor at the bottom: not done, and said.
        Set(s, "PrintUp", "X");
        Assert.Equal(FeatureHealth.Error, infill.Health, "a post on its side");
        Assert.True((infill.HealthMessage ?? "").Contains("stands upright"), infill.HealthMessage ?? "");
    });

    /// <summary>
    /// A post with a dome on it, hollowed: bars in the post and in the dome up to half way to its top, where the wall
    /// still stands; above that ribs running round, the roof bridged from one to the next within Longest Bridge.
    /// Judged from the mesh: every face that looks down flatter than 45 degrees, other than the body's own (the bed
    /// and the inside of the dome, which are 6 from the outside and not between the skins), is higher than half way
    /// up the dome, and none is further across, measured up the dome, than the limit.
    /// </summary>
    [Test]
    public static void ADomeIsBarsBelowAndRibsAbove() => Kernels.ForEach((s, name) =>
    {
        if (name == "mesh") return;
        Kernels.Ok(s.Call("feature.cylinder", new Dictionary<string, object?> { ["diameter"] = "60 mm", ["height"] = "50 mm", ["name"] = "Post" }), s);
        Kernels.Ok(s.Call("select.edges", new { Body = s.State.Bodies[0].Key, Kind = "circular", Where = "top" }), s);
        Kernels.Ok(s.Call("feature.fillet", new Dictionary<string, object?> { ["radius"] = "30 mm" }), s);
        Assert.Near(Math.PI * 900 * 20 + 2.0 / 3 * Math.PI * 27000, Kernels.Volume(s), 1e-3, "a post with a dome on it");
        Kernels.Ok(s.Call("select.faces", new { Body = s.State.Bodies[0].Key, Normal = "-Z" }), s);
        Kernels.Ok(s.Call("feature.shell", new Dictionary<string, object?> { ["thickness"] = "6 mm" }), s);
        double hollowed = Kernels.Volume(s);
        Kernels.Ok(s.Call("select.faces", new { Body = s.State.Bodies[0].Key, Normal = "cylinder" }), s);
        Kernels.Ok(s.Call("select.faces", new { Body = s.State.Bodies[0].Key, Normal = "sphere", Extend = true }), s);
        Kernels.Ok(s.Call("feature.infill", new Dictionary<string, object?> { ["cell"] = "Struts", ["name"] = "Infill" }), s);
        var infill = s.Doc.Features.Last();
        Assert.Equal(FeatureHealth.Ok, infill.Health, infill.HealthMessage);
        var bounds = s.Kernel.Bounds(s.State.Bodies[0].Shape!);
        var centre = new Vec3d(0.5 * (bounds.Min.X + bounds.Max.X), 0.5 * (bounds.Min.Y + bounds.Max.Y), bounds.Max.Z - 30);
        foreach (var (bridge, most) in new[] { ("5 mm", 5.0), ("3 mm", 3.0) })
        {
            Set(s, "Bridge", bridge);
            Assert.Equal(FeatureHealth.Ok, infill.Health, $"{bridge}: {infill.HealthMessage}");
            Assert.True(hollowed - Kernels.Volume(s) > 0.5 * hollowed, $"{bridge}: half of the hollowed body is taken out ({hollowed - Kernels.Volume(s):0.#} of {hollowed:0.#})");
            var mesh = s.Kernel.Tessellate(s.State.Bodies[0].Shape!, TessellationOptions.Fine);
            int roofs = 0;
            for (int t = 0; t < mesh.TriangleCount; t++)
            {
                var (a, b, c) = mesh.Triangle(t);
                var n = Vec3d.Cross(b - a, c - a);
                if (!(n.Length > 1e-9) || n.Normalized().Z > -Math.Cos(44.5 * Math.PI / 180)) continue;
                // Between the skins: further than a skin less a hair from both the outside (30 from the middle of
                // the dome, or from the post's middle line) and the inside (24).
                double[] out_ = new[] { a, b, c }.Select(p => p.Z >= centre.Z ? Vec3d.Distance(p, centre) : Math.Sqrt((p.X - centre.X) * (p.X - centre.X) + (p.Y - centre.Y) * (p.Y - centre.Y))).ToArray();
                if (a.Z < bounds.Min.Z + 1e-6 || out_.Max() < 24 + 0.5) continue;
                Assert.True(out_.Max() <= 30 - 0.7 && out_.Min() >= 24 + 0.7, "the roofs are between the skins");
                roofs++;
                double[] up = new[] { a, b, c }.Select(p => Math.Asin(Math.Clamp((p.Z - centre.Z) / Vec3d.Distance(p, centre), -1, 1))).ToArray();
                Assert.True(up.Min() > Math.PI / 4 - 0.02, $"{bridge}: a roof below half way up the dome, at {up.Min() * 180 / Math.PI:0.#} degrees");
                Assert.True((up.Max() - up.Min()) * 29.2 <= most + 1e-3, $"{bridge}: a piece of roof {(up.Max() - up.Min()) * 29.2:0.###} across");
            }
            Assert.True(roofs > 0, $"{bridge}: there are roofs");
        }
    });

    /// <summary>
    /// Show Inside: the picked body is to be drawn see-through for as long as it is ticked (Feature.SeeThrough, which
    /// the viewport reads). It changes nothing of the body, nothing is built again when it is ticked (it is a
    /// ViewOnly setting, left out of the evaluator's key), and only the tick itself goes into the saved design.
    /// </summary>
    [Test]
    public static void ShowInsideOnlyChangesHowItIsDrawn() => Kernels.ForEach((s, name) =>
    {
        if (name == "mesh") return;
        var infill = Wall(s, "60 mm", "6 mm", "40 mm", "-Y");
        double volume = Kernels.Volume(s);
        Assert.Equal(0, infill.SeeThrough.Count(), "not ticked: nothing is asked to be see-through");
        Set(s, "ShowInside", "true");
        infill = s.Doc.Features.Last();
        Assert.Equal(FeatureHealth.Ok, infill.Health, infill.HealthMessage);
        Assert.Equal(s.State.Bodies[0].Key, string.Join(",", infill.SeeThrough), "ticked: the body whose face was picked");
        Assert.Near(volume, Kernels.Volume(s), 1e-9, "the body is the same");
        Assert.Equal(0, s.Result!.Recomputed, "and nothing was built again for it: the setting is no part of the feature's key");
        var saved = Json.Serialize<Feature>(infill, compact: true);
        Assert.True(saved.Contains("\"ShowInside\":true") && !saved.Contains("SeeThrough") && !saved.Contains("WorksInside"), saved);
    });

    [Test]
    public static void WhatStrutsCannotDoIsSaid() => Kernels.ForEach((s, name) =>
    {
        if (name == "mesh") return;
        var infill = Wall(s, "60 mm", "6 mm", "40 mm", "-Y");
        Set(s, "Size", "1 mm");
        Assert.Equal(FeatureHealth.Error, infill.Health, "struts closer than two webs");
        Assert.True((infill.HealthMessage ?? "").Contains("at least two webs apart"), infill.HealthMessage ?? "");
        Set(s, "Size", "4 mm");
        Assert.Equal(FeatureHealth.Ok, infill.Health, infill.HealthMessage);
    });
}
