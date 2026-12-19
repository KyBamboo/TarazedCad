using TarazedCad.Geometry;
using TarazedCad.Imaging;
using TarazedCad.Kernel;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

namespace TarazedCad.Step.Tests;

public static class ReferenceTests
{
    private static ImportedDocument Load(string file, TessellationOptions? opt = null) => StepReader.Read(Ref.DataFile(file), opt);

    private static void CheckSingle(string file, double volTol = 0.02, double areaTol = 0.03, bool checkFaces = true)
    {
        var doc = Load(file);
        var exp = Ref.Get(file).Instances[0];
        var bodies = Ref.Bodies(doc);
        Assert.Equal(1, bodies.Count, $"{file}: body count (warnings: {string.Join("; ", doc.Warnings)})");
        var m = bodies[0].Body.Mesh;
        Assert.Empty(m.Validate());
        Assert.True(m.TriangleCount > 0, "no triangles");
        double vol = m.Volume();
        Assert.RelNear(exp.Volume, vol, volTol, $"{file}: volume expected {exp.Volume} got {vol} ({(vol - exp.Volume) / exp.Volume:P3}); warnings: {string.Join("; ", doc.Warnings)}");
        Assert.RelNear(exp.Area, m.SurfaceArea(), areaTol, $"{file}: area expected {exp.Area} got {m.SurfaceArea()}");
        if (checkFaces) Assert.Equal(exp.Faces, m.Faces.Count, $"{file}: face count");
        Assert.True(m.Edges.Count > 0 || exp.Edges == 0 || file == "sphere.step", $"{file}: no edges");
        foreach (var e in m.Edges) Assert.True(e.Points.Count >= 2, "edge with <2 points");
    }

    [Test] public static void Box() => CheckSingle("box.step", 1e-6, 1e-6);
    [Test] public static void BoxAp203() => CheckSingle("box_ap203.step", 1e-6, 1e-6);
    [Test] public static void BoxAp242() => CheckSingle("box_ap242.step", 1e-6, 1e-6);
    [Test] public static void Cylinder() => CheckSingle("cylinder.step");
    [Test] public static void CylinderTilted() => CheckSingle("cylinder_tilted.step");
    [Test] public static void Cone() => CheckSingle("cone.step");
    [Test] public static void ConePointed() => CheckSingle("cone_pointed.step");
    [Test] public static void Sphere() => CheckSingle("sphere.step");
    [Test] public static void SphereCap() => CheckSingle("sphere_cap.step");
    [Test] public static void Torus() => CheckSingle("torus.step");
    [Test] public static void BoxWithHoles() => CheckSingle("box_hole.step");
    [Test] public static void FilletChamfer() => CheckSingle("fillet_chamfer.step");
    [Test] public static void Revolve() => CheckSingle("revolve.step");
    [Test] public static void RevolvePartial() => CheckSingle("revolve_partial.step");
    [Test] public static void PrismSpline() => CheckSingle("prism_spline.step");
    [Test] public static void LoftBSpline() => CheckSingle("loft.step");
    [Test] public static void SweptPipe() => CheckSingle("pipe.step");
    [Test] public static void InchUnits() => CheckSingle("inch_block.step");
    [Test] public static void PerfPlate() => CheckSingle("perf_plate.step");

    /// <summary>
    /// The triangles of a face with very many holes are set up for flipping without each edge being looked for
    /// among all the others. A plate with 60 × 60 twelve-cornered holes, 50 402 triangles: the table of which
    /// triangle lies across each edge took ten seconds to fill (edges between corners numbered close together all
    /// landed in a dozen places of it); now it has to be a fraction of one. The flipping leaves the plate what
    /// it was: as many triangles, the same area.
    /// </summary>
    [Test]
    public static void ManyTrianglesAreSetUpForFlippingQuickly()
    {
        var plate = new List<Vec2d> { new(0, 0), new(600, 0), new(600, 600), new(0, 600) };
        var holes = new List<List<Vec2d>>();
        for (int i = 0; i < 60; i++)
            for (int j = 0; j < 60; j++)
                holes.Add(Enumerable.Range(0, 12).Select(k => new Vec2d(5 + 10 * i + 3 * Math.Cos(-2 * Math.PI * k / 12), 5 + 10 * j + 3 * Math.Sin(-2 * Math.PI * k / 12))).ToList());
        var (points, triangles) = Polygon2d.TriangulateWithHoles(plate, holes);
        Assert.Equal(50402, triangles.Count / 3, "the plate's triangles");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var cdt = new TarazedCad.Step.Reading.Cdt(points, triangles);
        double setUp = clock.Elapsed.TotalSeconds;
        cdt.LegalizeAll();
        Assert.True(setUp < 2, $"set up in a fraction of a second ({setUp:F2} s)");
        Assert.Equal(50402, cdt.TriangleCount, "as many triangles after flipping");
        double area = 0;
        for (int t = 0; t < cdt.Tri.Count; t += 3) area += 0.5 * Vec2d.Cross(cdt.Pts[cdt.Tri[t + 1]] - cdt.Pts[cdt.Tri[t]], cdt.Pts[cdt.Tri[t + 2]] - cdt.Pts[cdt.Tri[t]]);
        Assert.RelNear(600.0 * 600 - 3600 * 27, area, 1e-9, "the plate less its holes (27 each)");
    }

