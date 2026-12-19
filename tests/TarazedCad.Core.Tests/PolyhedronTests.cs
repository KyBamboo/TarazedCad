using TarazedCad.Core.Features;
using TarazedCad.Core.Session;
using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>
/// CREATE ▸ Polyhedron: every count of faces from 4 to 30 and every shape offered, the points and the faces.
///
/// The figures the volumes are held to are in Data/polyhedron_figures.txt, made by polyhedra_figures.py without the
/// program or its kernel (the shapes' points written again there, the faces by scipy's hull, the named solids and the
/// families also by their textbook formulas, the ball work by integrals). Each line: faces, shape, style, the size
/// the style was given, the volume, and for the inward styles with a depth (flatin, dish, cup) the depth; all at
/// 30 mm across the points.
/// </summary>
public static class PolyhedronTests
{
    private sealed record Figure(int Faces, string Shape, string Style, double Size, double Volume, double? Depth);

    private static List<Figure> Figures()
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        return File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Data", "polyhedron_figures.txt"))
            .Where(l => l.Length > 0).Select(l => l.Split('\t'))
            .Select(a => new Figure(int.Parse(a[0], inv), a[1], a[2], double.Parse(a[3], inv), double.Parse(a[4], inv), a.Length > 5 ? double.Parse(a[5], inv) : null)).ToList();
    }

    /// <summary>The shape 30 mm across its points, its centre at the origin.</summary>
    private static Poly Sized(int faces, string shape)
    {
        var unit = Polyhedra.Make(faces, shape);
        return unit.Mapped(p => p * (15 / unit.FurthestPoint));
    }

    private static bool Exact(IGeometryKernel k) => k.Capabilities.HasFlag(KernelCaps.ExactBrep);

    private static Shape Styled(IGeometryKernel k, Poly poly, string style, double size, double? depth = null) => style switch
    {
        "flatin" => PolyhedronSolids.Make(k, poly, PolyhedronPoints.FlatIn, size, PolyhedronFaces.Flat, 0, depth),
        "dish" or "cup" => PolyhedronSolids.Make(k, poly, PolyhedronPoints.RoundedIn, size, PolyhedronFaces.Flat, 0, depth),
        "sharp" => PolyhedronSolids.Make(k, poly, PolyhedronPoints.Sharp, 0, PolyhedronFaces.Flat, 0),
        "flat" => PolyhedronSolids.Make(k, poly, PolyhedronPoints.Flat, size, PolyhedronFaces.Flat, 0),
        "in" => PolyhedronSolids.Make(k, poly, PolyhedronPoints.RoundedIn, size, PolyhedronFaces.Flat, 0),
        "tumbled" => PolyhedronSolids.Make(k, poly, PolyhedronPoints.Tumbled, size, PolyhedronFaces.Flat, 0),
        "round" => PolyhedronSolids.Make(k, poly, PolyhedronPoints.Rounded, size, PolyhedronFaces.Flat, 0),
        "dished" => PolyhedronSolids.Make(k, poly, PolyhedronPoints.Sharp, 0, PolyhedronFaces.Dished, size),
        "domed" => PolyhedronSolids.Make(k, poly, PolyhedronPoints.Sharp, 0, PolyhedronFaces.Domed, size),
        _ => throw new ArgumentException(style),
    };

    [Test]
    public static void EveryCountHasItsShapesAndTheUsualOneFirst()
    {
        // The table the tool offers (also in docs/REFERENCE.md), and the figures file has exactly these.
        var figures = Figures().Where(f => f.Style == "sharp").ToList();
        int all = 0;
        for (int n = Polyhedra.FewestFaces; n <= Polyhedra.MostFaces; n++)
        {
            var offered = Polyhedra.Offered(n);
            Assert.True(offered.Count >= 1 && offered.Contains(Polyhedra.Pyramid), $"{n} faces: {string.Join(", ", offered)}");
            Assert.Equal(offered.Count, offered.Distinct().Count(), $"{n} faces: a shape twice");
            Assert.True(offered.SequenceEqual(figures.Where(f => f.Faces == n).Select(f => f.Shape)), $"{n} faces: the figures file has other shapes than {string.Join(", ", offered)}");
            all += offered.Count;
        }
        Assert.Equal(105, all, "shapes in all");
        foreach (var (n, usual) in new[] { (4, "Tetrahedron"), (5, "Pyramid"), (6, "Cube"), (7, "Pyramid"), (8, "Octahedron"), (10, "Trapezohedron"), (12, "Dodecahedron"), (14, "Trapezohedron"), (20, "Icosahedron"), (24, "Deltoidal Icositetrahedron"), (29, "Pyramid"), (30, "Rhombic Triacontahedron") })
            Assert.Equal(usual, Polyhedra.Offered(n)[0], $"the usual shape of {n} faces");
        Assert.Equal(0, Polyhedra.Offered(3).Count); Assert.Equal(0, Polyhedra.Offered(31).Count);
    }

    [Test]
    public static void EveryShapeHasItsFacesAndVolumeByArithmetic()
    {
        foreach (var f in Figures().Where(f => f.Style == "sharp"))
        {
            var poly = Sized(f.Faces, f.Shape);
            Assert.Equal(f.Faces, poly.Faces.Length, $"{f.Shape} of {f.Faces}: faces");
            Assert.True(Math.Abs(poly.Volume - f.Volume) < 1e-9 * f.Volume, $"{f.Shape} of {f.Faces}: volume {poly.Volume:R}, the figure {f.Volume:R}");
            Assert.True(poly.Centre.Length < 1e-9, $"{f.Shape} of {f.Faces}: centred");
            // Euler: corners + faces = edges + 2.
            Assert.Equal(poly.Edges().Count + 2, poly.Points.Length + poly.Faces.Length, $"{f.Shape} of {f.Faces}: corners, edges and faces");
        }
        // Stretch keeps the faces and scales the volume (the size is then set by what is furthest).
        var tall = Polyhedra.Make(10, Polyhedra.Trapezohedron, 2); var usual = Polyhedra.Make(10, Polyhedra.Trapezohedron);
        Assert.Equal(10, tall.Faces.Length);
        Assert.True(Math.Abs(tall.Volume - 2 * usual.Volume) < 1e-12, "stretched twice: twice the volume");
    }

    [Test]
    public static void EveryCountAndShapeIsOneSoundSolid() => Kernels.ForEach((s, name) =>
    {
        var k = s.Kernel;
        foreach (var f in Figures().Where(f => f.Style == "sharp"))
        {
            // (On the mesh kernel and OpenCascade a few of each count is enough: the shapes are the same arithmetic.)
            if (!name.StartsWith("tarazed") && f.Shape != Polyhedra.Offered(f.Faces)[0]) continue;
            var body = Styled(k, Sized(f.Faces, f.Shape), "sharp", 0);
            Assert.Equal(1, k.Solids(body).Count, $"{f.Shape} of {f.Faces}: solids");
            Assert.True(k.IsValid(body, out var problem), $"{f.Shape} of {f.Faces}: {problem}");
            double v = k.MassProperties(body).Volume;
            Assert.True(Math.Abs(v - f.Volume) < 1e-9 * f.Volume, $"{f.Shape} of {f.Faces}: volume {v:R}, the figure {f.Volume:R}");
            // The exact kernel's faces are the shape's faces, each one face.
            if (name.StartsWith("tarazed")) Assert.Equal(f.Faces, k.FaceCount(body), $"{f.Shape} of {f.Faces}: faces of the body");
        }
    });

    [Test]
    public static void PointsAndFacesHoldTheirFigures() => Kernels.ForEach((s, name) =>
    {
        var k = s.Kernel;
        // On the Tarazed kernel, with OpenCascade behind it and alone: that is what the program runs on. (A mesh
        // kernel's balls are many-sided, so its volumes are near, not these. OpenCascade on its own, a mode kept for
        // comparing, makes the flat shapes but not all the ball work on a solid it has sewn from triangles.)
        if (!name.StartsWith("tarazed")) return;
        foreach (var f in Figures().Where(f => f.Style != "sharp"))
        {
            Shape body;
            try { body = Styled(k, Sized(f.Faces, f.Shape), f.Style, f.Size, f.Depth); }
            catch (FeatureException e) { throw new AssertionException($"{f.Shape} of {f.Faces}, {f.Style} {f.Size:0.###} {f.Depth:0.###}: {e.Message}"); }
            Assert.Equal(1, k.Solids(body).Count, $"{f.Shape} of {f.Faces}, {f.Style}: solids");
            Assert.True(k.IsValid(body, out var problem), $"{f.Shape} of {f.Faces}, {f.Style}: {problem}");
            double v = k.MassProperties(body).Volume;
            // Flat points, and flat points going inward, are arithmetic and exact; ball work to a millionth; the
            // domed figure is a sum over a grid of directions, good to a few parts in 100,000.
            double within = f.Style is "flat" or "flatin" ? 1e-9 : f.Style == "domed" ? 5e-5 : 1e-6;
            Assert.True(Math.Abs(v - f.Volume) < within * f.Volume, $"[{name}] {f.Shape} of {f.Faces}, {f.Style} {f.Size:0.###} {f.Depth:0.###}: volume {v:R}, the figure {f.Volume:R} (apart {Math.Abs(v - f.Volume) / f.Volume:E2})");
        }
    });

    [Test]
    public static void EveryUsualShapeTakesEveryStyleOnTheTarazedKernelAlone()
    {
        using var k = KernelFactory.Create(KernelChoice.TarazedOnly, out _);
        for (int n = Polyhedra.FewestFaces; n <= Polyhedra.MostFaces; n++)
            foreach (var shape in Polyhedra.Offered(n))
            {
                // Every count's usual shape, every named solid, and every shape of the small counts.
                if (shape != Polyhedra.Offered(n)[0] && Polyhedra.HasAxis(shape) && n > 10) continue;
                var poly = Sized(n, shape);
                foreach (var (style, size) in new[]
                {
                    ("flat", 0.6 * Polyhedra.DeepestFlat(poly)), ("in", 0.3 * poly.ShortestEdge), ("tumbled", 0.35 * (poly.FurthestPoint - poly.NearestFlat)),
                    ("round", 0.6 * PolyhedronSolids.LargestRound(poly)), ("dished", 0.05 * poly.ShortestEdge), ("domed", 0.6 * PolyhedronSolids.LargestDome(poly)),
                })
                {
                    Shape body;
                    try { body = Styled(k, poly, style, size); }
                    catch (FeatureException e) { throw new AssertionException($"{shape} of {n}, {style} {size:0.###}: {e.Message}"); }
                    Assert.Equal(1, k.Solids(body).Count, $"{shape} of {n}, {style}: solids");
                    if (style == "flat") Assert.Equal(n + poly.Points.Length, k.FaceCount(body), $"{shape} of {n}, flat points: a face more for every point");
                    if (style == "domed") Assert.Equal(n, k.FaceCount(body), $"{shape} of {n}, domed: still its faces");
                }
                // The two inward choices with a depth: flat triangles (a triangle for every edge end, so two for
                // every edge), and a ball with a depth of its own, shallow and deep (a round face for every point).
                double cut = 0.6 * Polyhedra.DeepestCutForDents(poly);
                foreach (double deep in new[] { cut, 0.5 * Polyhedra.DeepestDent(poly, cut), Polyhedra.DeepestDent(poly, cut) })
                {
                    Shape body;
                    try { body = Styled(k, poly, "flatin", cut, deep); }
                    catch (FeatureException e) { throw new AssertionException($"{shape} of {n}, flat in {cut:0.###} deep {deep:0.###}: {e.Message}"); }
                    Assert.Equal(1, k.Solids(body).Count, $"{shape} of {n}, flat in: solids");
                    Assert.Equal(n + 2 * poly.Edges().Count, k.FaceCount(body), $"{shape} of {n}, flat in: its faces and two triangles for every edge");
                    double figure = Polyhedra.Dented(poly, cut, deep)!.Volume, v = k.MassProperties(body).Volume;
                    Assert.True(Math.Abs(v - figure) < 1e-9 * figure, $"{shape} of {n}, flat in {cut:0.###} deep {deep:0.###}: volume {v:R}, by arithmetic {figure:R}");
                }
                double mouth = 0.3 * poly.ShortestEdge;
                var range = PolyhedronSolids.DepthRange(poly, mouth) ?? throw new AssertionException($"{shape} of {n}: no depths at all for a mouth of {mouth:0.###}");
                Assert.True(range.From < mouth && mouth < range.To, $"{shape} of {n}: the depths {range.From:0.###} to {range.To:0.###} hold the mouth's own {mouth:0.###}");
                foreach (double deep in new[] { range.From, (range.From + mouth) / 2, (mouth + range.To) / 2, range.To })
                {
                    Shape body;
                    try { body = Styled(k, poly, "cup", mouth, deep); }
                    catch (FeatureException e) { throw new AssertionException($"{shape} of {n}, rounded in {mouth:0.###} deep {deep:0.###}: {e.Message}"); }
                    Assert.Equal(1, k.Solids(body).Count, $"{shape} of {n}, rounded in with a depth: solids");
                    // Its flat faces and a round face for every point. (A deep cup's ball can have its seam, the
                    // line where the kernel's ball closes on itself, inside the dimple; the kernel then keeps
                    // the dimple as two faces of the one ball. It is not drawn. So: at least one a point.)
                    var mesh = k.Tessellate(body, TessellationOptions.Coarse);
                    Assert.Equal(n, mesh.Faces.Count(f => f.Kind == SurfaceKind.Plane), $"{shape} of {n}, rounded in {mouth:0.###} deep {deep:0.###}: flat faces");
                    int round = mesh.Faces.Count(f => f.Kind == SurfaceKind.Sphere);
                    Assert.True(round >= poly.Points.Length && round <= 2 * poly.Points.Length && round + n == k.FaceCount(body), $"{shape} of {n}, rounded in {mouth:0.###} deep {deep:0.###}: {round} round faces for {poly.Points.Length} points");
                }
            }
    }

    [Test]
    public static void TooMuchIsRefusedInAPlainSentenceThatSaysHowMuchFits() => Kernels.ForEach((s, name) =>
    {
        var k = s.Kernel; var cube = Sized(6, "Cube");
        void Refused(string style, double size, string says)
        {
            try { Styled(k, cube, style, size); }
            catch (FeatureException e) { Assert.True(e.Message.Contains(says), $"{style} {size}: \"{e.Message}\" should say \"{says}\""); return; }
            throw new AssertionException($"{style} {size} on a cube should have been refused");
        }
        Refused("flat", 100, "can be up to");
        // Flat In is arithmetic too, on every kernel: its cut and its depth each say how much fits.
        try { Styled(k, cube, "flatin", 100); throw new AssertionException("flat in 100 should have been refused"); }
        catch (FeatureException e) { Assert.True(e.Message.Contains("Point Size can be up to"), e.Message); }
        try { Styled(k, cube, "flatin", 2, 100); throw new AssertionException("flat in 100 deep should have been refused"); }
        catch (FeatureException e) { Assert.True(e.Message.Contains("Depth can be up to"), e.Message); }
        if (name != "occt")
        {
            // A ball with a depth of its own: too shallow for its mouth (it would be a flat cut) and too deep.
            foreach (double deep in new[] { 0.5, 30.0 })
                try { Styled(k, cube, "cup", 4, deep); throw new AssertionException($"rounded in 4 with a depth of {deep} should have been refused"); }
                catch (FeatureException e) { Assert.True(e.Message.Contains("Depth can be from") && e.Message.Contains(" to "), e.Message); }
        }
        // OpenCascade on its own gets some of the ball work wrong on a solid sewn from triangles (a dished cube sound
        // and of the wrong volume), so there every round choice is refused whatever its size, and says why.
        string says = name == "occt" ? "made by the Tarazed kernel" : "can be up to";
        Refused("in", 100, says); Refused("round", 100, says); Refused("tumbled", 100, says); Refused("dished", 100, says); Refused("domed", 100, says);
        if (name == "occt") { Refused("in", 1, says); Refused("round", 1, says); Refused("tumbled", 1, says); Refused("dished", 0.5, says); Refused("domed", 1, says); }
    });

    [Test]
    public static void FlatInIsTheFlatCutWithAHollowOfTrianglesInEveryPoint() => Kernels.ForEach((s, name) =>
    {
        var k = s.Kernel;
        // Points of three faces (cube), four (octahedron), five (icosahedron), and a pyramid, whose tip has six and
        // whose base corners three.
        foreach (var (n, shape) in new[] { (6, "Cube"), (8, "Octahedron"), (20, "Icosahedron"), (7, "Pyramid") })
        {
            var poly = Sized(n, shape);
            double cut = 0.5 * Polyhedra.DeepestCutForDents(poly);
            var flat = Styled(k, poly, "flat", cut);
            // No depth at all: the flat cut itself.
            var none = Styled(k, poly, "flatin", cut, 0);
            Assert.True(Math.Abs(k.MassProperties(none).Volume - k.MassProperties(flat).Volume) < 1e-9 * poly.Volume, $"{shape}: a depth of nothing is the flat cut");
            // No depth given: the cut-off tip mirrored, so the body is the sharp shape less twice what Flat takes.
            var mirrored = Styled(k, poly, "flatin", cut);
            double sharp = poly.Volume, flatVolume = Polyhedra.Flattened(poly, cut)!.Volume, v = k.MassProperties(mirrored).Volume;
            Assert.True(Math.Abs(v - (sharp - 2 * (sharp - flatVolume))) < 1e-9 * sharp, $"[{name}] {shape}: the tip mirrored takes twice what the cut takes: {v:R}");
            Assert.Equal(1, k.Solids(mirrored).Count); Assert.True(k.IsValid(mirrored, out var problem), $"{shape}: {problem}");
            // Half as deep takes half as much of the hollows.
            double half = k.MassProperties(Styled(k, poly, "flatin", cut, cut / 2)).Volume;
            Assert.True(Math.Abs((flatVolume - half) - (flatVolume - v) / 2) < 1e-9 * sharp, $"{shape}: half the depth, half the hollow");
            if (name.StartsWith("tarazed"))
            {
                // Each cut's face has gone and a triangle stands on each of its sides: as many as the point has edges.
                Assert.Equal(n + 2 * poly.Edges().Count, k.FaceCount(mirrored), $"{shape}: faces");
                Assert.Equal(n + poly.Points.Length, k.FaceCount(none), $"{shape}: a depth of nothing has the flat cut's faces");
            }
        }
    });

    [Test]
    public static void RoundedInWithNoDepthIsTheBodyItWasBefore() => Kernels.ForEach((s, name) =>
    {
        if (!name.StartsWith("tarazed")) return;
        var k = s.Kernel;
        // A design saved by v181, before there was a Depth (three shapes with Rounded In points; its volumes as
        // v181 printed them): it opens as the same bodies, with a Depth that follows Point Size.
        s.Open(Path.Combine(AppContext.BaseDirectory, "Data", "polyhedron_rounded_in_v181.apx"));
        var features = s.Doc.Features.OfType<PolyhedronFeature>().ToList();
        Assert.Equal(3, features.Count);
        Assert.True(s.Doc.Features.All(f => f.Health == FeatureHealth.Ok), string.Join(" | ", s.Doc.Features.Select(f => f.HealthMessage)));
        var was = new[] { 8866.815, 2594.980, 1733.085 };
        for (int i = 0; i < 3; i++)
        {
            var f = features[i];
            Assert.True(f.PointDepthFollows, $"{f.Name}: no Depth of its own");
            Assert.Equal(f.PointSize.Text, f.Depth.Text, $"{f.Name}: Depth reads as Point Size");
            var body = s.State.Bodies[i].Shape!;
            double v = k.MassProperties(body).Volume;
            Assert.True(Math.Abs(v - was[i]) < 0.00051, $"{f.Name}: {v:F4}, v181 had {was[i]:F3}");
            // And to the last digit the body that the ball about each point gives (the way it was made then).
            var unit = Polyhedra.Make(f.Faces, f.Shape);
            Assert.Equal(f.Faces + unit.Points.Length, k.FaceCount(body), $"{f.Name}: a round face for every point");
        }
        // No depth, and a depth that is Point Size's own: the same body to the last digit.
        var poly = Sized(12, "Dodecahedron");
        double none = k.MassProperties(PolyhedronSolids.Make(k, poly, PolyhedronPoints.RoundedIn, 3, PolyhedronFaces.Flat, 0)).Volume;
        double same = k.MassProperties(PolyhedronSolids.Make(k, poly, PolyhedronPoints.RoundedIn, 3, PolyhedronFaces.Flat, 0, 3)).Volume;
        Assert.True(none == same, $"no depth {none:R}, the same depth {same:R}");
        // A shallower one takes less, a deeper one more.
        double dish = k.MassProperties(PolyhedronSolids.Make(k, poly, PolyhedronPoints.RoundedIn, 3, PolyhedronFaces.Flat, 0, 2)).Volume;
        double cup = k.MassProperties(PolyhedronSolids.Make(k, poly, PolyhedronPoints.RoundedIn, 3, PolyhedronFaces.Flat, 0, 4.5)).Volume;
        Assert.True(dish > none + 50 && cup < none - 50, $"dish {dish:F1}, as it was {none:F1}, cup {cup:F1}");
    });

    [Test]
    public static void DepthFollowsPointSizeUntilOneIsTyped()
    {
        var f = new PolyhedronFeature { Points = PolyhedronPoints.RoundedIn };
        Assert.True(f.PointDepthFollows); Assert.Equal("1 mm", f.Depth.Text);
        // Point Size changed: Depth with it, and the same Expr is handed out while the text stands.
        f.PointSize = "3 mm";
        Assert.Equal("3 mm", f.Depth.Text); Assert.True(ReferenceEquals(f.Depth, f.Depth));
        Assert.True(f.DialogNote!.Contains("Depth is the same as Point Size (3 mm)") && f.DialogNote.Contains("a ball about each point"), f.DialogNote);
        f.Points = PolyhedronPoints.FlatIn;
        Assert.True(f.DialogNote!.Contains("pushed in as far as it stood out"), f.DialogNote);
        // Typed: its own from now on, and the note no longer speaks of it.
        f.Depth = "2 mm";
        Assert.True(!f.PointDepthFollows); f.PointSize = "4 mm"; Assert.Equal("2 mm", f.Depth.Text);
        Assert.Equal("Dodecahedron: 12 faces. A Regular Solid has 4, 6, 8, 12 or 20 faces.", f.DialogNote);
        // The other choices do not speak of a depth.
        f = new PolyhedronFeature { Points = PolyhedronPoints.Rounded };
        Assert.Equal("Dodecahedron: 12 faces. A Regular Solid has 4, 6, 8, 12 or 20 faces.", f.DialogNote);
    }

    private static PolyhedronFeature Made(CadSession s, Dictionary<string, object?> with)
    {
        Kernels.Ok(s.Call("feature.polyhedron", with), s);
        var f = s.Doc.Features.OfType<PolyhedronFeature>().Last();
        Assert.Equal(FeatureHealth.Ok, f.Health, $"polyhedron: {f.HealthMessage}");
        return f;
    }

    [Test]
    public static void TheToolMakesTheUsualShapeOfACountSizedAndPlaced() => Kernels.ForEach((s, name) =>
    {
        // With nothing given: a dodecahedron 30 mm across its points, resting on a face on the XY plane.
        var f = Made(s, new());
        Assert.Equal(12, f.Faces); Assert.Equal("Dodecahedron", f.Shape);
        // (What the dialog starts with for the points and faces, 1 mm, is something the dodecahedron takes in every
        // style: choosing a style does not start with a refusal.)
        if (name.StartsWith("tarazed"))
        {
            var start = Sized(12, "Dodecahedron");
            foreach (var style in new[] { "flat", "flatin", "in", "tumbled", "round", "dished", "domed" }) Styled(s.Kernel, start, style, 1);
        }
        var body = s.State.Bodies.Last().Shape!;
        var box = s.Kernel.Bounds(body);
        Assert.True(Math.Abs(box.Min.Z) < 1e-6, $"rests on the plane: lowest at {box.Min.Z}");
        var mass = s.Kernel.MassProperties(body);
        Assert.True(Math.Abs(mass.Centroid.X) < 1e-6 && Math.Abs(mass.Centroid.Y) < 1e-6, $"its centre over the position: {mass.Centroid}");
        double figure = Figures().Single(g => g.Faces == 12 && g.Shape == "Dodecahedron" && g.Style == "sharp").Volume;
        Assert.True(Math.Abs(mass.Volume - figure) < 1e-8 * figure, $"volume {mass.Volume}");

        // A count alone gives that count's usual shape; centred puts the centre at the position.
        f = Made(s, new() { ["faces"] = 10, ["size"] = "20 mm", ["sits"] = "Centred", ["x"] = "50 mm", ["z"] = "7 mm" });
        Assert.Equal("Trapezohedron", f.Shape);
        mass = s.Kernel.MassProperties(s.State.Bodies.Last().Shape!);
        Assert.True(mass.Centroid.ApproxEquals(new Vec3d(50, 0, 7), 1e-6), $"centred at the position: {mass.Centroid}");

        // Sizes: a cube 10 across the flats or with a 10 edge is the 10 mm cube; across the points it is smaller.
        Made(s, new() { ["faces"] = 6, ["size"] = "10 mm", ["size_is"] = "Across Flats", ["x"] = "100 mm" });
        Assert.True(Math.Abs(s.Kernel.MassProperties(s.State.Bodies.Last().Shape!).Volume - 1000) < 1e-6, "cube 10 across the flats");
        Made(s, new() { ["faces"] = 6, ["size"] = "10 mm", ["size_is"] = "Edge Length", ["x"] = "130 mm" });
        Assert.True(Math.Abs(s.Kernel.MassProperties(s.State.Bodies.Last().Shape!).Volume - 1000) < 1e-6, "cube with a 10 edge");
        Made(s, new() { ["faces"] = 6, ["size"] = "10 mm", ["x"] = "160 mm" });
        Assert.True(Math.Abs(s.Kernel.MassProperties(s.State.Bodies.Last().Shape!).Volume - Math.Pow(10 / Math.Sqrt(3), 3)) < 1e-6, "cube 10 across the points");

        // A pyramid stands on its base; stretched twice it is twice as tall.
        Made(s, new() { ["faces"] = 5, ["shape"] = "Pyramid", ["size_is"] = "Edge Length", ["size"] = "10 mm", ["y"] = "60 mm" });
        box = s.Kernel.Bounds(s.State.Bodies.Last().Shape!);
        // (Its base's corners are on the axes, so the box round it is the base's diagonal wide.)
        Assert.True(Math.Abs(box.Min.Z) < 1e-6 && Math.Abs(box.Max.Z - 10 / Math.Sqrt(2)) < 1e-6 && Math.Abs(box.Size.X - 10 * Math.Sqrt(2)) < 1e-6, $"square pyramid of 10 edges: {box.Min} to {box.Max}");
        Made(s, new() { ["faces"] = 5, ["shape"] = "Pyramid", ["stretch"] = 2.0, ["size"] = "30 mm", ["y"] = "100 mm" });
        box = s.Kernel.Bounds(s.State.Bodies.Last().Shape!);
        // (The usual square pyramid is half as high as its base's diagonal; stretched twice, as high.)
        Assert.True(Math.Abs(box.Size.Z / box.Size.X - 1) < 1e-6, $"stretched: {box.Size}");
    });

    [Test]
    public static void WhatCannotBeIsSaidInTheFeature() => Kernels.ForEach((s, name) =>
    {
        void Fails(Dictionary<string, object?> with, string says)
        {
            int before = s.Doc.Features.Count;
            s.Call("feature.polyhedron", with);
            // The feature is kept with its error (as any feature that cannot be worked out), or the operator said no.
            string message;
            if (s.Doc.Features.Count > before)
            {
                var f = (PolyhedronFeature)s.Doc.Features.Last();
                Assert.Equal(FeatureHealth.Error, f.Health, $"{string.Join(", ", with.Select(kv => kv.Key + "=" + kv.Value))} should not have been made");
                message = f.HealthMessage ?? "";
                s.Call("ed.undo");
            }
            else message = string.Join(" | ", s.Journal.Entries.TakeLast(3).Select(j => j.Message));
            Assert.True(message.Contains(says), $"should say \"{says}\": \"{message}\"");
        }
        Fails(new() { ["faces"] = 12, ["shape"] = "Cube" }, "There is no Cube with 12 faces");
        Fails(new() { ["faces"] = 7, ["size_is"] = "Across Flats" }, "Measure it across the points");
        Fails(new() { ["faces"] = 6, ["points"] = "Flat", ["point_size"] = "40 mm" }, "Point Size can be up to");
        // (OpenCascade on its own is not given the round choices at all: see PolyhedronSolids.MakesTheRoundChoices.)
        Fails(new() { ["faces"] = 6, ["points"] = "Rounded", ["point_size"] = "40 mm" }, name == "occt" ? "made by the Tarazed kernel" : "Point Size can be up to");
        if (name == "occt") Fails(new() { ["faces"] = 6, ["face_style"] = "Dished", ["face_depth"] = "0.5 mm" }, "made by the Tarazed kernel");
        // A count outside 4 to 30 is brought to the nearest that there is.
        Assert.Equal(4, Made(s, new() { ["faces"] = 3 }).Faces);
        Assert.Equal(30, Made(s, new() { ["faces"] = 99, ["x"] = "80 mm" }).Faces);
    });

    [Test]
    public static void TheToolTakesADepthForTheInwardPoints() => Kernels.ForEach((s, name) =>
    {
        bool round = PolyhedronSolids.MakesTheRoundChoices(s.Kernel);
        // Flat In with nothing more: the tip mirrored. With a depth: that deep. The same whichever comes first.
        var a = Made(s, new() { ["faces"] = 8, ["points"] = "FlatIn", ["point_size"] = "3 mm" });
        Assert.True(a.PointDepthFollows, "no depth given: it follows Point Size");
        double mirrored = s.Kernel.MassProperties(s.State.Bodies.Last().Shape!).Volume;
        var b = Made(s, new() { ["faces"] = 8, ["points"] = "FlatIn", ["depth"] = "1 mm", ["point_size"] = "3 mm", ["x"] = "40 mm" });
        Assert.True(!b.PointDepthFollows && b.Depth.Text == "1 mm", "a depth given before Point Size is still the depth");
        double shallow = s.Kernel.MassProperties(s.State.Bodies.Last().Shape!).Volume;
        Made(s, new() { ["faces"] = 8, ["points"] = "FlatIn", ["point_size"] = "3 mm", ["depth"] = "1 mm", ["x"] = "80 mm" });
        Assert.True(Math.Abs(s.Kernel.MassProperties(s.State.Bodies.Last().Shape!).Volume - shallow) < 1e-9 * shallow, "the same in the other order");
        var poly = Sized(8, "Octahedron");
        double figure = Polyhedra.Dented(poly, 3, 1)!.Volume, figureMirrored = Polyhedra.Dented(poly, 3, 3)!.Volume;
        double within = Exact(s.Kernel) ? 1e-9 : 1e-6;
        Assert.True(Math.Abs(shallow - figure) < within * figure && Math.Abs(mirrored - figureMirrored) < within * figure, $"[{name}] 1 deep {shallow:R} ({figure:R}), mirrored {mirrored:R} ({figureMirrored:R})");
        // A depth that reads as Point Size does is no depth of its own: it follows from then on.
        var c = Made(s, new() { ["faces"] = 8, ["points"] = "FlatIn", ["point_size"] = "3 mm", ["depth"] = "3 mm", ["x"] = "120 mm" });
        Assert.True(c.PointDepthFollows, "Point Size's own text: follows");
        // Too deep is said in the feature, with the most that fits.
        int before = s.Doc.Features.Count;
        s.Call("feature.polyhedron", new Dictionary<string, object?> { ["faces"] = 8, ["points"] = "FlatIn", ["point_size"] = "3 mm", ["depth"] = "60 mm", ["x"] = "160 mm" });
        Assert.Equal(before + 1, s.Doc.Features.Count);
        Assert.True((s.Doc.Features.Last().HealthMessage ?? "").Contains("Depth can be up to"), s.Doc.Features.Last().HealthMessage ?? "");
        s.Call("ed.undo");

        // Rounded In with a depth, and both kept through save and open: the typed depth, and the one that follows.
        if (round) Made(s, new() { ["faces"] = 12, ["points"] = "RoundedIn", ["point_size"] = "3 mm", ["depth"] = "5 mm", ["y"] = "50 mm" });
        double all = Kernels.Volume(s); int count = s.Doc.Features.Count;
        var path = Path.Combine(Path.GetTempPath(), $"poly_in_{Guid.NewGuid():N}.apx");
        s.Save(path);
        try { s.Open(path); } finally { File.Delete(path); }
        var opened = s.Doc.Features.OfType<PolyhedronFeature>().ToList();
        Assert.Equal(count, opened.Count);
        Assert.True(s.Doc.Features.All(f => f.Health == FeatureHealth.Ok), "all sound after opening");
        Assert.True(opened[0].PointDepthFollows && !opened[1].PointDepthFollows && opened[1].Depth.Text == "1 mm", "what was typed and what follows, as saved");
        if (round) Assert.True(!opened.Last().PointDepthFollows && opened.Last().Depth.Text == "5 mm", "the ball's depth as saved");
        Assert.True(Math.Abs(Kernels.Volume(s) - all) < 1e-9 * all, $"the same volume after opening: {Kernels.Volume(s):R} / {all:R}");
        // Changing Point Size carries a depth that follows, and leaves a typed one.
        Kernels.Ok(s.Call("timeline.set_property", new Dictionary<string, object?> { ["feature"] = opened[0].Id, ["property"] = "point_size", ["value"] = "2 mm" }), s);
        Assert.Equal("2 mm", opened[0].Depth.Text);
        Assert.True(Math.Abs(s.Kernel.MassProperties(s.State.Bodies[0].Shape!).Volume - Polyhedra.Dented(poly, 2, 2)!.Volume) < within * figure, "the hollow followed the cut");
    });

    [Test]
public static void AScriptsCountAloneIsStillThatCountsUsualShape()
    {
        // The properties themselves, as a script and a saved design set them: nothing here has changed, so what was
        // written before gives the body it gave before.
        var f = new PolyhedronFeature();
        f.Faces = 8; Assert.Equal("Octahedron", f.Shape);          // the dodecahedron has no 8: the usual shape of 8
        f.Shape = "Prism"; f.Faces = 9; Assert.Equal("Prism", f.Shape);       // a prism stays a prism
        f.Faces = 4; Assert.Equal("Tetrahedron", f.Shape);          // no prism of 4
        // What Size can measure is what the shape has.
        Assert.True(f.ChoicesFor(nameof(PolyhedronFeature.SizeIs))!.SequenceEqual(new[] { "Across Points", "Across Flats", "Edge Length" }));
        f.Faces = 7; Assert.True(f.ChoicesFor(nameof(PolyhedronFeature.SizeIs))!.SequenceEqual(new[] { "Across Points" }), "a hexagonal pyramid: across the points only");
        Assert.Equal("Hexagonal Pyramid: 7 faces. A Pyramid has 4 to 30 faces.", f.DialogNote);
        f.Faces = 9; f.Shape = "Prism"; Assert.Equal("7-Sided Prism: 9 faces. A Prism has 5 to 30 faces.", f.DialogNote);
    }

    [Test]
    public static void AtTheDialogTheShapeLeadsAndFacesStepsThroughItsCounts()
    {
        // (v185: Shape listed only what the count had, and moving Faces went to the count's usual shape, mostly a
        // Pyramid. Now Shape lists everything on its own and Faces goes only through the counts that shape has.)
        var f = new PolyhedronFeature();
        string[] list = { "Regular Solid", "Pyramid", "Prism", "Bipyramid", "Trapezohedron", "Antiprism", "Truncated Tetrahedron", "Rhombic Dodecahedron",
            "Truncated Octahedron", "Cuboctahedron", "Truncated Cube", "Deltoidal Icositetrahedron", "Tetrakis Cube", "Rhombicuboctahedron", "Rhombic Triacontahedron" };
        Assert.True(f.ChoicesFor(nameof(PolyhedronFeature.Shape))!.SequenceEqual(list), string.Join(", ", f.ChoicesFor(nameof(PolyhedronFeature.Shape))!));
        // Whatever the count is, the list is the same.
        f.Faces = 7;
        Assert.True(f.ChoicesFor(nameof(PolyhedronFeature.Shape))!.SequenceEqual(list), "the list does not depend on the count");

        // The counts each entry has.
        string Counts(string shape) => string.Join(" ", Polyhedra.CountsOf(shape));
        Assert.Equal("4 6 8 12 20", Counts("Regular Solid"));
        Assert.Equal(string.Join(" ", Enumerable.Range(4, 27)), Counts("Pyramid"));
        Assert.Equal(string.Join(" ", Enumerable.Range(5, 26)), Counts("Prism"));
        Assert.Equal(string.Join(" ", Enumerable.Range(3, 13).Select(n => 2 * n)), Counts("Bipyramid"));
        Assert.Equal(Counts("Bipyramid"), Counts("Trapezohedron"));
        Assert.Equal(string.Join(" ", Enumerable.Range(4, 12).Select(n => 2 * n)), Counts("Antiprism"));
        Assert.Equal("14", Counts("Cuboctahedron")); Assert.Equal("30", Counts("Rhombic Triacontahedron")); Assert.Equal("8", Counts("Truncated Tetrahedron"));
        // Nothing there was is lost, and nothing is offered that cannot be made: every pair of a listed shape and one
        // of its counts is a shape as before, and together they are every shape of every count.
        var pairs = new HashSet<(int, string)>();
        foreach (var shape in list)
            foreach (int n in Polyhedra.CountsOf(shape))
            {
                string kept = Polyhedra.Kept(shape, n);
                Assert.True(Polyhedra.Offered(n).Contains(kept), $"{shape} with {n} faces is {kept}, which {n} faces has");
                Assert.Equal(n, Polyhedra.Make(n, kept).Faces.Length, $"{kept}: {n} faces");
                Assert.Equal(shape, Polyhedra.Listed(kept));
                pairs.Add((n, kept));
            }
        int all = Enumerable.Range(Polyhedra.FewestFaces, Polyhedra.MostFaces - Polyhedra.FewestFaces + 1).Sum(n => Polyhedra.Offered(n).Count);
        Assert.Equal(all, pairs.Count, "every shape of every count is reached from the list");

        // A new Polyhedron is a Dodecahedron: Regular Solid in the list, and Faces steps 4, 6, 8, 12, 20.
        f = new PolyhedronFeature();
        Assert.Equal("Regular Solid", f.DialogShown(nameof(PolyhedronFeature.Shape)));
        Assert.False(f.DialogLocked(nameof(PolyhedronFeature.Faces)));
        Assert.Equal("Dodecahedron: 12 faces. A Regular Solid has 4, 6, 8, 12 or 20 faces.", f.DialogNote);
        void Faces(int wanted, bool typed = false) => Assert.True(f.DialogSet(nameof(PolyhedronFeature.Faces), (double)wanted, typed));
        // Dragged upward from 12 and back down to 4: each count on the way lands on one the shape has.
        var seen = new List<int>();
        for (int n = 12; n <= 30; n++) { Faces(n); seen.Add(f.Faces); Assert.Equal("Regular Solid", f.DialogShown(nameof(PolyhedronFeature.Shape)), $"at {n}: still a regular solid"); }
        for (int n = 30; n >= 4; n--) { Faces(n); seen.Add(f.Faces); Assert.Equal(Polyhedra.RegularOf(f.Faces), f.Shape); }
        Assert.Equal("12 20 12 8 6 4", string.Join(" ", seen.Where((n, i) => i == 0 || seen[i - 1] != n)), "the counts the drag went through");
        Assert.Equal("Tetrahedron", f.Shape);
        Assert.True(f.DialogNote!.StartsWith("Tetrahedron: 4 faces.") && !f.DialogNote.Contains("nearest"), "a drag skips counts without a word: " + f.DialogNote);

        // Shape picked: Prism. Faces stays where the prism has it, else goes to the nearest it has, and says so.
        Assert.True(f.DialogSet(nameof(PolyhedronFeature.Shape), "Prism", false));
        Assert.True(f.Shape == "Prism" && f.Faces == 5, $"no prism of 4: {f.Shape} {f.Faces}");
        Assert.Equal("Triangular Prism: 5 faces. A Prism has 5 to 30 faces. There is no Prism with 4 faces (5 to 30): 5 is the nearest.", f.DialogNote);
        // Stepped through its counts: every one from 5 to 30, and it stays a prism (v185 went to a pyramid).
        for (int n = 5; n <= 30; n++) { Faces(n); Assert.True(f.Shape == "Prism" && f.Faces == n, $"a prism of {n}: {f.Shape} {f.Faces}"); }
        Assert.Equal("28-Sided Prism: 30 faces. A Prism has 5 to 30 faces.", f.DialogNote);
        // A count typed that it has not: the nearest, said in the note.
        Faces(4, typed: true);
        Assert.True(f.Shape == "Prism" && f.Faces == 5);
        Assert.True(f.DialogNote!.EndsWith("There is no Prism with 4 faces (5 to 30): 5 is the nearest."), f.DialogNote);
        Faces(9, typed: true);
        Assert.Equal("7-Sided Prism: 9 faces. A Prism has 5 to 30 faces.", f.DialogNote);

        // A shape with even counts only: odd ones are skipped (of two equally near, the larger).
        Assert.True(f.DialogSet(nameof(PolyhedronFeature.Shape), "Antiprism", false));
        Assert.True(f.Shape == "Antiprism" && f.Faces == 10, $"9 lies between 8 and 10: {f.Faces}");
        Assert.True(f.DialogNote!.EndsWith("There is no Antiprism with 9 faces (8, 10, 12 … 30): 10 is the nearest."), f.DialogNote);
        seen.Clear();
        for (int n = 4; n <= 30; n++) { Faces(n); seen.Add(f.Faces); Assert.Equal("Antiprism", f.Shape); }
        Assert.Equal(string.Join(" ", Enumerable.Range(4, 12).Select(n => 2 * n)), string.Join(" ", seen.Distinct()), "an antiprism's counts");
        Faces(7, typed: true);
        Assert.True(f.Faces == 8 && f.DialogNote!.EndsWith("There is no Antiprism with 7 faces (8, 10, 12 … 30): 8 is the nearest."), f.DialogNote);

        // A solid with one count: it shows the count, which cannot be changed.
        Assert.True(f.DialogSet(nameof(PolyhedronFeature.Shape), "Cuboctahedron", false));
        Assert.True(f.Shape == "Cuboctahedron" && f.Faces == 14);
        Assert.True(f.DialogLocked(nameof(PolyhedronFeature.Faces)), "a Cuboctahedron's Faces is 14 and locked");
        Assert.Equal("Cuboctahedron: 14 faces. A Cuboctahedron has 14 faces, not 8.", f.DialogNote);
        Faces(20, typed: true);
        Assert.True(f.Shape == "Cuboctahedron" && f.Faces == 14, "nothing moves it");
        // Back to a family: 14 is a count the pyramid has, so it stays.
        Assert.True(f.DialogSet(nameof(PolyhedronFeature.Shape), "Pyramid", false));
        Assert.True(f.Shape == "Pyramid" && f.Faces == 14 && !f.DialogLocked(nameof(PolyhedronFeature.Faces)));
        Assert.Equal("13-Sided Pyramid: 14 faces. A Pyramid has 4 to 30 faces.", f.DialogNote);
        // Regular Solid from 14: 12 is the nearest.
        Assert.True(f.DialogSet(nameof(PolyhedronFeature.Shape), "Regular Solid", false));
        Assert.True(f.Shape == "Dodecahedron" && f.Faces == 12, $"{f.Shape} {f.Faces}");
        // The other inputs are set as ever (the dialog asks, the feature says no).
        Assert.False(f.DialogSet(nameof(PolyhedronFeature.Stretch), 2.0, true));
        Assert.True(!f.DialogLocked(nameof(PolyhedronFeature.Shape)) && f.DialogShown(nameof(PolyhedronFeature.SizeIs)) == null);
    }

    [Test]
    public static void ADesignFromBeforeTheShapeLedOpensAsTheSameBodies() => Kernels.ForEach((s, name) =>
    {
        if (!Exact(s.Kernel)) return;
        // Saved by main's build with the Polyhedron as v185 had it, from this script: counts alone (10 and 6 and
        // 20: the usual shapes), and counts with a shape (a prism of 9, a Cuboctahedron, a stretched antiprism of 8).
        (int Faces, string? Shape, string Was, string More)[] made =
        {
            (10, null, "Trapezohedron", ""), (9, "Prism", "Prism", ""), (14, "Cuboctahedron", "Cuboctahedron", ""), (6, null, "Cube", ""),
            (8, "Antiprism", "Antiprism", ", stretch=1.5"), (20, null, "Icosahedron", ", points=\"Flat\", point_size=\"1.5 mm\""),
        };
        s.Open(Path.Combine(AppContext.BaseDirectory, "Data", "polyhedron_v185.apx"));
        var opened = s.Doc.Features.OfType<PolyhedronFeature>().ToList();
        Assert.Equal(made.Length, opened.Count);
        Assert.True(s.Doc.Features.All(f => f.Health == FeatureHealth.Ok), string.Join(" | ", s.Doc.Features.Select(f => f.HealthMessage)));
        for (int i = 0; i < made.Length; i++) Assert.True(opened[i].Faces == made[i].Faces && opened[i].Shape == made[i].Was, $"{opened[i].Name}: {opened[i].Shape} of {opened[i].Faces}, was {made[i].Was} of {made[i].Faces}");
        var was = s.State.Bodies.Select(b => (Volume: s.Kernel.MassProperties(b.Shape!).Volume, Faces: s.Kernel.FaceCount(b.Shape!), Box: s.Kernel.Bounds(b.Shape!))).ToList();
        Assert.True(was.Select(b => b.Faces).SequenceEqual(new[] { 10, 9, 14, 6, 8, 32 }), string.Join(" ", was.Select(b => b.Faces)));
        // The same script today gives the same bodies.
        s.New();
        var script = string.Join("\n", made.Select((m, i) => $"ops.feature.polyhedron(faces={m.Faces}{(m.Shape == null ? "" : $", shape=\"{m.Shape}\"")}, size=\"26 mm\", x=\"{40 * i} mm\"{m.More})")) + "\n";
        var output = new TarazedCad.Core.Scripting.ConsoleInterpreter(s).ExecuteScript(script);
        Assert.False(output.Contains("Error"), output);
        Assert.Equal(made.Length, s.State.Bodies.Count);
        for (int i = 0; i < made.Length; i++)
        {
            var b = s.State.Bodies[i].Shape!;
            Assert.RelNear(was[i].Volume, s.Kernel.MassProperties(b).Volume, 1e-12, $"body {i}: the volume it had");
            Assert.Equal(was[i].Faces, s.Kernel.FaceCount(b), $"body {i}: its faces");
            Assert.True(s.Kernel.Bounds(b).Min.ApproxEquals(was[i].Box.Min, 1e-9) && s.Kernel.Bounds(b).Max.ApproxEquals(was[i].Box.Max, 1e-9), $"body {i}: where it was");
        }
        // And a script may write the list's own "Regular Solid" with a count it has.
        s.New();
        output = new TarazedCad.Core.Scripting.ConsoleInterpreter(s).ExecuteScript("ops.feature.polyhedron(shape=\"Regular Solid\", faces=6, size=\"26 mm\", x=\"120 mm\")\nops.feature.polyhedron(faces=20, shape=\"Regular Solid\", size=\"26 mm\")\n");
        Assert.False(output.Contains("Error"), output);
        Assert.RelNear(was[3].Volume, s.Kernel.MassProperties(s.State.Bodies[0].Shape!).Volume, 1e-12, "Regular Solid with 6 faces is the Cube");
        Assert.Equal(20, s.Kernel.FaceCount(s.State.Bodies[1].Shape!), "Regular Solid with 20 faces is the Icosahedron");
        s.Call("feature.polyhedron", new Dictionary<string, object?> { ["shape"] = "Regular Solid", ["faces"] = 10 });
        Assert.True(s.Doc.Features.Last().Health == FeatureHealth.Error && s.Doc.Features.Last().HealthMessage!.Contains("There is no Regular Solid with 10 faces"), s.Doc.Features.Last().HealthMessage ?? "sound?");
    });

    [Test]
    public static void JoinedCutSavedAndOpened() => Kernels.ForEach((s, name) =>
    {
        if (!Exact(s.Kernel)) return;
        Kernels.Ok(s.Call("feature.box", new Dictionary<string, object?> { ["length"] = "60 mm", ["width"] = "60 mm", ["height"] = "10 mm" }), s);
        double plate = Kernels.Volume(s);
        // A twenty-sided die with rounded-in points cut into the plate, and a tumbled one standing on it. (On
        // OpenCascade alone, which is not given the round choices, both with flat points.)
        bool round = PolyhedronSolids.MakesTheRoundChoices(s.Kernel);
        Made(s, new() { ["faces"] = 20, ["size"] = "24 mm", ["sits"] = "Centred", ["z"] = "10 mm", ["operation"] = "Cut", ["points"] = round ? "RoundedIn" : "Flat", ["point_size"] = "2 mm" });
        Assert.Equal(1, s.State.Bodies.Count); Assert.True(Kernels.Volume(s) < plate - 100, "the die cut a hollow");
        Made(s, new() { ["faces"] = 12, ["size"] = "20 mm", ["x"] = "-18 mm", ["y"] = "-18 mm", ["z"] = "10 mm", ["operation"] = "Join", ["points"] = round ? "Tumbled" : "Flat", ["point_size"] = "1 mm" });
        Assert.Equal(1, s.State.Bodies.Count);
        double before = Kernels.Volume(s); int faces = s.Kernel.FaceCount(s.State.Bodies.Single().Shape!);
        var path = Path.Combine(Path.GetTempPath(), $"poly_{Guid.NewGuid():N}.apx");
        s.Save(path);
        try { s.Open(path); } finally { File.Delete(path); }
        Assert.Equal(2, s.Doc.Features.OfType<PolyhedronFeature>().Count());
        Assert.True(s.Doc.Features.All(f => f.Health == FeatureHealth.Ok), "all features sound after opening");
        Assert.True(Math.Abs(Kernels.Volume(s) - before) < 1e-9 * before, $"the same volume after opening: {Kernels.Volume(s):R} / {before:R}");
        Assert.Equal(faces, s.Kernel.FaceCount(s.State.Bodies.Single().Shape!));
    });

    /// <summary>
    /// A probe, not a test: every shape with the two inward choices at several depths, what came out and how long it
    /// took, written to the file named by TARAZEDCAD_POLY_PROBE.
    /// </summary>
    [Test]
    public static void ProbeInward()
    {
        var file = Environment.GetEnvironmentVariable("TARAZEDCAD_POLY_PROBE");
        if (string.IsNullOrEmpty(file)) throw new SkipException("a probe: set TARAZEDCAD_POLY_PROBE to a file");
        bool all = Environment.GetEnvironmentVariable("TARAZEDCAD_POLY_PROBE_ALL") == "1";
        using var k = KernelFactory.Create(KernelChoice.TarazedOnly, out _);
        using var w = new StreamWriter(file) { AutoFlush = true };
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        for (int n = Polyhedra.FewestFaces; n <= Polyhedra.MostFaces; n++)
            foreach (var shape in Polyhedra.Offered(n))
            {
                if (!all && shape != Polyhedra.Offered(n)[0] && Polyhedra.HasAxis(shape) && n > 10) continue;
                var poly = Sized(n, shape);
                void Try(string what, PolyhedronPoints points, double size, double? depth, double? figure)
                {
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    string said;
                    try
                    {
                        var body = PolyhedronSolids.Make(k, poly, points, size, PolyhedronFaces.Flat, 0, depth);
                        double v = k.MassProperties(body).Volume;
                        said = $"ok faces={k.FaceCount(body)} v={v.ToString("R", inv)}" + (figure is { } f ? $" apart={(Math.Abs(v - f) / f).ToString("E2", inv)}" : "");
                    }
                    catch (FeatureException e) { said = "REFUSED " + e.Message; }
                    catch (Exception e) { said = "THREW " + e.GetType().Name + " " + e.Message; }
                    w.WriteLine($"{n}\t{shape}\t{what}\tsize={size.ToString("0.####", inv)}\tdepth={(depth?.ToString("0.####", inv) ?? "-")}\t{clock.ElapsedMilliseconds}ms\t{said}");
                }
                double cut = 0.6 * Polyhedra.DeepestCutForDents(poly);
                clockDent.Restart(); double deepest = Polyhedra.DeepestDent(poly, cut); long dentMs = clockDent.ElapsedMilliseconds;
                w.WriteLine($"{n}\t{shape}\tlimits\tcut<={Polyhedra.DeepestCutForDents(poly).ToString("0.####", inv)}\tdent<={deepest.ToString("0.####", inv)} ({dentMs}ms)");
                foreach (double d in new[] { cut, 0.5 * deepest, deepest })
                {
                    double? figure = d <= deepest ? Polyhedra.Dented(poly, cut, d)?.Volume : null;
                    Try("flatin", PolyhedronPoints.FlatIn, cut, d, figure);
                }
                double mouth = 0.3 * poly.ShortestEdge;
                clockDent.Restart(); var range = PolyhedronSolids.DepthRange(poly, mouth); long rangeMs = clockDent.ElapsedMilliseconds;
                w.WriteLine($"{n}\t{shape}\trange\tmouth={mouth.ToString("0.####", inv)}\t{(range is { } r ? $"{r.From.ToString("0.####", inv)}..{r.To.ToString("0.####", inv)}" : "none")} ({rangeMs}ms)");
                Try("in", PolyhedronPoints.RoundedIn, mouth, null, null);
                if (range is { } g)
                    foreach (double d in new[] { g.From, (g.From + mouth) / 2, (mouth + g.To) / 2, g.To })
                        Try("cup", PolyhedronPoints.RoundedIn, mouth, d, null);
            }
    }
    private static readonly System.Diagnostics.Stopwatch clockDent = new();

    /// <summary>For the pictures: each shape and style written as a mesh file (the format of the kernel tests' picture tools). Set TARAZEDCAD_POLY_MESH to a folder.</summary>
    [Test]
    public static void Pictures()
    {
        var dir = Environment.GetEnvironmentVariable("TARAZEDCAD_POLY_MESH");
        if (string.IsNullOrEmpty(dir)) throw new SkipException("pictures: set TARAZEDCAD_POLY_MESH to a folder");
        Directory.CreateDirectory(dir);
        using var k = KernelFactory.Create(KernelChoice.TarazedOnly, out _);
        void Write(string file, Shape body, bool dents = false)
        {
            var m = k.Tessellate(body, TessellationOptions.Fine);
            using var w = new StreamWriter(Path.Combine(dir, file + ".mesh"));
            w.WriteLine($"P {m.Positions.Count}"); foreach (var p in m.Positions) w.WriteLine($"{p.X:R} {p.Y:R} {p.Z:R}");
            w.WriteLine($"T {m.Indices.Count / 3}");
            // (For Flat In the hollows' triangles are flat like every face; so that the picture can colour them,
            // a triangle is marked "Dent" when part of the body lies on the outer side of its plane, which is so
            // for a hollow's side and for no face of a shape that bulges everywhere.)
            double size = m.Positions.Max(p => p.Length);
            bool Dent(int i)
            {
                Vec3d a = m.Positions[m.Indices[i]], b = m.Positions[m.Indices[i + 1]], c = m.Positions[m.Indices[i + 2]];
                var n = Vec3d.Cross(b - a, c - a); if (n.Length < 1e-14) return false; n = n.Normalized();
                return m.Positions.Any(p => Vec3d.Dot(n, p - a) > 1e-6 * size);
            }
            for (int i = 0; i < m.Indices.Count; i += 3) w.WriteLine($"{m.Indices[i]} {m.Indices[i + 1]} {m.Indices[i + 2]} {(dents && Dent(i) ? "Dent" : m.TriangleFace.Count > i / 3 && m.TriangleFace[i / 3] >= 0 ? m.Faces[m.TriangleFace[i / 3]].Kind.ToString() : "Other")}");
            int n = m.Edges.Count(e => !e.IsSeam); w.WriteLine($"E {n}");
            foreach (var e in m.Edges.Where(e => !e.IsSeam)) w.WriteLine(string.Join(" ", e.Points.Select(p => $"{p.X:R},{p.Y:R},{p.Z:R}")));
        }
        // Each as the tool makes it with nothing else asked: 30 mm across the points, resting on a face.
        Shape Tool(Dictionary<string, object?> with)
        {
            using var s = new CadSession(KernelFactory.Create(KernelChoice.TarazedOnly, out _));
            Made(s, with);
            return k.Deserialize(s.Kernel.Serialize(s.State.Bodies.Last().Shape!));
        }
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        using var list = new StreamWriter(Path.Combine(dir, "shapes.txt"));
        for (int n = Polyhedra.FewestFaces; n <= Polyhedra.MostFaces; n++)
            foreach (var shape in Polyhedra.Offered(n))
            {
                string file = $"s{n:00}_{shape.Replace(' ', '_')}";
                Write(file, Tool(new() { ["faces"] = n, ["shape"] = shape }));
                list.WriteLine($"{n}\t{shape}\t{Polyhedra.FullName(n, shape)}\t{file}");
            }
        using var styles = new StreamWriter(Path.Combine(dir, "styles.txt"));
        foreach (var (n, shape) in new[] { (12, "Dodecahedron"), (6, "Cube"), (8, "Octahedron"), (10, "Trapezohedron"), (5, "Pyramid"), (20, "Icosahedron") })
        {
            var poly = Sized(n, shape);
            foreach (var (style, size) in new[]
            {
                ("sharp", 0.0), ("flat", 0.6 * Polyhedra.DeepestFlat(poly)), ("round", 0.6 * PolyhedronSolids.LargestRound(poly)), ("in", 0.3 * poly.ShortestEdge),
                ("tumbled", 0.35 * (poly.FurthestPoint - poly.NearestFlat)), ("domed", 0.6 * PolyhedronSolids.LargestDome(poly)), ("dished", 0.05 * poly.ShortestEdge),
            })
            {
                string file = $"y{n:00}_{shape.Replace(' ', '_')}_{style}";
                string mm = size.ToString("0.###", inv) + " mm";
                var with = new Dictionary<string, object?> { ["faces"] = n, ["shape"] = shape };
                switch (style)
                {
                    case "flat": with["points"] = "Flat"; with["point_size"] = mm; break;
                    case "round": with["points"] = "Rounded"; with["point_size"] = mm; break;
                    case "in": with["points"] = "RoundedIn"; with["point_size"] = mm; break;
                    case "tumbled": with["points"] = "Tumbled"; with["point_size"] = mm; break;
                    case "domed": with["face_style"] = "Domed"; with["face_depth"] = mm; break;
                    case "dished": with["face_style"] = "Dished"; with["face_depth"] = mm; break;
                }
                Write(file, Tool(with));
                styles.WriteLine($"{n}\t{shape}\t{style}\t{size.ToString("0.###", inv)}\t{file}");
            }
        }
        // The two inward choices at three depths each: shallower than Point Size, as deep (no Depth typed), deeper.
        using var inward = new StreamWriter(Path.Combine(dir, "inward.txt"));
        foreach (var (n, shape) in new[] { (12, "Dodecahedron"), (6, "Cube"), (8, "Octahedron"), (20, "Icosahedron") })
        {
            var poly = Sized(n, shape);
            double mouth = 0.3 * poly.ShortestEdge; var range = PolyhedronSolids.DepthRange(poly, mouth)!.Value;
            double cut = 0.6 * Polyhedra.DeepestCutForDents(poly), deepest = Polyhedra.DeepestDent(poly, cut);
            var rows = new (string Style, double Size, double? Depth)[]
            {
                ("in", mouth, range.From + 0.25 * (mouth - range.From)), ("in", mouth, null), ("in", mouth, mouth + 0.7 * (range.To - mouth)),
                ("flatin", cut, 0.4 * cut), ("flatin", cut, null), ("flatin", cut, Math.Min(0.6 * deepest, 3.5 * cut)),
            };
            for (int i = 0; i < rows.Length; i++)
            {
                var (style, size, depth) = rows[i];
                string file = $"i{n:00}_{shape.Replace(' ', '_')}_{style}_{i}";
                var with = new Dictionary<string, object?> { ["faces"] = n, ["shape"] = shape, ["points"] = style == "in" ? "RoundedIn" : "FlatIn", ["point_size"] = size.ToString("0.###", inv) + " mm" };
                if (depth is { } d) with["depth"] = d.ToString("0.###", inv) + " mm";
                Write(file, Tool(with), dents: style == "flatin");
                inward.WriteLine($"{n}\t{shape}\t{style}\t{size.ToString("0.##", inv)}\t{(depth is { } dd ? dd.ToString("0.##", inv) : "-")}\t{file}");
            }
        }
    }
}