    /// <summary>
    /// OFFSET_SURFACE: the box again, each of its planes written as an offset of 4 from a plane 4 further in (along
    /// the plane's own normal). It is the same box, so the same volume, area and six faces.
    /// </summary>
    [Test]
    public static void OffsetSurfaces()
    {
        var lines = File.ReadAllLines(Ref.DataFile("box.step")).ToList();
        var entity = new System.Text.RegularExpressions.Regex(@"^#(\d+) = ([A-Z_0-9]+)\((.*)\);$");
        var at = new Dictionary<int, (int Line, string Type, string Args)>();
        for (int i = 0; i < lines.Count; i++)
            if (entity.Match(lines[i]) is { Success: true } m) at[int.Parse(m.Groups[1].Value)] = (i, m.Groups[2].Value, m.Groups[3].Value);
        static List<int> Refs(string args) => System.Text.RegularExpressions.Regex.Matches(args, @"#(\d+)").Select(x => int.Parse(x.Groups[1].Value)).ToList();
        static Vec3d Triple(string args)
        {
            var n = System.Text.RegularExpressions.Regex.Match(args, @"\(([^()]*)\)").Groups[1].Value.Split(',').Select(x => double.Parse(x, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            return new Vec3d(n[0], n[1], n[2]);
        }
        int next = at.Keys.Max(), planes = 0;
        var added = new List<string>();
        foreach (var (id, (line, type, args)) in at.ToList())
        {
            if (type != "PLANE") continue;
            var place = Refs(at[Refs(args)[0]].Args);                      // origin, normal, x direction
            var back = Triple(at[place[0]].Args) - Triple(at[place[1]].Args) * 4;
            added.Add(FormattableString.Invariant($"#{next + 1} = CARTESIAN_POINT('',({back.X:0.0###############},{back.Y:0.0###############},{back.Z:0.0###############}));"));
            added.Add($"#{next + 2} = AXIS2_PLACEMENT_3D('',#{next + 1},#{place[1]},#{place[2]});");
            added.Add($"#{next + 3} = PLANE('',#{next + 2});");
            lines[line] = $"#{id} = OFFSET_SURFACE('',#{next + 3},4.,.F.);";
            next += 3; planes++;
        }
        Assert.Equal(6, planes, "the box's six planes");
        lines.InsertRange(lines.FindLastIndex(l => l.StartsWith("ENDSEC")), added);
        string path = Path.Combine(Path.GetTempPath(), $"tarazed-step-offset-{Guid.NewGuid():N}.step");
        try
        {
            File.WriteAllLines(path, lines);
            var doc = StepReader.Read(path, null);
            var exp = Ref.Get("box.step").Instances[0];
            var mesh = Ref.Bodies(doc).Single().Body.Mesh;
            Assert.Empty(mesh.Validate());
            Assert.RelNear(exp.Volume, mesh.Volume(), 1e-6, "the volume, with warnings: " + string.Join("; ", doc.Warnings));
            Assert.RelNear(exp.Area, mesh.SurfaceArea(), 1e-6, "the area");
            Assert.Equal(6, mesh.Faces.Count, "six faces");
            Assert.True(mesh.Faces.All(f => f.Kind == SurfaceKind.Offset), "each on an offset surface");
        }
        finally { File.Delete(path); }
    }
}
