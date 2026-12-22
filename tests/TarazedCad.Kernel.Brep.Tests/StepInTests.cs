using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Kernel.Brep;
using TarazedCad.Kernel.Occt;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>
/// The Tarazed kernel's own STEP import (StepIn.cs): files written by OpenCascade, files written by this kernel, and
/// those same files made worse on purpose (seams taken out, coordinates rounded, the skin unstitched, faces turned
/// inside out) the way other programs write them.
/// </summary>
public static class StepInTests
{
    private static string Temp() => Path.Combine(Path.GetTempPath(), $"tarazed-stepin-{Guid.NewGuid():N}.step");
    private static OcctKernel? Reference() => OcctKernel.TryCreate(out var k, out _) ? k : null;

    /// <summary>A file or folder of the repository (found by walking up from where the tests run).</summary>
    private static string Repo(params string[] parts)
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !File.Exists(Path.Combine(d.FullName, "testdata", "step", "cylinder.step"))) d = d.Parent;
        Assert.NotNull(d, "the repository's testdata folder");
        return Path.Combine(new[] { d!.FullName }.Concat(parts).ToArray());
    }

    /// <summary>What reading a file gave: the document, how many solids came exact and as meshes, and the exact bodies' totals.</summary>
    private sealed record Got(ImportedDocument Doc, int Exact, int MeshOnly, double Volume, double Area, int Faces, List<ImportedBody> Bodies, int LooseEdges = 0, double WidestGap = 0);

    private static Got Read(string path)
    {
        var doc = K.Brep.ImportStep(path, TessellationOptions.Default, out var outcome);
        var bodies = doc.Walk().SelectMany(n => n.Node.Bodies).ToList();
        double volume = 0, area = 0; int faces = 0;
        foreach (var b in bodies.Where(b => b.Shape != null))
        {
            var mp = K.Brep.MassProperties(b.Shape!);
            volume += mp.Volume; area += mp.SurfaceArea; faces += K.Brep.FaceCount(b.Shape!);
        }
        return new Got(doc, outcome.Exact, outcome.MeshOnly, volume, area, faces, bodies, outcome.LooseEdges, outcome.WidestGap);
    }

    /// <summary>Writes the text as a STEP file, reads it, deletes it.</summary>
    private static Got ReadText(string text)
    {
        var path = Temp();
        try { File.WriteAllText(path, text); return Read(path); }
        finally { File.Delete(path); }
    }

    /// <summary>The kernel's own STEP file of a shape, as text.</summary>
    private static string Written(string name, Shape shape)
    {
        var path = Temp();
        try { K.Brep.ExportStep(path, new[] { new ExportItem(name, shape, null, Mat4d.Identity) }); return File.ReadAllText(path).Replace("\r", ""); }
        finally { File.Delete(path); }
    }

    private static string Warnings(Got got) => string.Join("; ", got.Doc.Warnings);

    /// <summary>Every body came exact and valid, and together they are the shape: its volume, area and number of faces.</summary>
    private static void Same(string what, Got got, Shape shape, double within = 1e-9)
    {
        Assert.True(got.MeshOnly == 0 && got.Exact > 0, $"{what}: read exactly ({Warnings(got)})");
        foreach (var b in got.Bodies) K.Check(b.Shape!, what);
        var mine = K.Brep.MassProperties(shape);
        Assert.RelNear(mine.Volume, got.Volume, within, what + ": volume");
        Assert.RelNear(mine.SurfaceArea, got.Area, within, what + ": area");
        Assert.Equal(K.Brep.FaceCount(shape), got.Faces, what + ": faces");
    }

    // ---- files made worse on purpose ----

    private static readonly Regex Entity = new(@"^#(\d+) = ([A-Z_0-9]+)\((.*)\);$");
    private static List<long> Refs(string args) => Regex.Matches(args, @"#(\d+)").Select(x => long.Parse(x.Groups[1].Value)).ToList();

    /// <summary>The simple entities of a file by number (line, type, arguments), and the highest number in use.</summary>
    private static (List<string> Lines, Dictionary<long, int> At, Dictionary<long, string> Type, Dictionary<long, string> Args, long Last) Parsed(string text)
    {
        var lines = text.Split('\n').ToList();
        var at = new Dictionary<long, int>(); var type = new Dictionary<long, string>(); var args = new Dictionary<long, string>();
        long last = 0;
        for (int i = 0; i < lines.Count; i++)
        {
            if (lines[i].StartsWith('#')) last = Math.Max(last, long.Parse(lines[i][1..lines[i].IndexOf(' ')]));
            var m = Entity.Match(lines[i]);
            if (!m.Success) continue;
            long id = long.Parse(m.Groups[1].Value);
            at[id] = i; type[id] = m.Groups[2].Value; args[id] = m.Groups[3].Value;
        }
        return (lines, at, type, args, last);
    }

    private static string Joined(List<string> lines, List<string> added)
    {
        lines.InsertRange(lines.FindLastIndex(l => l.StartsWith("ENDSEC")), added);
        return string.Join("\n", lines);
    }

    /// <summary>
    /// The file as a program that knows no seams writes it: every edge that a loop runs along and straight back (a
    /// seam) is taken out of the loop, and what is left of the loop becomes boundaries of their own (the two rims of
    /// a cylinder's side). A corner that only the seam reached (a cone's tip) becomes a VERTEX_LOOP when
    /// <paramref name="tips"/> is set, and is left out otherwise.
    /// </summary>
    private static string Seamless(string text, bool tips)
    {
        var (lines, at, type, args, last) = Parsed(text);
        var added = new List<string>();
        long New(string entity) { added.Add($"#{++last} = {entity};"); return last; }
        foreach (long face in type.Where(t => t.Value == "ADVANCED_FACE").Select(t => t.Key).ToList())
        {
            // ADVANCED_FACE('',(bounds),#surface,.T.)
            string a = args[face];
            int open = a.IndexOf('('), close = a.IndexOf(')');
            var kept = new List<long>();
            bool changed = false;
            foreach (long bound in Refs(a[open..close]))
            {
                long loop = Refs(args[bound])[0];
                if (type[loop] != "EDGE_LOOP") { kept.Add(bound); continue; }
                var oriented = Refs(args[loop]);
                var edges = oriented.Select(o => Refs(args[o])[0]).ToList();
                var seams = edges.GroupBy(e => e).Where(g => g.Count() == 2).Select(g => g.Key).ToHashSet();
                if (seams.Count == 0) { kept.Add(bound); continue; }
                changed = true;
                // The runs between the uses taken out, going round the loop.
                int n = oriented.Count, start = Enumerable.Range(0, n).First(k => seams.Contains(edges[k]));
                var runs = new List<List<long>>(); var run = new List<long>();
                for (int k = 1; k <= n; k++)
                {
                    int j = (start + k) % n;
                    if (seams.Contains(edges[j])) { if (run.Count > 0) runs.Add(run); run = new List<long>(); }
                    else run.Add(oriented[j]);
                }
                // A run that does not close on itself is part of a loop the seam ran through (a hole across the
                // seam): it carries on with the run that starts at the corner where it ends.
                (long From, long To) Ends(List<long> r)
                {
                    long Corner(long o, bool first) { var v = Refs(args[Refs(args[o])[0]]); return args[o].EndsWith(".T.") == first ? v[0] : v[1]; }
                    return (Corner(r[0], true), Corner(r[^1], false));
                }
                for (int i = 0; i < runs.Count; i++)
                    while (Ends(runs[i]) is var ends && ends.From != ends.To)
                    {
                        int next = runs.FindIndex(r => !ReferenceEquals(r, runs[i]) && Ends(r).From == ends.To);
                        if (next < 0) break;
                        runs[i].AddRange(runs[next]);
                        runs.RemoveAt(next);
                        if (next < i) i--;
                    }
                foreach (var r in runs)
                    kept.Add(New($"FACE_BOUND('',#{New($"EDGE_LOOP('',({string.Join(",", r.Select(x => "#" + x))}))")},.T.)"));
                if (!tips) continue;
                var used = runs.SelectMany(r => r).SelectMany(o => Refs(args[Refs(args[o])[0]]).Take(2)).ToHashSet();
                foreach (long tip in seams.SelectMany(e => Refs(args[e]).Take(2)).Distinct().Where(v => !used.Contains(v)))
                    kept.Add(New($"FACE_BOUND('',#{New($"VERTEX_LOOP('',#{tip})")},.T.)"));
            }
            if (changed) lines[at[face]] = $"#{face} = ADVANCED_FACE({a[..open]}({string.Join(",", kept.Select(x => "#" + x))}){a[(close + 1)..]});";
        }
        return Joined(lines, added);
    }

    /// <summary>The file with the coordinates of every point rounded to so many decimals, as a program sparing with digits writes them.</summary>
    private static string Rounded(string text, int decimals) => string.Join("\n", text.Split('\n').Select(l => !l.Contains("= CARTESIAN_POINT(") ? l :
        Regex.Replace(l, @"-?\d+\.\d*(E[-+]?\d+)?", m =>
        {
            string r = Math.Round(double.Parse(m.Value, CultureInfo.InvariantCulture), decimals).ToString("R", CultureInfo.InvariantCulture);
            return r.Contains('.') || r.Contains('E') ? r : r + ".";
        })));

    /// <summary>
    /// The file with its skin unstitched: an edge shared by two faces is written once for each (a second EDGE_CURVE
    /// with corners of its own at the same places), as programs that export loose surfaces do.
    /// </summary>
    private static string Unsewn(string text)
    {
        var (lines, at, type, args, last) = Parsed(text);
        var added = new List<string>();
        long New(string entity) { added.Add($"#{++last} = {entity};"); return last; }
        var seen = new HashSet<long>();
        foreach (long oriented in type.Where(t => t.Value == "ORIENTED_EDGE").Select(t => t.Key).OrderBy(k => k).ToList())
        {
            long edge = Refs(args[oriented])[0];
            if (seen.Add(edge)) continue;
            // EDGE_CURVE('',#start,#end,#curve,.T.): the same curve, new corners at the same points.
            var r = Refs(args[edge]);
            long start = New($"VERTEX_POINT('',#{Refs(args[r[0]])[0]})"), end = r[1] == r[0] ? start : New($"VERTEX_POINT('',#{Refs(args[r[1]])[0]})");
            long copy = New($"EDGE_CURVE('',#{start},#{end},#{r[2]},{args[edge][(args[edge].LastIndexOf(',') + 1)..]})");
            lines[at[oriented]] = lines[at[oriented]].Replace($"#{edge},", $"#{copy},");
        }
        return Joined(lines, added);
    }

    /// <summary>The file with the same_sense flag of some faces turned (every <paramref name="every"/>th one): those faces then face into the solid.</summary>
    private static string FacesTurned(string text, int every)
    {
        int count = 0;
        return string.Join("\n", text.Split('\n').Select(l =>
        {
            if (!l.Contains("= ADVANCED_FACE(") || count++ % every != 0) return l;
            return l.EndsWith(",.T.);") ? l[..^5] + ".F.);" : l[..^5] + ".T.);";
        }));
    }

    /// <summary>The file with every face boundary's orientation flag turned (every loop then runs the wrong way round).</summary>
    private static string BoundsTurned(string text) => string.Join("\n", text.Split('\n').Select(l =>
        !l.Contains("_BOUND(") ? l : l.EndsWith(",.T.);") ? l[..^5] + ".F.);" : l[..^5] + ".T.);"));

    // ---- tests ----

    /// <summary>
    /// The sample files (written by OpenCascade) and the KiCad models: every solid is built exactly, is valid, and
    /// measures what OpenCascade measured when it wrote the file; handed over to OpenCascade it is valid there too.
    /// </summary>
    [Test]
    public static void FilesWrittenByOpenCascadeComeInExactly()
    {
        using var occ = Reference();
        using var expected = JsonDocument.Parse(File.ReadAllText(Repo("testdata", "step", "expected.json")));
        int files = 0;
        foreach (var file in expected.RootElement.GetProperty("files").EnumerateArray())
        {
            string name = file.GetProperty("file").GetString()!;
            var got = Read(Repo("testdata", "step", name));
            Assert.True(got.MeshOnly == 0 && got.Exact > 0, $"{name}: read exactly ({Warnings(got)})");
            var instances = file.GetProperty("instances").EnumerateArray().ToList();
            Assert.Equal(instances.Count, got.Bodies.Count, name + ": bodies");
            // OpenCascade's own figures are close on flat, cylinder and cone faces, looser on balls and rings, and
            // coarse on swept and spline faces (as its figures for this kernel's own shapes are, see StepTests).
            var kinds = got.Bodies.SelectMany(b => b.Mesh.Faces).Select(f => f.Kind).ToHashSet();
            double within = kinds.Any(k => k is SurfaceKind.Extrusion or SurfaceKind.Revolution or SurfaceKind.BSpline or SurfaceKind.Other) ? 5e-4
                : kinds.Any(k => k is SurfaceKind.Sphere or SurfaceKind.Torus) ? 1e-6 : 1e-9;
            Assert.RelNear(instances.Sum(i => i.GetProperty("volume").GetDouble()), got.Volume, within, name + ": volume");
            Assert.RelNear(instances.Sum(i => i.GetProperty("area").GetDouble()), got.Area, within, name + ": area");
            Assert.Equal(instances.Sum(i => i.GetProperty("faces").GetInt32()), got.Faces, name + ": faces");
            Assert.Equal(file.GetProperty("unit").GetString(), got.Doc.SourceUnit, name + ": unit");
            foreach (var b in got.Bodies)
            {
                K.Check(b.Shape!, name);
                // The mesh that comes with the body is the kernel's own of the exact shape, face for face.
                Assert.Equal(K.Brep.FaceCount(b.Shape!), b.Mesh.Faces.Count, name + ": faces of the mesh");
                Assert.Equal(0, K.OpenEdges(b.Mesh), name + ": open edges in the mesh");
                if (occ == null) continue;
                var theirs = occ.Deserialize(K.Brep.ToOpenCascade(b.Shape!));
                Assert.True(occ.IsValid(theirs, out var problem), $"{name}: handed to OpenCascade: {problem}");
                Assert.RelNear(K.Brep.MassProperties(b.Shape!).Volume, occ.MassProperties(theirs).Volume, Math.Max(within, 1e-6), name + ": volume as OpenCascade measures it");
            }
            files++;
        }
        Assert.True(files >= 20, "sample files read");

        // Names, colours and structure come from the file as before: the assembly's three bodies, the one orange face.
        var assembly = Read(Repo("testdata", "step", "assembly.step"));
        Assert.True(assembly.Bodies.All(b => b.Name.Length > 0), "assembly: body names");
        var holes = Read(Repo("testdata", "step", "box_hole.step"));
        Assert.Equal(1, holes.Bodies[0].Mesh.Faces.Count(f => f.Color != null && !f.Color.Value.Equals(holes.Bodies[0].Color!.Value)), "box with holes: faces with a colour of their own");

        // The KiCad connector models: against OpenCascade's own reading of the same file.
        foreach (var model in Directory.GetFiles(Repo("samples", "kicad", "3dmodels"), "*.step"))
        {
            string name = Path.GetFileName(model);
            var got = Read(model);
            Assert.True(got.MeshOnly == 0 && got.Exact > 0, $"{name}: read exactly ({Warnings(got)})");
            foreach (var b in got.Bodies) K.Check(b.Shape!, name);
            if (occ == null) continue;
            var theirs = occ.ImportStep(model, TessellationOptions.Default).Walk().SelectMany(n => n.Node.Bodies).ToList();
            Assert.Equal(theirs.Count, got.Bodies.Count, name + ": bodies");
            Assert.RelNear(theirs.Sum(b => occ.MassProperties(b.Shape!).Volume), got.Volume, 1e-9, name + ": volume");
            Assert.Equal(theirs.Sum(b => occ.FaceCount(b.Shape!)), got.Faces, name + ": faces");
        }
    }

    /// <summary>
    /// What this kernel writes, it reads back as the same solid: every kind of surface and edge it has, mirrored and
    /// squashed ones included. (All but a squashed ring, which is written as a spline surface closed both ways round;
    /// that is said plainly and the body comes as a mesh.)
    /// </summary>
    [Test]
    public static void TheKernelsOwnFilesComeBackTheSame()
    {
        int same = 0;
        foreach (var (name, shape) in Samples.All().Concat(StepTests.Extra()))
        {
            var got = ReadText(Written(name, shape));
            if (name.StartsWith("torus, s"))
            {
                Assert.Equal(1, got.MeshOnly, name + ": read as a mesh");
                Assert.True(Warnings(got).Contains("closes on itself both ways round"), name + ": the reason is given: " + Warnings(got));
                Assert.True(got.Bodies.Count == 1 && got.Bodies[0].Shape == null && !got.Bodies[0].Mesh.IsEmpty, name + ": the body still comes, as a mesh");
                continue;
            }
            Same(name, got, shape);
            Assert.True(got.Doc.Warnings.Count == 0, $"{name}: nothing to repair in a file of our own, but: {Warnings(got)}");
            same++;
        }
        Assert.True(same >= 46, $"shapes read back the same: {same}");
    }

    /// <summary>
    /// Files without seams (as kernels that have none write them): the side of a cylinder is two circles, a cone a
    /// circle and its tip (given as a lone corner, or not at all), a ball nothing. The seams are put in, dividing an
    /// edge where a seam has to end on one, and the solid is the same.
    /// </summary>
    [Test]
    public static void SeamsAreAddedWhereAFileHasNone()
    {
        // Not read without seams (they come as meshes, with the reason): whole balls and rings that are not plain
        // ones (turned ellipses, self-crossing rings, spline surfaces), which have no boundary left at all.
        var beyond = new[] { "ellipse ring", "apple", "lemon", "ellipsoid", "torus, s" };
        int added = 0;
        foreach (bool tips in new[] { false, true })
            foreach (var (name, shape) in Samples.All().Concat(StepTests.Extra()))
            {
                string text = Written(name, shape), bare = Seamless(text, tips);
                if (bare == text) continue;
                var got = ReadText(bare);
                string what = $"{name}, seams taken out{(tips ? ", tips kept" : "")}";
                if (beyond.Any(name.StartsWith) && got.MeshOnly > 0) { Assert.True(got.Doc.Warnings.Any(w => w.Contains("is read as a mesh only")), what + ": the reason is given"); continue; }
                Same(what, got, shape);
                Assert.True(Warnings(got).Contains("seams added"), what + ": said so: " + Warnings(got));
                added++;
            }
        Assert.True(added >= 50, $"files given their seams: {added}");

        // A seam has to end on a corner. Where the rim it reaches has none at the right place, the rim is divided
        // there, in the neighbouring face as well: a cylinder whose two rims have their corners a quarter turn apart.
        var b = K.Brep;
        var twisted = b.Boolean(BooleanOp.Union, b.Cylinder(Frame3d.XY, 5, 8), new[] { b.Cylinder(new Frame3d(new Vec3d(0, 0, 8), Vec3d.UnitY, -Vec3d.UnitX), 5, 6) });
        var one = ReadText(Seamless(Written("twisted", twisted), false));
        Same("rims with corners a quarter turn apart", one, twisted);

        // Holes in the way: the seam is put where it misses them (a tube with a cross hole near the kernel's own seam).
        var drilled = b.Boolean(BooleanOp.Subtract, b.Cylinder(Frame3d.XY, 10, 30), new[] { b.Cylinder(new Frame3d(new Vec3d(-20, 0, 15), Vec3d.UnitY, Vec3d.UnitZ), 3, 40) });
        Same("a cylinder drilled across", ReadText(Seamless(Written("drilled", drilled), false)), drilled);
        var cross = b.Boolean(BooleanOp.Subtract, b.Sphere(Vec3d.Zero, 10), new[] { b.Cylinder(new Frame3d(new Vec3d(-20, 0, 0), Vec3d.UnitY, Vec3d.UnitZ), 3, 40) });
        Same("a ball drilled through", ReadText(Seamless(Written("ball", cross), false)), cross);
        var flat = b.Boolean(BooleanOp.Subtract, b.Sphere(Vec3d.Zero, 10), new[] { b.Box(new Frame3d(new Vec3d(7, -20, -20), Vec3d.UnitX, Vec3d.UnitY), 20, 40, 40) });
        Same("a ball with a flat on its side", ReadText(Seamless(Written("flat", flat), false)), flat);

        // A pin's rounded tip: a ring whose tube reaches its own axis (wider than its round), cut off flat, and
        // written with neither a seam nor the tip: one boundary going right round, and nothing in the file to say
        // where the face closes. It closes where the tube meets the axis, on the side the boundary's way says: the
        // top of each and the bottom, of the outer part (an apple's end) and of the inner part (a lemon's).
        var axis = new Axis3d(Vec3d.Zero, Vec3d.UnitY);
        double a1 = Math.Acos(-3.0 / 7), a2 = Math.Acos(3.0 / 7);
        var apple = b.Revolve(new PlanarProfile(Frame3d.XY, new Region2d(new Loop2d(new ArcSeg2d(new Vec2d(3, 0), 7, -a1, 2 * a1), new LineSeg2d(new Vec2d(0, 7 * Math.Sin(a1)), new Vec2d(0, -7 * Math.Sin(a1)))))), axis, MathX.TwoPi);
        var lemon = b.Revolve(new PlanarProfile(Frame3d.XY, new Region2d(new Loop2d(new ArcSeg2d(new Vec2d(-3, 0), 7, -a2, 2 * a2), new LineSeg2d(new Vec2d(0, 7 * Math.Sin(a2)), new Vec2d(0, -7 * Math.Sin(a2)))))), axis, MathX.TwoPi);
        foreach (var (name, whole) in new[] { ("an apple", apple), ("a lemon", lemon) })
            foreach (bool top in new[] { true, false })
            {
                // (The slab taken off: everything below y = 2, or everything above y = -2.)
                var tip = b.Boolean(BooleanOp.Subtract, whole, new[] { b.Box(new Frame3d(new Vec3d(-20, top ? -20 : -2, -20), Vec3d.UnitX, Vec3d.UnitY), 40, 22, 40) });
                string what = $"the {(top ? "top" : "bottom")} of {name}";
                string bare = Seamless(Written("tip", tip), false);
                Assert.True(!bare.Contains("VERTEX_LOOP"), what + ": the file does not have the tip");
                Same(what + ", no seam and no tip", ReadText(bare), tip);
            }
    }

    /// <summary>
    /// Careless files are put right: coordinates written with few digits (corners moved to where their faces meet,
    /// edges moved or drawn again), a skin whose faces share no edges (sewn), faces and loops and whole solids the
    /// wrong way round (turned).
    /// </summary>
    [Test]
    public static void CarelessFilesAreRepaired()
    {
        var b = K.Brep;
        var tilted = new Frame3d(new Vec3d(3, -4, 5), new Vec3d(1, 2, 0), new Vec3d(0, 1, 3));
        // Bodies whose faces cross where they meet: boxes, cylinders, cones, balls, cut and joined.
        var block = b.Boolean(BooleanOp.Subtract, b.Box(tilted, 40, 30, 20), new[] { b.Cylinder(new Frame3d(tilted.Origin + tilted.XDir * 12 + tilted.YDir * 9, tilted.XDir, tilted.YDir), 5, 30) });
        var sharp = new (string Name, Shape Shape)[]
        {
            ("box", b.Box(tilted, 10, 20, 30)),
            ("cylinder", b.Cylinder(tilted, 5, 12)),
            ("frustum", b.Cone(tilted, 6, 2, 9)),
            ("cone", b.Cone(tilted, 4, 0, 9)),
            ("sphere", b.Sphere(new Vec3d(1.23456789, 2.3456789, 3.456789), 4)),
            ("torus", b.Torus(tilted, 10, 3)),
            ("drilled block", block),
            ("ball on a post", b.Boolean(BooleanOp.Union, b.Cylinder(tilted, 3, 12), new[] { b.Sphere(tilted.Origin + tilted.ZDir.Normalized() * 14, 5) })),
            ("crossed tubes", b.Boolean(BooleanOp.Union, b.Cylinder(Frame3d.XY, 4, 20), new[] { b.Cylinder(new Frame3d(new Vec3d(-10, 0.3, 10), Vec3d.UnitY, Vec3d.UnitZ), 3, 20) })),
        };
        // And swept, turned and spline faces, where an edge that is off has to be drawn again point by point.
        var free = Samples.All().Concat(StepTests.Extra()).Where(x => x.Name is "spline prism" or "ellipse prism" or "vase" or "cylinder, squashed" or "cone, sheared").ToList();
        Assert.Equal(5, free.Count, "free-form samples");
        foreach (var (name, shape) in sharp.Concat(free))
        {
            string text = Written(name, shape);
            // (The free-form ones at one level only: an edge drawn again as a spline makes a body slow to measure.)
            foreach (int decimals in free.Any(f => f.Name == name) ? new[] { 4 } : new[] { 6, 4, 3 })
            {
                // Rounding moves the surfaces themselves by up to half a unit of the last decimal: the solid read is
                // the one those surfaces make, so it differs from the original by about that much.
                var got = ReadText(Rounded(text, decimals));
                Same($"{name}, {decimals} decimals", got, shape, 50 * Math.Pow(10, -decimals));
                // (A box on a tilted frame has no coordinate that survives rounding; a ball's few points may all survive it.)
                if (name is "box" or "drilled block") Assert.True(Warnings(got).Contains("corners moved") && Warnings(got).Contains("edges moved"), $"{name}, {decimals} decimals: said so: {Warnings(got)}");
            }
            // Seams out and digits short at once.
            if (Seamless(text, false) != text && !free.Any(f => f.Name == name)) Same(name + ", no seams, 4 decimals", ReadText(Rounded(Seamless(text, false), 4)), shape, 5e-3);

            var loose = ReadText(Unsewn(text));
            Same(name + ", unstitched", loose, shape);
            Assert.True(Warnings(loose).Contains("corners written twice joined") && Warnings(loose).Contains("edges written twice made one"), name + ", unstitched: said so: " + Warnings(loose));

            Same(name + ", loops backwards", ReadText(BoundsTurned(text)), shape);
        }

        // Faces turned inside out. (Not asked of balls and rings: there the way a face's loops run is all that
        // says which part of the surface the face is, so a file that has it wrong is not second-guessed.)
        foreach (var (name, shape) in new[] { sharp[0], sharp[1], sharp[2], sharp[6] })
        {
            string text = Written(name, shape);
            var some = ReadText(FacesTurned(text, 3));
            Same(name + ", every third face turned", some, shape);
            Assert.True(Warnings(some).Contains("faces turned to face outward"), name + ": said so: " + Warnings(some));
            var all = ReadText(FacesTurned(text, 1));
            Same(name + ", inside out", all, shape);
            Assert.True(Warnings(all).Contains("turned right side out"), name + ": said so: " + Warnings(all));
        }

        // Rounded corners and other faces that touch without crossing: put right while the file is good to about
        // the kernel's own tolerance (a ten-millionth of the body's size); a coarser file's faces no longer touch.
        // An ordinary reading says so and declines it; the loose reading (on by default since v191, the author's
        // ruling) builds it with the mark, and it is the plate.
        var plate = b.Extrude(new PlanarProfile(tilted, Profiles.Slot().Region), 2, 9);
        Same("slot plate, 7 decimals", ReadText(Rounded(Written("plate", plate), 7)), plate, 1e-5);
        string coarseText = Rounded(Written("plate", plate), 3);
        bool was = StepIn.LooseSolids;
        try
        {
            StepIn.LooseSolids = false;
            var coarse = ReadText(coarseText);
            Assert.True(coarse.MeshOnly == 1 && Warnings(coarse).Contains("not where its faces meet"), "slot plate, 3 decimals, an ordinary reading: declined with the reason: " + Warnings(coarse));
            StepIn.LooseSolids = true;
            var loose = ReadText(coarseText);
            Assert.True(loose.Exact == 1 && loose.MeshOnly == 0, "slot plate, 3 decimals, read loosely: built: " + Warnings(loose));
            foreach (var body in loose.Bodies) K.Check(body.Shape!, "slot plate, 3 decimals, read loosely");
            Assert.True(loose.Bodies.All(x => x.Note != null && x.Note.StartsWith("built loosely: ", StringComparison.Ordinal)), "slot plate, 3 decimals, read loosely: marked");
            Assert.RelNear(b.MassProperties(plate).Volume, loose.Volume, 1e-3, "slot plate, 3 decimals, read loosely: volume");
            Assert.Equal(b.FaceCount(plate), loose.Faces, "slot plate, 3 decimals, read loosely: faces");
        }
        finally { StepIn.LooseSolids = was; }
    }

    /// <summary>
    /// A file whose faces do not quite meet where it says they do (as files from programs that keep a tolerance on
    /// every edge are): the solid is built all the same, its edges there kept where the file has them, each with the
    /// gap measured along it. Such a solid is valid, and stays so when it is saved, moved, scaled, handed to
    /// OpenCascade and cut.
    /// </summary>
    [Test]
    public static void FacesThatDoNotQuiteMeetAreKeptWithTheirGap()
    {
        var b = K.Brep;
        var plate = BlendCases.Plate;
        // One of the plate's four rounded corners, its cylinder a quarter of a micron out of place: on one side it
        // now stops short of the flat it ran into smoothly (or pokes through it, whichever corner it is).
        var (lines, at, type, args, _) = Parsed(Written("plate", plate));
        long cylinder = type.First(t => t.Value == "CYLINDRICAL_SURFACE").Key, origin = Refs(args[Refs(args[cylinder])[0]])[0];
        lines[at[origin]] = Regex.Replace(lines[at[origin]], @"'',\(([^,]+),", m => "'',(" + (double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) + 0.00025).ToString("R", CultureInfo.InvariantCulture) + ",");
        var got = ReadText(string.Join("\n", lines));
        Assert.True(got.Exact == 1 && got.MeshOnly == 0, "built: " + Warnings(got));
        Assert.True(got.LooseEdges >= 1 && got.LooseEdges <= 6, $"{got.LooseEdges} edges kept beside their faces");
        Assert.True(got.WidestGap > 1e-4 && got.WidestGap < 3e-4, $"the gap is the quarter micron ({got.WidestGap:G3})");
        Assert.True(got.Doc.Warnings.Any(w => w.Contains("kept where the file has") && w.Contains("gap of up to")), "said in the warnings: " + Warnings(got));
        var shape = (BrepShape)got.Bodies[0].Shape!;
        K.Check(shape, "plate with a corner out of place", null, 0.015);
        Assert.Equal(b.FaceCount(plate), b.FaceCount(shape), "faces");
        Assert.RelNear(b.MassProperties(plate).Volume, b.MassProperties(shape).Volume, 1e-5, "volume");
        int Loose(Shape s) => ((BrepShape)s).Edges().Count(e => e.Slack > 0);
        double Widest(Shape s) => ((BrepShape)s).Edges().Max(e => e.Slack);
        Assert.Equal(got.LooseEdges, Loose(shape), "loose edges of the shape");

        // Saved and read back; turned and moved; three times the size (the gaps with it).
        var again = b.Deserialize(b.Serialize(shape));
        Assert.True(b.IsValid(again, out var problem), "saved and read back: " + problem);
        Assert.Equal(Loose(shape), Loose(again), "loose edges after saving");
        Assert.Near(Widest(shape), Widest(again), 1e-15, "the gap after saving");
        var moved = b.Transform(shape, Mat4d.Translate(5, -3, 2) * Mat4d.Rotate(new Vec3d(1, 2, 3).Normalized(), 0.7));
        Assert.True(b.IsValid(moved, out problem), "turned and moved: " + problem);
        Assert.Near(Widest(shape), Widest(moved), 1e-12, "the gap after moving");
        var larger = b.Transform(shape, Mat4d.Scale(3));
        Assert.True(b.IsValid(larger, out problem), "three times the size: " + problem);
        Assert.RelNear(3 * Widest(shape), Widest(larger), 1e-9, "the gap at three times the size");

        // A hole drilled through the middle: the loose edges are not touched and stay as they are.
        var drilled = b.Boolean(BooleanOp.Subtract, shape, new[] { b.Cylinder(BlendCases.At(20, 15, -5), 4, 20) });
        Assert.True(b.IsValid(drilled, out problem), "drilled: " + problem);
        Assert.RelNear(b.MassProperties(shape).Volume - Math.PI * 16 * 10, b.MassProperties(drilled).Volume, 1e-9, "drilled: volume");
        Assert.Equal(Loose(shape), Loose(drilled), "loose edges after drilling");

        // The flat side furthest from the loose corner tilted: what the draft does not touch it keeps, loose edges
        // and all.
        var far = Enumerable.Range(0, b.FaceCount(shape)).Where(i => shape.Faces.ElementAt(i) is { Surface: PlaneSurface } f && f.Outward(0, 0).X < -0.9).ToList();
        Assert.Equal(1, far.Count, "the side at x = 0");
        var leaning = b.Draft(shape, far, Vec3d.UnitZ, new Plane3d(Vec3d.Zero, Vec3d.UnitZ), 3 * Math.PI / 180);
        Assert.True(b.IsValid(leaning, out problem), "a far side drafted: " + problem);
        Assert.True(b.MassProperties(leaning).Volume < b.MassProperties(shape).Volume - 20, "a far side drafted: volume");
        Assert.Equal(Loose(shape), Loose(leaning), "loose edges after the draft");

        // OpenCascade is told how loose each such edge is, and finds the solid sound.
        if (Reference() is { } occ)
            using (occ)
                Assert.True(occ.IsValid(occ.Deserialize(b.ToOpenCascade(shape)), out problem), "handed to OpenCascade: " + problem);

        // A face of a box five microns off (more than a corner is moved to repair a file written with few digits,
        // less than is allowed a loose edge): three flat faces always meet somewhere, so the corners go there and
        // nothing is left loose.
        (lines, at, type, args, _) = Parsed(Written("box", b.Box(Frame3d.XY, 10, 20, 30)));
        long plane = type.First(t => t.Value == "PLANE").Key;
        origin = Refs(args[Refs(args[plane])[0]])[0];
        lines[at[origin]] = Regex.Replace(lines[at[origin]], @"-?\d+\.\d*(E[-+]?\d+)?", m => (double.Parse(m.Value, CultureInfo.InvariantCulture) + 0.005).ToString("R", CultureInfo.InvariantCulture) is var r && (r.Contains('.') || r.Contains('E')) ? r : r + ".");
        var box = ReadText(string.Join("\n", lines));
        Assert.True(box.Exact == 1 && box.MeshOnly == 0 && box.LooseEdges == 0, "box with a face five microns off: " + Warnings(box));
        K.Check(box.Bodies[0].Shape!, "box with a face five microns off");
        Assert.True(Math.Abs(box.Volume - 6000) > 0.5 && Math.Abs(box.Volume - 6000) < 3.5, $"its volume is that of the box with the face where its plane is ({box.Volume})");
    }

    /// <summary>
    /// A file whose faces miss each other by more than an ordinary reading keeps (a twentieth of a millimetre) and
    /// less than StepSolid.Loosest: a mesh as before, unless loose solids are asked for (StepIn.LooseSolids, off by
    /// default until the author decides). Then it is built, passes the check with its gaps, and the body carries a note
    /// saying how loose it is and how sure its volume is.
    /// </summary>
    [Test]
    public static void ASolidWhoseFacesMissByATenthIsBuiltLooselyByDefaultAndSaysSo()
    {
        var b = K.Brep;
        var plate = BlendCases.Plate;
        // One rounded corner's cylinder moved 0.08 mm out of place (the part of the author's that needed this misses by up
        // to 0.101 mm).
        var (lines, at, type, args, _) = Parsed(Written("plate", plate));
        long cylinder = type.First(t => t.Value == "CYLINDRICAL_SURFACE").Key, origin = Refs(args[Refs(args[cylinder])[0]])[0];
        lines[at[origin]] = Regex.Replace(lines[at[origin]], @"'',\(([^,]+),", m => "'',(" + (double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) + 0.08).ToString("R", CultureInfo.InvariantCulture) + ",");
        string text = string.Join("\n", lines);
        bool was = StepIn.LooseSolids;
        // The author's ruling (v191): read loosely unless the environment says TARAZEDCAD_STEP_LOOSE=0.
        if (Environment.GetEnvironmentVariable("TARAZEDCAD_STEP_LOOSE") != "0")
            Assert.True(was, "a solid declined only for its gaps is read loosely by default");
        try
        {
            StepIn.LooseSolids = false;
            var strict = ReadText(text);
            Assert.True(strict.Exact == 0 && strict.MeshOnly == 1 && Warnings(strict).Contains("not where its faces meet"), "an ordinary reading: a mesh, with the reason: " + Warnings(strict));
            Assert.True(strict.Bodies.All(x => x.Note == null), "an ordinary reading: no note");

            StepIn.LooseSolids = true;
            var loose = ReadText(text);
            Assert.True(loose.Exact == 1 && loose.MeshOnly == 0, "read loosely: built: " + Warnings(loose));
            var body = loose.Bodies.Single();
            Assert.True(body.Note != null && body.Note.StartsWith("built loosely: the file's edges are up to ", StringComparison.Ordinal) && body.Note.Contains("volume uncertain by about"), "the body says it was built loosely: " + body.Note);
            Assert.True(loose.Doc.Warnings[0].StartsWith("1 body was built loosely:", StringComparison.Ordinal), "first among the warnings: " + Warnings(loose));
            Assert.True(loose.WidestGap > 0.05 && loose.WidestGap <= StepSolid.Loosest, $"the gap kept is past the ordinary limit and within the loose one ({loose.WidestGap:G3})");
            K.Check(body.Shape!, "built loosely", null, 0.2);
            // The plate's volume is 37235.40 (BlendCases); a corner's round 0.08 mm out of place changes it by
            // well under a tenth of a per cent.
            Assert.RelNear(b.MassProperties(plate).Volume, loose.Volume, 1e-3, "volume: the plate's, near enough");

            // A file that an ordinary reading builds is read the same way when loose solids are asked for: no note.
            var good = ReadText(Written("plate", plate));
            Assert.True(good.Exact == 1 && good.Bodies.Single().Note == null && !good.Doc.Warnings.Any(w => w.Contains("built loosely")), "a good file: no note: " + Warnings(good));
        }
        finally { StepIn.LooseSolids = was; }
    }

    /// <summary>What cannot be built exactly comes as a mesh, with the reason in the document's warnings.</summary>
    [Test]
    public static void WhatCannotBeBuiltComesAsAMeshWithTheReason()
    {
        var b = K.Brep;
        string box = Written("box", b.Box(Frame3d.XY, 10, 20, 30));
        void Declined(string what, string text, string reason)
        {
            var got = ReadText(text);
            Assert.True(got.Exact == 0 && got.MeshOnly == 1, what + ": not built");
            Assert.True(got.Bodies.Count == 1 && got.Bodies[0].Shape == null, what + ": the body has no exact shape");
            Assert.True(got.Doc.Warnings.Any(w => w.Contains("is read as a mesh only") && w.Contains(reason)), $"{what}: the reason ({reason}) is given: {Warnings(got)}");
        }

        // A face left out of the shell.
        var (lines, at, type, args, _) = Parsed(box);
        long shell = type.First(t => t.Value == "CLOSED_SHELL").Key;
        var faces = Refs(args[shell]);
        lines[at[shell]] = $"#{shell} = CLOSED_SHELL('',({string.Join(",", faces.Skip(1).Select(f => "#" + f))}));";
        Declined("a box with a face missing", string.Join("\n", lines), "skin is not closed");

        // A face moved away from the others: its plane half a millimetre along and tilted by three degrees, which
        // leaves it up to half a millimetre from the corners the file gives it. (A tenth of that, and the corners
        // would be moved to where the faces meet: see FacesThatDoNotQuiteMeetAreKeptWithTheirGap.)
        (lines, at, type, args, _) = Parsed(box);
        long plane = type.First(t => t.Value == "PLANE").Key, origin = Refs(args[Refs(args[plane])[0]])[0];
        lines[at[origin]] = Regex.Replace(lines[at[origin]], @"'',\(([^,]+),", m => "'',(" + (double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) + 0.5).ToString("R", CultureInfo.InvariantCulture) + ",");
        (lines, at, type, args, _) = Parsed(Regex.Replace(string.Join("\n", lines), @"= DIRECTION\('',\(0\.,0\.,-1\.\)\)", "= DIRECTION('',(0.05,0.,-1.))"));
        Declined("a box with a face tilted and moved", string.Join("\n", lines), "not where its faces meet");

        // A faceted solid: flat polygons, no surfaces.
        const string faceted = @"ISO-10303-21;
HEADER;
FILE_DESCRIPTION((''),'2;1');
FILE_NAME('t.step','',(''),(''),'','','');
FILE_SCHEMA(('AUTOMOTIVE_DESIGN'));
ENDSEC;
DATA;
#1 = CARTESIAN_POINT('',(0.,0.,0.));
#2 = CARTESIAN_POINT('',(10.,0.,0.));
#3 = CARTESIAN_POINT('',(0.,10.,0.));
#4 = CARTESIAN_POINT('',(0.,0.,10.));
#5 = POLY_LOOP('',(#1,#3,#2));
#6 = POLY_LOOP('',(#1,#2,#4));
#7 = POLY_LOOP('',(#2,#3,#4));
#8 = POLY_LOOP('',(#3,#1,#4));
#9 = FACE_OUTER_BOUND('',#5,.T.);
#10 = FACE_OUTER_BOUND('',#6,.T.);
#11 = FACE_OUTER_BOUND('',#7,.T.);
#12 = FACE_OUTER_BOUND('',#8,.T.);
#13 = FACE('',(#9));
#14 = FACE('',(#10));
#15 = FACE('',(#11));
#16 = FACE('',(#12));
#17 = CLOSED_SHELL('',(#13,#14,#15,#16));
#18 = FACETED_BREP('tet',#17);
ENDSEC;
END-ISO-10303-21;
";
        Declined("a faceted solid", faceted, "faceted solid");
        var mesh = ReadText(faceted).Bodies[0].Mesh;
        Assert.Near(1000.0 / 6, mesh.Volume(), 1e-9, "the faceted solid's mesh");

        Assert.Throws<KernelException>(() => K.Brep.ImportStep(Path.Combine(Path.GetTempPath(), "no-such-file.step"), TessellationOptions.Default), "a file that is not there");
    }

    private static Vec3d[,] Grid(int nu, int nv, Func<int, int, Vec3d> at)
    {
        var grid = new Vec3d[nu, nv];
        for (int i = 0; i < nu; i++)
            for (int j = 0; j < nv; j++) grid[i, j] = at(i, j);
        return grid;
    }

    /// <summary>
    /// OFFSET_SURFACE: a face that lies a given distance off another surface, along that surface's normal. A box
    /// 10 × 20 × 30 is written, and each of its six planes replaced by an offset of 4 from a surface 4 further in:
    /// first from a plane (which is read as the plane 4 further out again), then from a flat spline patch (which is
    /// read as this kernel's own offset surface). Either way the box comes back: 6000 mm³, 2200 mm², six faces.
    /// </summary>
    [Test]
    public static void OffsetSurfacesAreRead()
    {
        var b = K.Brep;
        var box = b.Box(Frame3d.XY, 10, 20, 30);
        string text = Written("box", box);
        static Vec3d Triple(string args)
        {
            var n = Regex.Match(args, @"\(([^()]*)\)").Groups[1].Value.Split(',').Select(x => double.Parse(x, CultureInfo.InvariantCulture)).ToArray();
            return new Vec3d(n[0], n[1], n[2]);
        }
        static string Point(Vec3d p) => FormattableString.Invariant($"CARTESIAN_POINT('',({p.X:0.0###############},{p.Y:0.0###############},{p.Z:0.0###############}))");
        foreach (bool spline in new[] { false, true })
        {
            string what = spline ? "a box of offsets from flat spline patches" : "a box of offsets from planes";
            var (lines, at, type, args, last) = Parsed(text);
            var added = new List<string>();
            long New(string entity) { added.Add($"#{++last} = {entity};"); return last; }
            int planes = 0;
            foreach (long plane in type.Where(t => t.Value == "PLANE").Select(t => t.Key).ToList())
            {
                // PLANE('',#placement); AXIS2_PLACEMENT_3D('',#origin,#normal,#x).
                var place = Refs(args[Refs(args[plane])[0]]);
                Vec3d o = Triple(args[place[0]]), z = Triple(args[place[1]]), x = Triple(args[place[2]]), y = Vec3d.Cross(z, x);
                var back = o - z * 4;
                long basis;
                if (!spline) basis = New($"PLANE('',#{New($"AXIS2_PLACEMENT_3D('',#{New(Point(back))},#{place[1]},#{place[2]})")})");
                else
                {
                    // One piece of degree one each way, 100 across: it runs along x as u grows and along y as v
                    // grows, so its normal (∂u × ∂v) is the plane's own.
                    long P(double i, double j) => New(Point(back + x * i + y * j));
                    basis = New($"B_SPLINE_SURFACE_WITH_KNOTS('',1,1,((#{P(-50, -50)},#{P(-50, 50)}),(#{P(50, -50)},#{P(50, 50)})),.UNSPECIFIED.,.F.,.F.,.F.,(2,2),(2,2),(0.,1.),(0.,1.),.UNSPECIFIED.)");
                }
                lines[at[plane]] = $"#{plane} = OFFSET_SURFACE('',#{basis},4.,.F.);";
                planes++;
            }
            Assert.Equal(6, planes, what + ": the six planes of the box");
            var got = ReadText(Joined(lines, added));
            Same(what, got, box);
            Assert.RelNear(6000, got.Volume, 1e-9, what + ": 10 × 20 × 30");
            Assert.RelNear(2200, got.Area, 1e-9, what + ": 2·(200 + 300 + 600)");
            var surfaces = FreeFormCases.Faces(got.Bodies.Single().Shape!).Select(f => f.Surface).ToList();
            if (!spline) Assert.True(surfaces.All(s => s is PlaneSurface), what + ": read as planes");
            else Assert.True(surfaces.All(s => s is OffsetSurface { Basis: BSplineSurface } off && Math.Abs(Math.Abs(off.D) - 4) < 1e-12), what + ": read as offsets by 4 of the spline patches");
            using var occ = Reference();
            if (occ == null) continue;
            var theirs = occ.Deserialize(K.Brep.ToOpenCascade(got.Bodies.Single().Shape!));
            Assert.True(occ.IsValid(theirs, out var problem), what + ", handed to OpenCascade: " + problem);
            Assert.RelNear(6000, occ.MassProperties(theirs).Volume, 1e-6, what + ": as OpenCascade measures it");
        }

        // The other way (−4 from a patch 4 further out) is the same box; an offset of an offset is added up.
        {
            var (lines, at, type, args, last) = Parsed(text);
            var added = new List<string>();
            long New(string entity) { added.Add($"#{++last} = {entity};"); return last; }
            foreach (long plane in type.Where(t => t.Value == "PLANE").Select(t => t.Key).ToList())
            {
                var place = Refs(args[Refs(args[plane])[0]]);
                Vec3d o = Triple(args[place[0]]), z = Triple(args[place[1]]), x = Triple(args[place[2]]), y = Vec3d.Cross(z, x);
                var beyond = o + z * 4;
                long P(double i, double j) => New(Point(beyond + x * i + y * j));
                long patch = New($"B_SPLINE_SURFACE_WITH_KNOTS('',1,1,((#{P(-50, -50)},#{P(-50, 50)}),(#{P(50, -50)},#{P(50, 50)})),.UNSPECIFIED.,.F.,.F.,.F.,(2,2),(2,2),(0.,1.),(0.,1.),.UNSPECIFIED.)");
                long first = New($"OFFSET_SURFACE('',#{patch},-1.5,.F.)");
                lines[at[plane]] = $"#{plane} = OFFSET_SURFACE('',#{first},-2.5,.F.);";
            }
            var got = ReadText(Joined(lines, added));
            Same("a box of offsets of offsets", got, box);
        }
    }

    /// <summary>
    /// OFFSET_SURFACE off a round surface: a cylinder, cone, ball or ring moved out or in is again one of its own
    /// kind, and is read as that. A can, a cone with its top cut off, a ball and a ring are written, and each round
    /// surface replaced by an offset (2 out, then 1.5 in) of the same kind of surface made smaller or larger to
    /// suit: a cylinder or ball by the distance in radius, a cone by the distance over the cosine of its half
    /// angle, a ring in its tube. Each comes back as the body it was, on plain round surfaces.
    /// </summary>
    [Test]
    public static void OffsetsOfRoundSurfacesAreReadAsRoundSurfaces()
    {
        var b = K.Brep;
        var bodies = new (string Name, Shape Shape, string Kind)[]
        {
            ("a can", b.Cylinder(new Frame3d(new Vec3d(1, 2, 3), Vec3d.UnitY, Vec3d.UnitZ), 5, 20), "CYLINDRICAL_SURFACE"),
            ("a cut-off cone", b.Cone(new Frame3d(new Vec3d(-2, 0, 1), Vec3d.UnitX, Vec3d.UnitY), 9, 5, 7), "CONICAL_SURFACE"),
            ("a cone that widens", b.Cone(Frame3d.XY, 4, 8, 6), "CONICAL_SURFACE"),
            ("a ball", b.Sphere(new Vec3d(3, -1, 2), 7), "SPHERICAL_SURFACE"),
            ("a ring", b.Torus(new Frame3d(new Vec3d(0, 4, 0), Vec3d.UnitX, Vec3d.UnitY), 12, 4), "TOROIDAL_SURFACE"),
        };
        static double Number(string text) => double.Parse(text, CultureInfo.InvariantCulture);
        static string Written1(double x) => x.ToString("0.0###############", CultureInfo.InvariantCulture);
        foreach (var (name, shape, kind) in bodies)
            foreach (double d in new[] { 2.0, -1.5 })
            {
                string what = $"{name}, its round face {(d > 0 ? $"{d} out from a smaller one" : $"{-d} in from a larger one")}";
                var (lines, at, type, args, last) = Parsed(Written(name, shape));
                var added = new List<string>();
                int replaced = 0;
                foreach (long id in type.Where(t => t.Value == kind).Select(t => t.Key).ToList())
                {
                    // name, placement, then the sizes: radius; radius and half angle; major and minor.
                    var parts = args[id].Split(',');
                    switch (kind)
                    {
                        case "CONICAL_SURFACE": parts[2] = Written1(Number(parts[2]) - d / Math.Cos(Number(parts[3]))); break;
                        case "TOROIDAL_SURFACE": parts[3] = Written1(Number(parts[3]) - d); break;
                        default: parts[2] = Written1(Number(parts[2]) - d); break;
                    }
                    added.Add($"#{++last} = {kind}({string.Join(",", parts)});");
                    lines[at[id]] = $"#{id} = OFFSET_SURFACE('',#{last},{Written1(d)},.F.);";
                    replaced++;
                }
                Assert.True(replaced > 0, what + ": the file has such a surface");
                var got = ReadText(Joined(lines, added));
                Same(what, got, shape);
                var surfaces = FreeFormCases.Faces(got.Bodies.Single().Shape!).Select(f => f.Surface).ToList();
                Assert.True(surfaces.All(x => x is PlaneSurface or CylinderSurface or ConeSurface or SphereSurface or TorusSurface), what + ": read on plain round surfaces (" + string.Join(", ", surfaces.Select(x => x.GetType().Name).Distinct()) + ")");
                using var occ = Reference();
                if (occ == null) continue;
                var theirs = occ.Deserialize(K.Brep.ToOpenCascade(got.Bodies.Single().Shape!));
                Assert.True(occ.IsValid(theirs, out var problem), what + ", handed to OpenCascade: " + problem);
                Assert.RelNear(K.Brep.MassProperties(shape).Volume, occ.MassProperties(theirs).Volume, 1e-9, what + ": as OpenCascade measures it");
            }

        // An offset that leaves nothing: a cylinder of radius 3 moved 5 towards its axis. Said, and shown as a mesh.
        {
            var (lines, at, type, args, last) = Parsed(Written("can", bodies[0].Shape));
            var added = new List<string>();
            foreach (long id in type.Where(t => t.Value == "CYLINDRICAL_SURFACE").Select(t => t.Key).ToList())
            {
                var parts = args[id].Split(',');
                parts[2] = "3.";
                added.Add($"#{++last} = CYLINDRICAL_SURFACE({string.Join(",", parts)});");
                lines[at[id]] = $"#{id} = OFFSET_SURFACE('',#{last},-5.,.F.);";
            }
            var got = ReadText(Joined(lines, added));
            Assert.True(got.Exact == 0 && got.MeshOnly == 1, "an offset through the axis: not built");
            Assert.True(got.Doc.Warnings.Any(w => w.Contains("an offset by 5 mm of a cylinder of radius 3 mm")), "and the reason is given: " + Warnings(got));
        }
    }

    /// <summary>
    /// Bodies hollowed by this kernel, written to STEP and read again. The inside of a hollowed free-form body is
    /// an offset surface, and goes into the file as STEP's own (OFFSET_SURFACE: the basis and the distance) where
    /// the basis is a surface STEP has: a pushed spline, a turned spline, a spline surface, and a lofted surface
    /// in its spline form (carried on as far as the inside reaches past the loft's own ends, which it does at the
    /// open end of a body that widens or narrows). This kernel reads it as its own offset surface off the same
    /// basis, so the body comes back as exactly what it was, not as a spline fitted to its inside.
    /// </summary>
    [Test]
    public static void AHollowedBodyGoesToStepAndBackAsItsOffsets()
    {
        using var occ = Reference();
        foreach (string name in new[] { "wavy block", "vase", "leaf", "tapered wavy block", "square to round", "barrel" })
        {
            var body = FreeFormCases.Bodies().First(x => x.Name == name).Make();
            var hollow = K.Brep.Shell(body, new[] { FreeFormCases.Flat(body)[^1] }, 1);
            int inside = FreeFormCases.Faces(hollow).Count(f => f.Surface is OffsetSurface);
            Assert.True(inside > 0, name + ": its inside is an offset surface");
            string text = Written(name, hollow);
            int written = Regex.Matches(text, @"= OFFSET_SURFACE\(").Count;
            Assert.Equal(inside, written, name + ": every offset face written as an OFFSET_SURFACE");
            var got = ReadText(text);
            // (To a part in fifty million: the edges where two insides meet are followed afresh on reading.)
            Same(name + ", from STEP", got, hollow, 2e-8);
            var faces = FreeFormCases.Faces(got.Bodies.Single().Shape!);
            Assert.Equal(inside, faces.Count(f => f.Surface is OffsetSurface off && Math.Abs(Math.Abs(off.D) - 1) < 1e-12), name + ", from STEP: its inside is the offset by 1 again");
            Assert.True(faces.Where(f => f.Surface is OffsetSurface).All(f => ((OffsetSurface)f.Surface).Basis is ExtrusionSurface or RevolutionSurface or BSplineSurface or CylinderSurface),
                name + ", from STEP: off a basis of the kind it had (" + string.Join(", ", faces.Where(f => f.Surface is OffsetSurface).Select(f => ((OffsetSurface)f.Surface).Basis.GetType().Name).Distinct()) + ")");
            // Written again from what was read: the same file, as far as its surfaces go.
            Assert.Equal(written, Regex.Matches(Written(name, got.Bodies.Single().Shape!), @"= OFFSET_SURFACE\(").Count, name + ": written again as offsets");
            if (occ == null) continue;
            // OpenCascade reads the same file as the same body.
            var path = Temp();
            try
            {
                File.WriteAllText(path, text);
                var theirs = occ.ImportStep(path, TessellationOptions.Default).Walk().SelectMany(n => n.Node.Bodies).Select(x => x.Shape).First(x => x != null)!;
                Assert.True(occ.IsValid(theirs, out var problem), name + ", read by OpenCascade: " + problem);
                Assert.RelNear(K.Brep.MassProperties(hollow).Volume, occ.MassProperties(theirs).Volume, 1e-3, name + ", as OpenCascade reads and measures it");
            }
            finally { File.Delete(path); }
            // And handed over directly, its inside goes as OpenCascade's own offset surface.
            var handed = K.Brep.ToOpenCascade(hollow);
            Assert.Equal(inside, Regex.Matches(System.Text.Encoding.Latin1.GetString(handed), @"\n11 ").Count, name + ": handed over as offset surfaces");
            var taken = occ.Deserialize(handed);
            Assert.True(occ.IsValid(taken, out var why), name + ", handed to OpenCascade: " + why);
            Assert.RelNear(K.Brep.MassProperties(hollow).Volume, occ.MassProperties(taken).Volume, 1e-3, name + ", handed to OpenCascade");
        }
    }

    /// <summary>
    /// A spline surface that closes on itself in a single piece (other programs write a full turn as one piece of
    /// degree six to fourteen) is a closed surface, and a face that goes right round it gets its seam. A tube 20
    /// long with flat ends, whose outline is one closed piece of degree 6: seven control points, the first and
    /// last the same.
    /// </summary>
    /// <summary>
    /// A cone cut by a flat face along its axis meets that face in a hyperbola; cut parallel to its side, in a
    /// parabola. Other programs write those edges as HYPERBOLA and PARABOLA, curves this kernel has no kind for and
    /// used to read as nothing (a nut with its chamfer came in as a mesh, eighteen such edges drawn straight). Each
    /// edge is now read as the stretch of the curve between its two corners, which a spline of degree 2 with one
    /// weight is exactly. Two bodies written by hand: what lies of a cone (apex at z = −2, as wide as it is high)
    /// beyond the plane x = 3 and under z = 6, and what lies of it under the plane x = z and under z = 6. Their
    /// volumes are added up from the slices' areas.
    /// </summary>
    [Test]
    public static void HyperbolaAndParabolaEdgesAreRead()
    {
        static double Sum(Func<double, double> area, double from, double to)
        {
            // (Simpson's rule, finely: the first slices of the hyperbola's body grow like a square root.)
            const int n = 2000000; double sum = area(from) + area(to), h = (to - from) / n;
            for (int i = 1; i < n; i++) sum += area(from + i * h) * (i % 2 == 1 ? 4 : 2);
            return sum * h / 3;
        }
        foreach (bool hyperbola in new[] { true, false })
        {
            List<string> step = new() { "ISO-10303-21;", "HEADER;", "FILE_DESCRIPTION((''),'2;1');", "FILE_NAME('t.step','',(''),(''),'','','');", "FILE_SCHEMA(('AUTOMOTIVE_DESIGN'));", "ENDSEC;", "DATA;" };
            int id = 0;
            int New(string entity) { id++; step.Add("#" + id.ToString(CultureInfo.InvariantCulture) + " = " + entity + ";"); return id; }
            string Num(double x) => x.ToString("0.0###############", CultureInfo.InvariantCulture);
            int Pt(Vec3d p) => New($"CARTESIAN_POINT('',({Num(p.X)},{Num(p.Y)},{Num(p.Z)}))");
            int Dir(Vec3d d) => New($"DIRECTION('',({Num(d.X)},{Num(d.Y)},{Num(d.Z)}))");
            int Place(Vec3d at, Vec3d z, Vec3d x) => New($"AXIS2_PLACEMENT_3D('',#{Pt(at)},#{Dir(z.Normalized())},#{Dir(x.Normalized())})");
            int Corner(Vec3d p) => New($"VERTEX_POINT('',#{Pt(p)})");
            int Edge(int from, int to, int curve) => New($"EDGE_CURVE('',#{from},#{to},#{curve},.T.)");
            int Face(int surface, params (int Edge, bool Along)[] round) =>
                New($"ADVANCED_FACE('',(#{New($"FACE_OUTER_BOUND('',#{New($"EDGE_LOOP('',({string.Join(",", round.Select(r => "#" + New($"ORIENTED_EDGE('',*,*,#{r.Edge},{(r.Along ? ".T." : ".F.")})")))}))")},.T.)")}),#{surface},.T.)");
            // Where the cut meets the top (z = 6, where the cone's radius is 8): x = 3 or x = 6, and y either way.
            double x = hyperbola ? 3 : 6, y = Math.Sqrt(64 - x * x);
            int low = Corner(new Vec3d(x, -y, 6)), high = Corner(new Vec3d(x, y, 6));
            // The cut's curve. The hyperbola: centre on the cone's axis line as the plane sees it, (3, 0, −2), opening
            // upwards, both half-axes 3; its own y runs towards −y. The parabola: tip at (−1, 0, −1), opening up the
            // slope, focal length √2/2.
            int curve = hyperbola
                ? New($"HYPERBOLA('',#{Place(new Vec3d(3, 0, -2), Vec3d.UnitX, Vec3d.UnitZ)},3.,3.)")
                : New($"PARABOLA('',#{Place(new Vec3d(-1, 0, -1), new Vec3d(-1, 0, 1), new Vec3d(1, 0, 1))},{Num(Math.Sqrt(2) / 2)})");
            int cut = hyperbola ? Edge(high, low, curve) : Edge(low, high, curve);
            int line = Edge(low, high, New($"LINE('',#{Pt(new Vec3d(x, -y, 6))},#{New($"VECTOR('',#{Dir(Vec3d.UnitY)},1.)")})"));
            int circle = New($"CIRCLE('',#{Place(new Vec3d(0, 0, 6), Vec3d.UnitZ, Vec3d.UnitX)},8.)");
            // (The body beyond x = 3 has the short arc, through the +x side; the one under x = z the long one, round the back.)
            int arc = hyperbola ? Edge(low, high, circle) : Edge(high, low, circle);
            int flat = New($"PLANE('',#{(hyperbola ? Place(new Vec3d(3, 0, 0), -Vec3d.UnitX, Vec3d.UnitY) : Place(Vec3d.Zero, new Vec3d(1, 0, -1), Vec3d.UnitY))})");
            int top = New($"PLANE('',#{Place(new Vec3d(0, 0, 6), Vec3d.UnitZ, Vec3d.UnitX)})");
            // (The cone's own seam is put on the side its face does not reach.)
            int cone = New($"CONICAL_SURFACE('',#{Place(Vec3d.Zero, Vec3d.UnitZ, hyperbola ? -Vec3d.UnitX : Vec3d.UnitX)},2.,{Num(Math.PI / 4)})");
            var faces = hyperbola
                ? new[] { Face(flat, (cut, true), (line, true)), Face(top, (arc, true), (line, false)), Face(cone, (cut, false), (arc, false)) }
                : new[] { Face(flat, (cut, true), (line, false)), Face(top, (arc, true), (line, true)), Face(cone, (arc, false), (cut, false)) };
            New($"MANIFOLD_SOLID_BREP('cut cone',#{New($"CLOSED_SHELL('',({string.Join(",", faces.Select(f => "#" + f))}))")})");
            step.Add("ENDSEC;"); step.Add("END-ISO-10303-21;");

            string what = hyperbola ? "the cone beyond x = 3" : "the cone under x = z";
            var got = ReadText(string.Join("\n", step) + "\n");
            Assert.True(got.MeshOnly == 0 && got.Exact == 1, $"{what} is read exactly ({Warnings(got)})");
            Assert.True(got.Doc.Warnings.Count == 0, $"{what}: nothing to remark ({Warnings(got)})");
            K.Check(got.Bodies[0].Shape!, what);
            Assert.Equal(3, got.Faces, what);
            // A slice at height z is a disc of radius z + 2, less (or only) what lies beyond the chord at x = 3 or x = z.
            static double Beyond(double radius, double chord) => radius * radius * Math.Acos(chord / radius) - chord * Math.Sqrt(Math.Max(0, radius * radius - chord * chord));
            double volume = hyperbola ? Sum(z => Beyond(z + 2, 3), 1, 6) : Sum(z => Math.PI * (z + 2) * (z + 2) - Beyond(z + 2, z), -1, 6);
            Assert.RelNear(volume, got.Volume, 1e-8, what + ": the slices added up");
            // (The cut edge is one piece of degree 2 and passes through the curve's own tip.)
            var edge = ((BrepShape)got.Bodies[0].Shape!).Edges().Single(e => e.Curve is BSpline3);
            var tip = hyperbola ? new Vec3d(3, 0, 1) : new Vec3d(-1, 0, -1);
            Assert.True(((BSpline3)edge.Curve!).Degree == 2 && Vec3d.Distance(edge.Curve.At(edge.Curve.ParamOf(tip, 0.5 * (edge.T0 + edge.T1))), tip) < 1e-12, what + ": the cut's tip is on its edge");
        }
    }

    /// <summary>
    /// A body rounded by OpenCascade, written by it to a STEP file, is read: every edge of a frustum with an oval
    /// post standing in it. The last line of one of OpenCascade's round surfaces is all but folded onto itself
    /// (the surface moves five hundred-thousandths of a millimetre there for a twentieth of its range), and the
    /// trace of the edge along that line, followed from its middle outwards, settled a little way in from it: an
    /// edge that lies on the surface exactly got a trace two ten-thousandths of a millimetre off it, and the
    /// solid failed its own check. A trace that is off its curve is now looked for afresh at those places.
    /// </summary>
    [Test]
    public static void ARoundMadeByOpenCascadeIsReadBack()
    {
        using var occ = Reference();
        if (occ == null) { Assert.Skip("OpenCascade is not available"); return; }
        var (body, edges, name) = BlendSurveyTests.Case(50, 4);
        var theirs = occ.Fillet(occ.Deserialize(K.Brep.ToOpenCascade(body)), edges, 0.8);
        var path = Temp();
        try
        {
            occ.ExportStep(path, new[] { new ExportItem("rounded", theirs, null, Mat4d.Identity) });
            var got = Read(path);
            Assert.True(got.MeshOnly == 0 && got.Exact == 1, $"{name}, rounded by OpenCascade: read exactly ({Warnings(got)})");
            K.Check(got.Bodies[0].Shape!, name);
            // (OpenCascade's own figure for a body with fitted round faces is good to about a part in ten thousand.)
            Assert.RelNear(occ.MassProperties(theirs).Volume, got.Volume, 1e-4, name + ": the volume OpenCascade gives it");
        }
        finally { File.Delete(path); }
    }

    /// <summary>
    /// A body whose top is one patch of a spline surface, a dome over a square: written by hand, with straight
    /// edges that lie along the patch's own four sides. Its box reaches the dome's top (a quarter of the middle
    /// pole's height, for a patch of degree 2 each way), which is found on a grid sized by the patch's spans and
    /// degree; its edges' traces are straight lines of the patch's map, known from their two ends; and its volume
    /// is the height times the square's area over nine.
    /// </summary>
    [Test]
    public static void ADomeOfOneSplinePatchIsReadWithItsTopInItsBox()
    {
        const double side = 30, height = 20;
        List<string> step = new() { "ISO-10303-21;", "HEADER;", "FILE_DESCRIPTION((''),'2;1');", "FILE_NAME('t.step','',(''),(''),'','','');", "FILE_SCHEMA(('AUTOMOTIVE_DESIGN'));", "ENDSEC;", "DATA;" };
        int id = 0;
        int New(string entity) { id++; step.Add("#" + id.ToString(CultureInfo.InvariantCulture) + " = " + entity + ";"); return id; }
        string Num(double x) => x.ToString("0.0###############", CultureInfo.InvariantCulture);
        int Pt(Vec3d p) => New($"CARTESIAN_POINT('',({Num(p.X)},{Num(p.Y)},{Num(p.Z)}))");
        int Dir(Vec3d d) => New($"DIRECTION('',({Num(d.X)},{Num(d.Y)},{Num(d.Z)}))");
        var at = new[] { new Vec3d(0, 0, 0), new Vec3d(side, 0, 0), new Vec3d(side, side, 0), new Vec3d(0, side, 0) };
        var corners = at.Select(p => New($"VERTEX_POINT('',#{Pt(p)})")).ToArray();
        var edges = Enumerable.Range(0, 4).Select(i => New($"EDGE_CURVE('',#{corners[i]},#{corners[(i + 1) % 4]},#{New($"LINE('',#{Pt(at[i])},#{New($"VECTOR('',#{Dir((at[(i + 1) % 4] - at[i]).Normalized())},1.)")})")},.T.)")).ToArray();
        int Face(int surface, bool along) => New($"ADVANCED_FACE('',(#{New($"FACE_OUTER_BOUND('',#{New($"EDGE_LOOP('',({string.Join(",", (along ? edges : edges.Reverse()).Select(e => "#" + New($"ORIENTED_EDGE('',*,*,#{e},{(along ? ".T." : ".F.")})")))}))")},.T.)")}),#{surface},.T.)");
        int flat = New($"PLANE('',#{New($"AXIS2_PLACEMENT_3D('',#{Pt(Vec3d.Zero)},#{Dir(-Vec3d.UnitZ)},#{Dir(Vec3d.UnitX)})")})");
        var rows = string.Join(",", Enumerable.Range(0, 3).Select(i => "(" + string.Join(",", Enumerable.Range(0, 3).Select(j => "#" + Pt(new Vec3d(side * i / 2, side * j / 2, i == 1 && j == 1 ? height : 0)))) + ")"));
        int dome = New($"B_SPLINE_SURFACE_WITH_KNOTS('',2,2,({rows}),.UNSPECIFIED.,.F.,.F.,.F.,(3,3),(3,3),(0.,1.),(0.,1.),.UNSPECIFIED.)");
        New($"MANIFOLD_SOLID_BREP('dome',#{New($"CLOSED_SHELL('',(#{Face(dome, true)},#{Face(flat, false)}))")})");
        step.Add("ENDSEC;"); step.Add("END-ISO-10303-21;");

        var got = ReadText(string.Join("\n", step) + "\n");
        Assert.True(got.MeshOnly == 0 && got.Exact == 1, $"the dome is read exactly ({Warnings(got)})");
        var body = (BrepShape)got.Bodies[0].Shape!;
        K.Check(body, "the dome");
        var box = Bounds.Of(body);
        Assert.Near(height / 4, box.Max.Z, 1e-12, "the dome's top");
        Assert.True(Math.Abs(box.Min.Z) <= 1e-12 && Math.Abs(box.Max.X - side) <= 1e-12 && Math.Abs(box.Min.X) <= 1e-12, "the rest of its box");
        Assert.RelNear(height * side * side / 9, got.Volume, 1e-10, "the dome's volume");
        var top = body.Faces.Single(f => f.Surface is BSplineSurface);
        Assert.True(top.Loops[0].Coedges.All(c => c.Pcurve is Line2), "the dome's edges are straight lines of its map");
    }

    /// <summary>
    /// The trace of an edge on a surface, tried first as the straight line through the places of its two ends (as
    /// it is where files are read): the same line as the long way finds for an edge along one of the surface's own
    /// lines, and no line at all for anything else: a curved trace, and a whole circle, whose two ends are one place.
    /// </summary>
    [Test]
    public static void ATraceAlongASurfacesOwnLineIsKnownFromItsEnds()
    {
        static void Same(string what, Surface s, Curve3 c, double from, double to)
        {
            var middle = s.Inverse(c.At(0.5 * (from + to)), new Vec2d(double.NaN, double.NaN));
            Curve2 slow = PlaneSplit.Pcurve(s, c, from, to, middle), quick = PlaneSplit.Pcurve(s, c, from, to, middle, quick: true);
            Assert.True(slow.GetType() == quick.GetType(), $"{what}: {quick.GetType().Name} the quick way, {slow.GetType().Name} the long way");
            for (int i = 0; i <= 8; i++)
            {
                double t = from + (to - from) * i / 8;
                Assert.True(Vec2d.Distance(slow.At(t), quick.At(t)) <= 1e-12 * (1 + slow.At(t).Length), $"{what}: the two ways apart by {Vec2d.Distance(slow.At(t), quick.At(t)):G3} at {t}");
            }
        }
        var post = new CylinderSurface(new Vec3d(1, 2, 3), new Vec3d(5, 0, 0), new Vec3d(0, 5, 0), Vec3d.UnitZ);
        Same("a straight line up a post", post, new Line3(new Vec3d(1, 7, 3), Vec3d.UnitZ), 2, 9);
        Same("a circle round a post, part of it", post, new Ellipse3(new Vec3d(1, 2, 7), new Vec3d(5, 0, 0), new Vec3d(0, 5, 0)), 0.3, 2.9);
        Same("a circle round a post, all of it", post, new Ellipse3(new Vec3d(1, 2, 7), new Vec3d(5, 0, 0), new Vec3d(0, 5, 0)), 0, MathX.TwoPi);
        double lean = 0.4;
        Same("the oval a slanted plane cuts", post, new Ellipse3(new Vec3d(1, 2, 7), new Vec3d(5, 0, 5 * lean), new Vec3d(0, 5, 0)), 0.3, 2.9);
        var wave = new BSpline3(3, new double[] { 0, 0, 0, 0, 1, 2, 3, 3, 3, 3 }, new[] { new Vec3d(0, 0, 0), new Vec3d(4, 6, 0), new Vec3d(9, -3, 0), new Vec3d(14, 5, 0), new Vec3d(19, -2, 0), new Vec3d(24, 1, 0) });
        var wall = new ExtrusionSurface(wave, Vec3d.UnitZ);
        Same("a straight line up a wavy wall", wall, new Line3(wave.At(1.3), Vec3d.UnitZ), 0, 8);
        Same("a slanted line across a wavy wall's straight part", wall, new Line3(wave.At(1.3), new Vec3d(0, 0, 1)), -3, 5);
        var patch = new BSplineSurface(2, 2, new double[] { 0, 0, 0, 1, 1, 1 }, new double[] { 0, 0, 0, 1, 1, 1 }, Grid(3, 3, (i, j) => new Vec3d(15 * i, 15 * j, i == 1 && j == 1 ? 20 : 0)));
        Same("a side of a spline patch", patch, new Line3(Vec3d.Zero, Vec3d.UnitX), 0, 30);
    }

    /// <summary>
    /// A point on one end of a surface that comes round almost to where it began is found there. The four spline
    /// faces of a split spring washer are such surfaces (one span of degree 11 round the ring, the two ends a
    /// quarter of a millimetre apart and a step apart in height): a corner lying on the far end was looked for
    /// from the near end, the search ran out past that end onto the surface carried on and rested a gap's width
    /// from the corner, and the washer came in as a mesh, "one of its corners is not where its faces meet (off by
    /// 0.241 mm)". Here: a strip round a ring of radius 12, 359° of it, climbing half a millimetre on the way.
    /// </summary>
    [Test]
    public static void APointOnTheFarEndOfASplitRingIsFoundThere()
    {
        const int pieces = 72;
        var knots = new double[pieces + 3];
        for (int i = 0; i <= pieces; i++) knots[i + 1] = i;
        knots[pieces + 2] = pieces;
        var strip = new BSplineSurface(1, 1, new double[] { 0, 0, 1, 1 }, knots, Grid(2, pieces + 1, (i, j) =>
        {
            double angle = MathX.TwoPi * (359.0 / 360) * j / pieces;
            return new Vec3d(12 * Math.Cos(angle), 12 * Math.Sin(angle), 5 * i + 0.5 * j / pieces);
        }));
        foreach (double u in new[] { 0.5, 0.52, 0.6, 0.9 })
        {
            var p = strip.At(u, pieces);
            var uv = strip.Inverse(p, new Vec2d(double.NaN, double.NaN));
            Assert.True(Vec3d.Distance(strip.At(uv.X, uv.Y), p) < 1e-9 && Math.Abs(uv.Y - pieces) < 1e-6, $"a point at {u} across the far end: found at v = {uv.Y} of {pieces}, {Vec3d.Distance(strip.At(uv.X, uv.Y), p):G3} mm off");
            p = strip.At(u, 0);
            uv = strip.Inverse(p, new Vec2d(double.NaN, double.NaN));
            Assert.True(Vec3d.Distance(strip.At(uv.X, uv.Y), p) < 1e-9 && Math.Abs(uv.Y) < 1e-6, $"a point at {u} across the near end: found at v = {uv.Y}, {Vec3d.Distance(strip.At(uv.X, uv.Y), p):G3} mm off");
        }
    }

    /// <summary>
    /// Asked only where it is, a spline curve or surface works out its point and nothing of its slope, and the
    /// point is the one it gives with the slope, to the last digit: the same sums in the same order. (Reading a
    /// lead screw asks for half a million such points, and the slopes were three quarters of the work.) Tried
    /// plain and weighted, open and closed, inside the range and carried on past it.
    /// </summary>
    [Test]
    public static void ASplinesPointAloneIsThePointItGivesWithItsSlope()
    {
        var plain = new BSplineSurface(3, 2, new double[] { 0, 0, 0, 0, 1, 2.5, 4, 4, 4, 4 }, new double[] { 0, 0, 0, 1, 1, 3, 3, 3 },
            Grid(6, 5, (i, j) => new Vec3d(3 * i + 0.3 * j * j, 2 * j - 0.1 * i * i, Math.Sin(0.7 * i) * Math.Cos(0.9 * j))));
        var weights = new double[6, 5];
        for (int i = 0; i < 6; i++)
            for (int j = 0; j < 5; j++) weights[i, j] = 1 + 0.25 * ((i * 3 + j * 5) % 4);
        var weighted = new BSplineSurface(3, 2, plain.UKnots, plain.VKnots, plain.Poles, weights);
        // (Closed round u: the last row of control points is the first again.)
        var round = new BSplineSurface(2, 1, new double[] { 0, 0, 0, 1, 2, 3, 4, 4, 4 }, new double[] { 0, 0, 1, 1 },
            Grid(6, 2, (i, j) => new Vec3d(5 * Math.Cos(MathX.TwoPi * (i % 5) / 5), 5 * Math.Sin(MathX.TwoPi * (i % 5) / 5), 4 * j + 0.2 * (i % 5))));
        Assert.True(round.UClosed, "the closed surface closes");
        foreach (var (name, s) in new[] { ("plain", plain), ("weighted", weighted), ("closed", round) })
            for (int i = -3; i <= 43; i++)
                for (int j = -3; j <= 33; j++)
                {
                    double u = s.UFirst + (s.ULast - s.UFirst) * i / 40, v = s.VFirst + (s.VLast - s.VFirst) * j / 30;
                    s.Eval(u, v, out var with, out _, out _);
                    var alone = s.At(u, v);
                    Assert.True(alone.X == with.X && alone.Y == with.Y && alone.Z == with.Z, $"the {name} surface at ({u}, {v}): {alone} alone, {with} with the slope");
                }
        var poles = Enumerable.Range(0, 9).Select(i => new Vec3d(2 * i, Math.Sin(1.3 * i), 0.1 * i * i)).ToArray();
        var knots = new double[] { 0, 0, 0, 0, 0.5, 1.5, 2, 2, 3.5, 5, 5, 5, 5 };
        foreach (var (name, c) in new[] { ("plain", new BSpline3(3, knots, poles)), ("weighted", new BSpline3(3, knots, poles, Enumerable.Range(0, 9).Select(i => 1 + 0.5 * (i % 3)).ToArray())) })
            for (int i = -5; i <= 105; i++)
            {
                double t = 5.0 * i / 100;
                c.Eval(t, out var with, out _);
                var alone = c.At(t);
                Assert.True(alone.X == with.X && alone.Y == with.Y && alone.Z == with.Z, $"the {name} curve at {t}: {alone} alone, {with} with the slope");
            }
    }

    /// <summary>
    /// A solid of which nothing can be drawn is left out of the document, and that is said. A lead screw from a
    /// parts library has a second solid beside the screw: two faces of a cylinder, each bounded by one edge that
    /// runs from a corner to itself along a straight line, so of no length. It used to come in as a body with no
    /// triangles, a name in the list with nothing to see or pick, and (being a solid that was not built) sent the
    /// whole file to OpenCascade as well, which read a body of 8.5e101 mm³ from it.
    /// </summary>
    [Test]
    public static void ASolidWithNothingToDrawIsLeftOut()
    {
        var lines = File.ReadAllLines(Repo("testdata", "step", "cylinder.step")).ToList();
        // The file's one shape representation: the second solid is added to its items.
        int at = lines.FindIndex(l => l.Contains("ADVANCED_BREP_SHAPE_REPRESENTATION("));
        Assert.True(at >= 0 && !lines[at].TrimEnd().EndsWith(","), "the sample file's shape representation, on one line");
        int open = lines[at].IndexOf("(", lines[at].IndexOf("''", StringComparison.Ordinal), StringComparison.Ordinal), close = lines[at].IndexOf(")", open, StringComparison.Ordinal);
        lines[at] = lines[at][..close] + ",#9000" + lines[at][close..];
        int end = lines.FindLastIndex(l => l.Trim() == "ENDSEC;");
        lines.InsertRange(end, new[]
        {
            "#9000 = MANIFOLD_SOLID_BREP('',#9001);", "#9001 = CLOSED_SHELL('',(#9002));", "#9002 = ADVANCED_FACE('',(#9003),#9010,.T.);",
            "#9003 = FACE_BOUND('',#9004,.F.);", "#9004 = EDGE_LOOP('',(#9005));", "#9005 = ORIENTED_EDGE('',*,*,#9006,.T.);",
            "#9006 = EDGE_CURVE('',#9007,#9007,#9014,.T.);", "#9007 = VERTEX_POINT('',#9008);", "#9008 = CARTESIAN_POINT('',(4.,0.,150.));",
            "#9010 = CYLINDRICAL_SURFACE('',#9011,4.);", "#9011 = AXIS2_PLACEMENT_3D('',#9012,#9013,#9017);", "#9012 = CARTESIAN_POINT('',(0.,0.,0.));",
            "#9013 = DIRECTION('',(0.,0.,1.));", "#9014 = LINE('',#9015,#9016);", "#9015 = CARTESIAN_POINT('',(4.,0.,0.));",
            "#9016 = VECTOR('',#9013,1.);", "#9017 = DIRECTION('',(1.,0.,0.));",
        });
        var alone = Read(Repo("testdata", "step", "cylinder.step"));
        var got = ReadText(string.Join("\n", lines) + "\n");
        Assert.True(got.Exact == 1 && got.MeshOnly == 0, $"one solid, and none read as a mesh ({Warnings(got)})");
        Assert.Equal(1, got.Bodies.Count, "the solid with nothing to draw is not a body");
        Assert.True(got.Doc.Warnings.Any(w => w.Contains("#9000 is left out: nothing of it can be drawn")), Warnings(got));
        Assert.RelNear(alone.Volume, got.Volume, 1e-15, "the cylinder as it is read alone");
    }

    [Test]
    public static void ASplineSurfaceClosedInOnePieceIsRead()
    {
        // The outline: one closed piece of degree 6 whose first and last control points are the same. Not a circle
        // (no single polynomial piece is); its area is found by adding up the outline itself, finely.
        var ring = new[] { new Vec2d(5, 0), new Vec2d(5, 6), new Vec2d(-4, 7), new Vec2d(-8, 0), new Vec2d(-4, -7), new Vec2d(5, -6), new Vec2d(5, 0) };
        static double Choose(int n, int k) { double c = 1; for (int i = 1; i <= k; i++) c = c * (n - k + i) / i; return c; }
        Vec2d At(double t) { var p = Vec2d.Zero; for (int i = 0; i <= 6; i++) p += ring[i] * (Choose(6, i) * Math.Pow(t, i) * Math.Pow(1 - t, 6 - i)); return p; }
        double area = 0, length = 0;
        const int steps = 200000;
        for (int i = 0; i < steps; i++) { Vec2d a = At((double)i / steps), c = At((i + 1.0) / steps); area += 0.5 * Vec2d.Cross(a, c); length += Vec2d.Distance(a, c); }

        var surface = new BSplineSurface(6, 1, new double[] { 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 1, 1, 1 }, new double[] { 0, 0, 1, 1 },
            Grid(7, 2, (i, j) => new Vec3d(ring[i].X, ring[i].Y, 20 * j)));
        Assert.True(surface.UClosed, "seven rows, the first and last the same: closed");
        var back = new BSplineSurface(2, 1, new double[] { 0, 0, 0, 1, 1, 1 }, new double[] { 0, 0, 1, 1 },
            Grid(3, 2, (i, j) => new Vec3d(i == 1 ? 3 : 0, 0, 20 * j)));
        Assert.True(!back.UClosed, "three rows, out and back along itself: not closed");

        // As a file: the tube with its two flat ends, each end's outline one closed spline edge, and no seam.
        List<string> step = new() { "ISO-10303-21;", "HEADER;", "FILE_DESCRIPTION((''),'2;1');", "FILE_NAME('t.step','',(''),(''),'','','');", "FILE_SCHEMA(('AUTOMOTIVE_DESIGN'));", "ENDSEC;", "DATA;" };
        int id = 0;
        int New(string entity) { id++; step.Add("#" + id.ToString(CultureInfo.InvariantCulture) + " = " + entity + ";"); return id; }
        string Num(double x) => x.ToString("0.0###############", CultureInfo.InvariantCulture);
        int Pt(Vec3d p) => New($"CARTESIAN_POINT('',({Num(p.X)},{Num(p.Y)},{Num(p.Z)}))");
        int Dir(Vec3d d) => New($"DIRECTION('',({Num(d.X)},{Num(d.Y)},{Num(d.Z)}))");
        int Outline(double z) => New($"B_SPLINE_CURVE_WITH_KNOTS('',6,({string.Join(",", ring.Select(q => "#" + Pt(new Vec3d(q.X, q.Y, z))))}),.UNSPECIFIED.,.T.,.F.,(7,7),(0.,1.),.UNSPECIFIED.)");
        int low = New($"VERTEX_POINT('',#{Pt(new Vec3d(5, 0, 0))})"), high = New($"VERTEX_POINT('',#{Pt(new Vec3d(5, 0, 20))})");
        int lowEdge = New($"EDGE_CURVE('',#{low},#{low},#{Outline(0)},.T.)"), highEdge = New($"EDGE_CURVE('',#{high},#{high},#{Outline(20)},.T.)");
        int Bound(int edge, bool along) => New($"FACE_BOUND('',#{New($"EDGE_LOOP('',(#{New($"ORIENTED_EDGE('',*,*,#{edge},{(along ? ".T." : ".F.")})")}))")},.T.)");
        int Plane(double z) => New($"PLANE('',#{New($"AXIS2_PLACEMENT_3D('',#{Pt(new Vec3d(0, 0, z))},#{Dir(Vec3d.UnitZ)},#{Dir(Vec3d.UnitX)})")})");
        var rows = string.Join(",", ring.Select(q => $"(#{Pt(new Vec3d(q.X, q.Y, 0))},#{Pt(new Vec3d(q.X, q.Y, 20))})"));
        int side = New($"B_SPLINE_SURFACE_WITH_KNOTS('',6,1,({rows}),.UNSPECIFIED.,.T.,.F.,.F.,(7,7),(2,2),(0.,1.),(0.,1.),.UNSPECIFIED.)");
        // (The outline runs counter-clockwise seen from above: so does the top's boundary, and the bottom's the other way.)
        int top = New($"ADVANCED_FACE('',(#{Bound(highEdge, true)}),#{Plane(20)},.T.)");
        int bottom = New($"ADVANCED_FACE('',(#{Bound(lowEdge, true)}),#{Plane(0)},.F.)");
        int wall = New($"ADVANCED_FACE('',(#{Bound(lowEdge, true)},#{Bound(highEdge, false)}),#{side},.T.)");
        New($"MANIFOLD_SOLID_BREP('tube',#{New($"CLOSED_SHELL('',(#{top},#{bottom},#{wall}))")})");
        step.Add("ENDSEC;"); step.Add("END-ISO-10303-21;");

        var got = ReadText(string.Join("\n", step) + "\n");
        Assert.True(got.MeshOnly == 0 && got.Exact == 1, $"the tube is read exactly ({Warnings(got)})");
        K.Check(got.Bodies[0].Shape!, "the tube");
        // Handed to OpenCascade it is the same body: its wall lies on the surface's own turn, not one before or after.
        using (var occ = Reference())
            if (occ != null)
            {
                var theirs = occ.Deserialize(K.Brep.ToOpenCascade(got.Bodies[0].Shape!));
                Assert.True(occ.IsValid(theirs, out var problem), "the tube, handed to OpenCascade: " + problem);
                Assert.RelNear(20 * area, occ.MassProperties(theirs).Volume, 1e-4, "the tube as OpenCascade measures it");
                Assert.RelNear(20 * area, occ.Tessellate(theirs, new TessellationOptions { LinearDeflection = 0.005, AngularDeflection = 0.05 }).Volume(), 2e-3, "the tube as OpenCascade draws it");
            }
        Assert.RelNear(20 * area, got.Volume, 1e-7, "the outline's area times 20");
        Assert.RelNear(20 * length + 2 * area, got.Area, 1e-7, "the outline's length times 20, and the two ends");
        Assert.Equal(3, got.Faces, "the wall and the two ends");
    }

    /// <summary>
    /// A body read from a file and then handed to OpenCascade (for an operation the Tarazed kernel does not do on it)
    /// is the same body there. The side of a cone or cylinder read from a file has its seam found from the seam's
    /// two ends, and in files from other programs their angles differ in the seventeenth digit (an axis written
    /// as (0, 2.2e-16, 1)). OpenCascade does not always take such a trace for a seam's: given the side of a
    /// chamfered foot whose seam leaned by 1e-17 on one side of the surface and not on the other, it called the
    /// body valid, then drew and measured it without that side (nine bodies among 149 files, cans and cups).
    /// So no trace is handed over leaning. A taper from radius 35 to 40 over 5 (π·5·(35² + 35·40 + 40²)/3 =
    /// 22 122 mm³) and a post of radius 8, 15 long (π·8²·15 = 3016 mm³), each put out of true by a hair in 24
    /// ways: some are then read with a leaning seam, none is handed over with one, and OpenCascade has the same
    /// body each time.
    /// </summary>
    [Test]
    public static void ASeamReadFromAFileIsHandedOverUpright()
    {
        using var occ = Reference();
        if (occ == null) { Assert.Skip("OpenCascade is not available"); return; }
        var b = K.Brep;
        var bodies = new (string Name, Shape Shape, double Volume)[]
        {
            ("taper", b.Cone(Frame3d.XY, 35, 40, 5), Math.PI * 5 * (35 * 35 + 35 * 40 + 40 * 40) / 3),
            ("post", b.Cylinder(Frame3d.XY, 8, 15), Math.PI * 64 * 15),
        };
        var fine = new TessellationOptions { LinearDeflection = 0.002, AngularDeflection = 0.05 };
        int leaning = 0;
        foreach (var (name, shape, volume) in bodies)
            for (int k = 0; k < 24; k++)
            {
                // Out of true by what a program's own arithmetic leaves: turned a few parts in 10^16 about a line
                // in the XY plane, and moved as little along Y.
                var hair = Mat4d.Translate(0, (k - 12) * 1e-15, 0) * Mat4d.Rotate(new Vec3d(Math.Cos(k), Math.Sin(k), 0), (k + 1) * 1e-16);
                string what = $"{name}, out of true {k}";
                var got = ReadText(Written(name, b.Transform(shape, hair)));
                Assert.True(got.MeshOnly == 0 && got.Exact == 1, $"{what}: read exactly ({Warnings(got)})");
                Assert.RelNear(volume, got.Volume, 1e-9, what + ": its volume");
                // (How many of them have a seam whose trace is not exactly upright as read: the case in point.)
                foreach (var face in FreeFormCases.Faces(got.Bodies[0].Shape!))
                    foreach (var c in face.Loops.SelectMany(l => l.Coedges))
                        if (c.Pcurve is Line2 line && face.Surface is not PlaneSurface && line.D.X != 0 && Math.Abs(line.D.X) < 1e-9 * Math.Abs(line.D.Y)) leaning++;
                var handed = b.ToOpenCascade(got.Bodies[0].Shape!);
                // What is handed over has no trace that leans by a hair: its straight traces (records "1 x y dx dy"
                // between "Curve2ds" and "Curves") run exactly along u or v, or properly across.
                var text = System.Text.Encoding.ASCII.GetString(handed).Replace("\r", "").Split('\n');
                int from = Array.FindIndex(text, l => l.StartsWith("Curve2ds")), to = Array.FindIndex(text, l => l.StartsWith("Curves"));
                Assert.True(from >= 0 && to > from, what + ": the traces in what is handed over");
                foreach (var record in text[(from + 1)..to].Where(l => l.StartsWith("1 ")))
                {
                    var n = record.Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(1).Select(x => double.Parse(x, CultureInfo.InvariantCulture)).ToArray();
                    Assert.True(!(n[2] != 0 && Math.Abs(n[2]) < 1e-9 * Math.Abs(n[3])) && !(n[3] != 0 && Math.Abs(n[3]) < 1e-9 * Math.Abs(n[2])), $"{what}: a trace handed over leans by a hair ({record.Trim()})");
                }
                var theirs = occ.Deserialize(handed);
                Assert.True(occ.IsValid(theirs, out var problem), $"{what}, handed to OpenCascade: {problem}");
                Assert.RelNear(volume, occ.MassProperties(theirs).Volume, 1e-6, what + ": as OpenCascade measures it");
                Assert.RelNear(volume, occ.Tessellate(theirs, fine).Volume(), 2e-3, what + ": as OpenCascade draws it");
            }
        Assert.True(leaning > 0, "some of the seams read lean by a hair (or this test shows nothing)");
    }

    /// <summary>
    /// A STEP file of bodies with flat faces and straight edges, written out in full from their corners: the edges
    /// as pairs of corners, each face as the edges round it (the number of an edge, negative minus one for
    /// "backwards": −1 is edge 0 backwards) counter-clockwise seen from outside. All the faces go into one shell.
    /// </summary>
    private static string Polyhedron(Vec3d[] corners, (int From, int To)[] edges, int[][] faces)
    {
        List<string> step = new() { "ISO-10303-21;", "HEADER;", "FILE_DESCRIPTION((''),'2;1');", "FILE_NAME('t.step','',(''),(''),'','','');", "FILE_SCHEMA(('AUTOMOTIVE_DESIGN'));", "ENDSEC;", "DATA;" };
        int id = 0;
        int New(string entity) { id++; step.Add("#" + id.ToString(CultureInfo.InvariantCulture) + " = " + entity + ";"); return id; }
        string Num(double x) => x.ToString("0.0###############", CultureInfo.InvariantCulture);
        int Pt(Vec3d p) => New($"CARTESIAN_POINT('',({Num(p.X)},{Num(p.Y)},{Num(p.Z)}))");
        int Dir(Vec3d d) => New($"DIRECTION('',({Num(d.X)},{Num(d.Y)},{Num(d.Z)}))");
        var vertex = corners.Select(c => New($"VERTEX_POINT('',#{Pt(c)})")).ToArray();
        var edge = edges.Select(e => New($"EDGE_CURVE('',#{vertex[e.From]},#{vertex[e.To]},#{New($"LINE('',#{Pt(corners[e.From])},#{New($"VECTOR('',#{Dir((corners[e.To] - corners[e.From]).Normalized())},1.)")})")},.T.)")).ToArray();
        var made = new List<int>();
        foreach (var face in faces)
        {
            // The corners the face passes, in order, for its plane: Newell's sum gives the normal of any flat outline.
            var passed = face.Select(k => corners[k >= 0 ? edges[k].From : edges[-k - 1].To]).ToList();
            var normal = Vec3d.Zero;
            for (int i = 0; i < passed.Count; i++) normal += Vec3d.Cross(passed[i], passed[(i + 1) % passed.Count]);
            var oriented = face.Select(k => New($"ORIENTED_EDGE('',*,*,#{edge[k >= 0 ? k : -k - 1]},{(k >= 0 ? ".T." : ".F.")})")).ToList();
            int bound = New($"FACE_OUTER_BOUND('',#{New($"EDGE_LOOP('',({string.Join(",", oriented.Select(o => "#" + o))}))")},.T.)");
            int plane = New($"PLANE('',#{New($"AXIS2_PLACEMENT_3D('',#{Pt(passed[0])},#{Dir(normal.Normalized())},#{Dir((passed[1] - passed[0]).Normalized())})")})");
            made.Add(New($"ADVANCED_FACE('',(#{bound}),#{plane},.T.)"));
        }
        New($"MANIFOLD_SOLID_BREP('body',#{New($"CLOSED_SHELL('',({string.Join(",", made.Select(f => "#" + f))}))")})");
        step.Add("ENDSEC;"); step.Add("END-ISO-10303-21;");
        return string.Join("\n", step) + "\n";
    }

    /// <summary>
    /// A corner that lies on an edge the file does not divide there. A block 10 × 10 × 10 whose front is two
    /// faces: on the left half a slope that starts at the top front edge and comes forward 2 at the bottom, on the
    /// right half the upright front, with a triangle between them at x = 5. Its volume is the block's 1000 and a
    /// wedge 5 long of cross-section ½·2·10: 1050. The top face's front edge runs from corner to corner past the
    /// place (5, 0, 10) where the slope, the upright and the triangle meet.
    /// Written properly, that edge is two edges with the corner between them. Written as one program writes it,
    /// the top face has the edge whole, and the slope's boundary runs along the whole of it too, then back along
    /// a second edge in the same place as far as the corner: an edge out and an edge back, which the upright
    /// face shares. The reader divides the whole edge at the corner, takes the run out and back off the slope's
    /// boundary and makes one edge of the two. Both ways the same solid comes of it.
    /// A corner of one closed skin on an edge of another is something else: bodies that lean on each other,
    /// written as one solid. Each is read as a body of its own, a skin inside another as its hollow.
    /// </summary>
    [Test]
    public static void AnEdgeIsDividedAtACornerThatLiesOnIt()
    {
        // Corners: the top (0 to 4, with 1 the one in the middle of the front edge), then the bottom.
        var corners = new[]
        {
            new Vec3d(0, 0, 10), new Vec3d(5, 0, 10), new Vec3d(10, 0, 10), new Vec3d(10, 10, 10), new Vec3d(0, 10, 10),
            new Vec3d(0, -2, 0), new Vec3d(5, -2, 0), new Vec3d(5, 0, 0), new Vec3d(10, 0, 0), new Vec3d(10, 10, 0), new Vec3d(0, 10, 0),
        };
        // Edges 0 and 1: the two halves of the top front edge. Edge 19 (in the second file): the whole of it.
        var edges = new List<(int, int)>
        {
            (0, 1), (1, 2), (2, 3), (3, 4), (4, 0),                 // 0-4: round the top
            (5, 6), (6, 7), (7, 8), (8, 9), (9, 10), (10, 5),       // 5-10: round the bottom
            (0, 5), (1, 6), (1, 7), (2, 8), (3, 9), (4, 10),        // 11-16: down from the top
            (6, 1),                                                 // 17: not used (keeps the numbers below plain)
            (2, 1),                                                 // 18: the right half of the front edge again, backwards
            (0, 2),                                                 // 19: the front edge whole
        };
        int B(int k) => -k - 1;
        var proper = new[]
        {
            new[] { 0, 1, 2, 3, 4 },                    // top
            new[] { 11, 5, B(12), B(0) },               // slope: 0 → 5 → 6 → 1 → 0
            new[] { 13, 7, B(14), B(1) },               // upright: 1 → 7 → 8 → 2 → 1
            new[] { 12, 6, B(13) },                     // triangle: 1 → 6 → 7 → 1
            new[] { B(10), B(9), B(8), B(7), B(6), B(5) },      // bottom: 5 → 10 → 9 → 8 → 7 → 6 → 5
            new[] { B(4), 16, 10, B(11) },              // left: 0 → 4 → 10 → 5 → 0
            new[] { B(3), 15, 9, B(16) },               // back: 4 → 3 → 9 → 10 → 4
            new[] { 14, 8, B(15), B(2) },               // right: 2 → 8 → 9 → 3 → 2
        };
        var first = ReadText(Polyhedron(corners, edges.ToArray(), proper));
        Assert.True(first.Exact == 1 && first.MeshOnly == 0, "written properly: " + Warnings(first));
        Assert.RelNear(1050, first.Volume, 1e-12, "written properly: the block and its wedge");
        Assert.Equal(8, first.Faces, "written properly: faces");

        var careless = proper.Select(f => f.ToArray()).ToArray();
        careless[0] = new[] { 19, 2, 3, 4 };                    // the top has the front edge whole
        careless[1] = new[] { 11, 5, B(12), B(18), B(19) };     // the slope: … → 1, out to 2 along the second edge, back along the whole one to 0
        careless[2] = new[] { 13, 7, B(14), 18 };               // the upright shares the second edge
        var got = ReadText(Polyhedron(corners, edges.ToArray(), careless));
        Assert.True(got.Exact == 1 && got.MeshOnly == 0, "with the edge whole: " + Warnings(got));
        Assert.True(got.Doc.Warnings.Any(w => w.Contains("1 edges divided at a corner that lies on them") && w.Contains("1 boundaries shortened by a run out and back")), "the repairs are said: " + Warnings(got));
        var shape = (BrepShape)got.Bodies[0].Shape!;
        K.Check(shape, "the block with its front edge divided");
        Assert.RelNear(1050, got.Volume, 1e-12, "with the edge whole: the same volume");
        Assert.RelNear(first.Area, got.Area, 1e-12, "with the edge whole: the same area");
        Assert.Equal(8, got.Faces, "with the edge whole: faces");
        Assert.Equal(17, ((BrepShape)first.Bodies[0].Shape!).Edges().Count, "written properly: seventeen edges, the front one in two");
        Assert.Equal(17, shape.Edges().Count, "with the edge whole: the same seventeen");
        if (Reference() is { } occ)
            using (occ)
            {
                var theirs = occ.Deserialize(K.Brep.ToOpenCascade(shape));
                Assert.True(occ.IsValid(theirs, out var problem), "handed to OpenCascade: " + problem);
                Assert.RelNear(1050, occ.MassProperties(theirs).Volume, 1e-9, "as OpenCascade measures it");
            }

        // Two blocks that lean on each other, written as one solid: a corner of the second, (10, 0, 5), lies on an
        // upright edge of the first. That is not an edge to divide: it is two bodies, and each is read as one.
        var leaning = ReadText(Polyhedron(Blocks((new Vec3d(0, 0, 0), new Vec3d(10, 10, 10)), (new Vec3d(10, 0, 0), new Vec3d(20, 10, 5)))));
        Assert.True(leaning.Exact == 2 && leaning.MeshOnly == 0, "two blocks as one solid: two bodies. " + Warnings(leaning));
        Assert.True(leaning.Doc.Warnings.Any(w => w.Contains("2 bodies written as one solid read as bodies of their own")), "and it is said: " + Warnings(leaning));
        Assert.Equal(2, leaning.Bodies.Count, "two blocks as one solid: bodies in the document");
        foreach (var (body, volume) in leaning.Bodies.Zip(new[] { 1000.0, 500.0 }))
        {
            K.Check((BrepShape)body.Shape!, "a block of the two");
            Assert.RelNear(volume, K.Brep.MassProperties(body.Shape!).Volume, 1e-12, "a block of the two: volume");
            Assert.Equal(6, ((BrepShape)body.Shape!).Solids[0].Faces.Count, "a block of the two: faces");
        }
        Assert.True(leaning.Bodies[0].Name != leaning.Bodies[1].Name, "each has a name of its own");

        // The same two with a hollow inside the first, and something loose inside the hollow: a skin inside another
        // is its hollow, and a skin inside the hollow is a body again. Three bodies, the first 1000 less 8.
        var nested = ReadText(Polyhedron(Blocks((new Vec3d(0, 0, 0), new Vec3d(10, 10, 10)), (new Vec3d(10, 0, 0), new Vec3d(20, 10, 5)), (new Vec3d(2, 2, 2), new Vec3d(4, 4, 4)), (new Vec3d(2.5, 2.5, 2.5), new Vec3d(3.5, 3.5, 3.5)))));
        Assert.True(nested.Exact == 3 && nested.MeshOnly == 0, "with a hollow and a loose piece: three bodies. " + Warnings(nested));
        foreach (var (body, (volume, faces)) in nested.Bodies.Zip(new[] { (992.0, 12), (500.0, 6), (1.0, 6) }))
        {
            K.Check((BrepShape)body.Shape!, "a body of the three");
            Assert.RelNear(volume, K.Brep.MassProperties(body.Shape!).Volume, 1e-12, "a body of the three: volume");
            Assert.Equal(faces, ((BrepShape)body.Shape!).Solids[0].Faces.Count, "a body of the three: faces");
            Assert.RelNear(volume, body.Mesh.Volume(), 1e-9, "a body of the three: its mesh");
        }
        // Without anything touching, too: two blocks apart are two bodies, and skins inside one another that all
        // face outward (a hollow has to face into its body) are sorted out the same way.
        var apart = ReadText(Polyhedron(Blocks((new Vec3d(0, 0, 0), new Vec3d(10, 10, 10)), (new Vec3d(15, 0, 0), new Vec3d(20, 10, 5)))));
        Assert.True(apart.Exact == 2 && apart.MeshOnly == 0, "two blocks apart as one solid: two bodies. " + Warnings(apart));
        Assert.RelNear(1000, K.Brep.MassProperties(apart.Bodies[0].Shape!).Volume, 1e-12, "two blocks apart: the first");
        Assert.RelNear(250, K.Brep.MassProperties(apart.Bodies[1].Shape!).Volume, 1e-12, "two blocks apart: the second");
        var inside = ReadText(Polyhedron(Blocks((new Vec3d(0, 0, 0), new Vec3d(10, 10, 10)), (new Vec3d(2, 2, 2), new Vec3d(4, 4, 4)), (new Vec3d(2.5, 2.5, 2.5), new Vec3d(3.5, 3.5, 3.5)))));
        Assert.True(inside.Exact == 2 && inside.MeshOnly == 0, "three skins one inside the next: two bodies. " + Warnings(inside));
        Assert.RelNear(992, K.Brep.MassProperties(inside.Bodies[0].Shape!).Volume, 1e-12, "one inside the next: the block less its hollow");
        Assert.RelNear(1, K.Brep.MassProperties(inside.Bodies[1].Shape!).Volume, 1e-12, "one inside the next: the piece loose in the hollow");
        K.Check((BrepShape)inside.Bodies[0].Shape!, "the block with its hollow");

        if (Reference() is { } check)
            using (check)
            {
                var theirs = check.Deserialize(K.Brep.ToOpenCascade(nested.Bodies[0].Shape!));
                Assert.True(check.IsValid(theirs, out var problem), "the hollow block handed to OpenCascade: " + problem);
                Assert.RelNear(992, check.MassProperties(theirs).Volume, 1e-9, "the hollow block as OpenCascade measures it");
            }
    }

    /// <summary>Blocks with their sides along the axes as one list of corners, edges and faces: every block a closed skin of its own.</summary>
    private static (Vec3d[] Corners, (int From, int To)[] Edges, int[][] Faces) Blocks(params (Vec3d Low, Vec3d High)[] blocks)
    {
        int B(int k) => -k - 1;
        var corners = new List<Vec3d>(); var edges = new List<(int, int)>(); var faces = new List<int[]>();
        foreach (var (low, high) in blocks)
        {
            int v = corners.Count, e = edges.Count;
            foreach (double z in new[] { low.Z, high.Z }) { corners.Add(new Vec3d(low.X, low.Y, z)); corners.Add(new Vec3d(high.X, low.Y, z)); corners.Add(new Vec3d(high.X, high.Y, z)); corners.Add(new Vec3d(low.X, high.Y, z)); }
            for (int k = 0; k < 4; k++) edges.Add((v + k, v + (k + 1) % 4));             // e+0..3: round the bottom
            for (int k = 0; k < 4; k++) edges.Add((v + 4 + k, v + 4 + (k + 1) % 4));     // e+4..7: round the top
            for (int k = 0; k < 4; k++) edges.Add((v + k, v + 4 + k));                   // e+8..11: up
            faces.Add(new[] { e + 4, e + 5, e + 6, e + 7 });
            faces.Add(new[] { B(e + 3), B(e + 2), B(e + 1), B(e) });
            for (int k = 0; k < 4; k++) faces.Add(new[] { e + k, e + 8 + (k + 1) % 4, B(e + 4 + k), B(e + 8 + k) });
        }
        return (corners.ToArray(), edges.ToArray(), faces.ToArray());
    }

    private static string Polyhedron((Vec3d[] Corners, (int From, int To)[] Edges, int[][] Faces) parts) => Polyhedron(parts.Corners, parts.Edges, parts.Faces);

    /// <summary>
    /// A STEP file of one solid with round faces, written out in full: corners, arcs of circles between them, and
    /// faces on balls and planes. Each face is its surface, whether the outside is on the surface's own side, and
    /// the edges round it (edge number and whether the loop runs along it forwards).
    /// </summary>
    private sealed class RoundFile
    {
        private readonly List<string> _step = new() { "ISO-10303-21;", "HEADER;", "FILE_DESCRIPTION((''),'2;1');", "FILE_NAME('t.step','',(''),(''),'','','');", "FILE_SCHEMA(('AUTOMOTIVE_DESIGN'));", "ENDSEC;", "DATA;" };
        private readonly List<int> _faces = new();
        private int _id;
        private int New(string entity) { _id++; _step.Add("#" + _id.ToString(CultureInfo.InvariantCulture) + " = " + entity + ";"); return _id; }
        private static string Num(double x) => x.ToString("0.0###############", CultureInfo.InvariantCulture);
        private int Pt(Vec3d p) => New($"CARTESIAN_POINT('',({Num(p.X)},{Num(p.Y)},{Num(p.Z)}))");
        private int Dir(Vec3d d) => New($"DIRECTION('',({Num(d.X)},{Num(d.Y)},{Num(d.Z)}))");
        private int Frame(Vec3d at, Vec3d axis, Vec3d first) => New($"AXIS2_PLACEMENT_3D('',#{Pt(at)},#{Dir(axis)},#{Dir(first)})");
        public int Corner(Vec3d p) => New($"VERTEX_POINT('',#{Pt(p)})");
        /// <summary>An arc from one corner to another round a circle, the way the circle runs (counter-clockwise seen from the tip of its axis).</summary>
        public int Arc(int from, int to, Vec3d centre, Vec3d axis, Vec3d first, double radius) => New($"EDGE_CURVE('',#{from},#{to},#{New($"CIRCLE('',#{Frame(centre, axis, first)},{Num(radius)})")},.T.)");
        /// <summary>A straight edge from one corner to another.</summary>
        public int Line(int from, int to, Vec3d start, Vec3d end) => New($"EDGE_CURVE('',#{from},#{to},#{New($"LINE('',#{Pt(start)},#{New($"VECTOR('',#{Dir((end - start).Normalized())},1.)")})")},.T.)");
        /// <summary>A spline patch with weights, one piece each way, its control points given as rows along u.</summary>
        public int Patch(int degree, Vec3d[,] poles, double[,] weights)
        {
            int nu = poles.GetLength(0), nv = poles.GetLength(1);
            var points = new int[nu, nv];
            for (int i = 0; i < nu; i++) for (int j = 0; j < nv; j++) points[i, j] = Pt(poles[i, j]);
            string Rows(Func<int, int, string> item) => "(" + string.Join(",", Enumerable.Range(0, nu).Select(i => "(" + string.Join(",", Enumerable.Range(0, nv).Select(j => item(i, j))) + ")")) + ")";
            string ends = $"({degree + 1},{degree + 1})";
            return New($"(BOUNDED_SURFACE() B_SPLINE_SURFACE({degree},{degree},{Rows((i, j) => "#" + points[i, j])},.UNSPECIFIED.,.F.,.F.,.F.) B_SPLINE_SURFACE_WITH_KNOTS({ends},{ends},(0.,1.),(0.,1.),.UNSPECIFIED.) GEOMETRIC_REPRESENTATION_ITEM() RATIONAL_B_SPLINE_SURFACE({Rows((i, j) => Num(weights[i, j]))}) REPRESENTATION_ITEM('') SURFACE())");
        }
        public int Cylinder(Vec3d centre, Vec3d axis, Vec3d first, double radius) => New($"CYLINDRICAL_SURFACE('',#{Frame(centre, axis, first)},{Num(radius)})");
        public int Ball(Vec3d centre, Vec3d axis, Vec3d first, double radius) => New($"SPHERICAL_SURFACE('',#{Frame(centre, axis, first)},{Num(radius)})");
        public int Plane(Vec3d at, Vec3d normal, Vec3d first) => New($"PLANE('',#{Frame(at, normal, first)})");
        public void Face(int surface, bool outsideOnItsSide, params (int Edge, bool Forwards)[] round) => Face(surface, outsideOnItsSide, new[] { round });
        /// <summary>A face with holes: its outline first, then the boundary of each hole.</summary>
        public void Face(int surface, bool outsideOnItsSide, (int Edge, bool Forwards)[][] loops)
        {
            var bounds = new List<int>();
            foreach (var round in loops)
            {
                var oriented = round.Select(r => New($"ORIENTED_EDGE('',*,*,#{r.Edge},{(r.Forwards ? ".T." : ".F.")})")).ToList();
                bounds.Add(New($"{(bounds.Count == 0 ? "FACE_OUTER_BOUND" : "FACE_BOUND")}('',#{New($"EDGE_LOOP('',({string.Join(",", oriented.Select(o => "#" + o))}))")},.T.)"));
            }
            _faces.Add(New($"ADVANCED_FACE('',({string.Join(",", bounds.Select(x => "#" + x))}),#{surface},{(outsideOnItsSide ? ".T." : ".F.")})"));
        }
        public string Text()
        {
            var all = new List<string>(_step);
            int id = _id;
            all.Add($"#{id + 1} = CLOSED_SHELL('',({string.Join(",", _faces.Select(f => "#" + f))}));");
            all.Add($"#{id + 2} = MANIFOLD_SOLID_BREP('body',#{id + 1});");
            all.Add("ENDSEC;"); all.Add("END-ISO-10303-21;");
            return string.Join("\n", all) + "\n";
        }
    }

    /// <summary>
    /// Half a ball lying on its side: the ball's axis (the line through its two poles) lies in the flat face, so
    /// the rim of the flat face passes over both poles. The file gives the rim as one circle, or as two half
    /// circles, with no corner at either pole. In the ball's own longitude and latitude such an edge runs up one
    /// line of longitude to the pole and down another half a turn away, which no one trace follows: read as it
    /// stands, the round face came out as the whole ball with a sliver of a hole, and the solid was refused
    /// ("its faces do not agree about which side is outside"). The reader divides the edge at the pole.
    /// </summary>
    /// <remarks>
    /// Which half of the ball the round face is, only the way the file runs its boundary says: the same rim
    /// bounds the other half as well. Both are asked for here, and each has to come out on its own side.
    /// </remarks>
    [Test]
    public static void ARimOverABallsPoleIsDividedThere()
    {
        const double r = 5, volume = 2.0 / 3 * Math.PI * r * r * r, area = 3 * Math.PI * r * r;
        Vec3d o = Vec3d.Zero, x = new(1, 0, 0), y = new(0, 1, 0), z = new(0, 0, 1);

        // side +1: the half where y is positive; −1: the other. The rim circle runs round the +y axis, from +x
        // towards −z; seen from outside, the +y half lies on its left.
        string Half(int side)
        {
            var file = new RoundFile();
            int corner = file.Corner(x * r);
            int rim = file.Arc(corner, corner, o, y, x, r);
            file.Face(file.Ball(o, z, x, r), true, (rim, side > 0));
            file.Face(file.Plane(o, y * -side, x), true, (rim, side < 0));
            return file.Text();
        }
        foreach (int side in new[] { 1, -1 })
        {
            string what = side > 0 ? "the half at +y" : "the half at -y";
            var got = ReadText(Half(side));
            Assert.True(got.Exact == 1 && got.MeshOnly == 0, what + ": " + Warnings(got));
            Assert.True(got.Doc.Warnings.Any(w => w.Contains("edges divided at a corner that lies on them")), what + ": the repair is said: " + Warnings(got));
            var shape = (BrepShape)got.Bodies[0].Shape!;
            K.Check(shape, what);
            Assert.RelNear(volume, got.Volume, 1e-9, what + ": half the ball's volume");
            Assert.RelNear(area, got.Area, 1e-9, what + ": half the ball's skin and the flat face");
            Assert.Equal(2, got.Faces, what + ": faces");
            var box = got.Bodies[0].Mesh.Bounds();
            Assert.Near(side > 0 ? 0 : -r, box.Min.Y, 1e-6, what + ": where it starts");
            Assert.Near(side > 0 ? r : 0, box.Max.Y, 1e-6, what + ": where it ends");
            if (Reference() is { } occ)
                using (occ)
                {
                    var theirs = occ.Deserialize(K.Brep.ToOpenCascade(shape));
                    Assert.True(occ.IsValid(theirs, out var problem), what + ", handed to OpenCascade: " + problem);
                    Assert.RelNear(volume, occ.MassProperties(theirs).Volume, 1e-7, what + ", as OpenCascade measures it");
                }
        }

        // As one program writes a dome: the round face in two quarters of the ball, each bounded by half the rim
        // (which passes over one pole) and two quarter circles up to the top of the dome.
        var dome = new RoundFile();
        int right = dome.Corner(x * r), left = dome.Corner(x * -r), top = dome.Corner(y * r);
        int back = dome.Arc(right, left, o, y, x, r);               // the rim's half through −z
        int front = dome.Arc(left, right, o, y, x, r);              // its half through +z
        int up = dome.Arc(right, top, o, z, x, r), down = dome.Arc(top, left, o, z, x, r);
        int ball = dome.Ball(o, z, x, r);
        dome.Face(ball, true, (back, true), (down, false), (up, false));
        dome.Face(dome.Ball(o, z, x, r), true, (front, true), (up, true), (down, true));
        dome.Face(dome.Plane(o, y * -1, x), true, (front, false), (back, false));
        var quarters = ReadText(dome.Text());
        Assert.True(quarters.Exact == 1 && quarters.MeshOnly == 0, "the dome in quarters: " + Warnings(quarters));
        K.Check((BrepShape)quarters.Bodies[0].Shape!, "the dome in quarters");
        Assert.RelNear(volume, quarters.Volume, 1e-9, "the dome in quarters: volume");
        Assert.RelNear(area, quarters.Area, 1e-9, "the dome in quarters: area");
        Assert.Equal(3, quarters.Faces, "the dome in quarters: faces");
        Assert.Near(0, quarters.Bodies[0].Mesh.Bounds().Min.Y, 1e-6, "the dome in quarters: it stands on its flat face");
    }

    /// <summary>
    /// An edge the file draws roughly, between corners that are right. A cone that widens at sixty degrees from
    /// its axis (a 120° countersink's) with a flat cut into its side, parallel to the axis: the flat meets the cone
    /// in two arcs of a hyperbola. The file gives each as the straight line between its corners instead, a tenth
    /// of a millimetre off the cone half way along: twice what is kept as a loose edge, so it is drawn again where
    /// the faces meet, which is looked for as far from the file's edge as the edge is from its faces.
    /// </summary>
    /// <remarks>
    /// Two things kept this solid out before. The line of meeting was only looked for a ten-thousandth of the
    /// solid's size from the file's edge. And on a cone this steep the search for a point on both faces went
    /// wrong by itself: a cone says where a point is by the place at the point's own height, the way there leans
    /// sixty degrees from the cone's normal, and at just that angle the step was taken for one at a tip with no
    /// normal to go by, straight across to the cone, which with a flat face square to that is no step at all.
    /// </remarks>
    [Test]
    public static void ARoughEdgeBetweenSoundCornersIsDrawnWhereItsFacesMeet()
    {
        var b = K.Brep;
        // Radius 6 at the bottom, narrowing by √3 for each unit of height: sixty degrees from the axis.
        var cone = b.Cone(Frame3d.XY, 6, 6 - 2 * Math.Sqrt(3), 2);
        var cut = b.Split(cone, new Plane3d(new Vec3d(2, 0, 0), Vec3d.UnitX)).Negative!;
        K.Check(cut, "the cone with a flat");
        string text = Written("cone", cut);
        var (lines, at, type, args, last) = Parsed(text);
        var added = new List<string>();
        long New(string entity) { added.Add($"#{++last} = {entity};"); return last; }
        static Vec3d Triple(string a)
        {
            var n = Regex.Match(a, @"\(([^()]*)\)").Groups[1].Value.Split(',').Select(x => double.Parse(x, CultureInfo.InvariantCulture)).ToArray();
            return new Vec3d(n[0], n[1], n[2]);
        }
        static string Point(Vec3d q) => FormattableString.Invariant($"CARTESIAN_POINT('',({q.X:0.0###############},{q.Y:0.0###############},{q.Z:0.0###############}))");
        static string Direction(Vec3d q) => FormattableString.Invariant($"DIRECTION('',({q.X:0.0###############},{q.Y:0.0###############},{q.Z:0.0###############}))");
        int straightened = 0;
        double widest = 0;
        foreach (long edge in type.Where(t => t.Value == "EDGE_CURVE").Select(t => t.Key).ToList())
        {
            // EDGE_CURVE('', #start, #end, #curve, same sense). The two that run up the flat's sides: not lines,
            // not circles, from the bottom of the cone to its top.
            var refs = Refs(args[edge]);
            if (type.GetValueOrDefault(refs[2]) is "LINE" or "CIRCLE") continue;
            Vec3d a = Triple(args[Refs(args[refs[0]])[0]]), c = Triple(args[Refs(args[refs[1]])[0]]);
            if (Math.Abs(a.Z - c.Z) < 1) continue;
            long line = New($"LINE('',#{New(Point(a))},#{New($"VECTOR('',#{New(Direction((c - a).Normalized()))},1.)")})");
            lines[at[edge]] = $"#{edge} = EDGE_CURVE('',#{refs[0]},#{refs[1]},#{line},.T.);";
            straightened++;
            // How far the middle of the straight run is from the cone: from its axis less the cone's radius at that height, seen square to the cone.
            var mid = (a + c) * 0.5;
            widest = Math.Max(widest, Math.Abs(Math.Sqrt(mid.X * mid.X + mid.Y * mid.Y) - (6 - Math.Sqrt(3) * mid.Z)) * 0.5);
        }
        Assert.Equal(2, straightened, "the two arcs of the hyperbola made straight");
        Assert.True(widest > 0.06 && widest < 0.2, $"a rough edge: {widest:G3} mm off the cone, more than is kept and not absurd");
        var got = ReadText(Joined(lines, added));
        Assert.True(got.Exact == 1 && got.MeshOnly == 0, "built: " + Warnings(got));
        Assert.True(got.Doc.Warnings.Any(w => w.Contains("2 edges further from their faces than is kept drawn where the faces meet")), "and said: " + Warnings(got));
        var shape = (BrepShape)got.Bodies[0].Shape!;
        K.Check(shape, "the cone with its edges drawn again");
        var mine = b.MassProperties(cut);
        Assert.RelNear(mine.Volume, got.Volume, 1e-7, "the same volume as with its true edges");
        Assert.RelNear(mine.SurfaceArea, got.Area, 1e-7, "the same area");
        Assert.Equal(0, got.LooseEdges, "no edge left beside its faces");
        if (Reference() is { } occ)
            using (occ)
            {
                var theirs = occ.Deserialize(K.Brep.ToOpenCascade(shape));
                Assert.True(occ.IsValid(theirs, out var problem), "handed to OpenCascade: " + problem);
                Assert.RelNear(mine.Volume, occ.MassProperties(theirs).Volume, 1e-6, "as OpenCascade measures it");
            }
    }

    /// <summary>
    /// A bore that touches the outside of its part along a line: a round post of radius 10, 5 high, with a hole of
    /// radius 4 whose axis is 6 from the post's, so that the wall between them thins to nothing along the line
    /// at x = 10 (what is left is π·(10² − 4²)·5). The file gives that line once: it is the seam of the post's
    /// side and the seam of the bore, four faces' worth of edge. This kernel wants two faces at every edge, so
    /// the line is given to each pair of faces with material between them: the post's side and the bore on one
    /// side of the line, and the two again on the other, each pair with an edge of its own in the same place.
    /// (Declined before, "more than two of its faces meet in one edge": a nozzle in the survey of STEP files.)
    /// </summary>
    [Test]
    public static void ABoreThatTouchesTheOutsideAlongALineIsRead()
    {
        const double big = 10, small = 4, high = 5;
        Vec3d o = Vec3d.Zero, x = new(1, 0, 0), z = new(0, 0, 1), axis = new(big - small, 0, 0), up = z * high;
        var file = new RoundFile();
        int low = file.Corner(x * big), top = file.Corner(x * big + up);
        int line = file.Line(low, top, x * big, x * big + up);
        // (Each circle runs counter-clockwise seen from above, from the line round to the line.)
        int postLow = file.Arc(low, low, o, z, x, big), postTop = file.Arc(top, top, up, z, x, big);
        int boreLow = file.Arc(low, low, axis, z, x, small), boreTop = file.Arc(top, top, axis + up, z, x, small);
        file.Face(file.Cylinder(o, z, x, big), true, (postLow, true), (line, true), (postTop, false), (line, false));
        file.Face(file.Cylinder(axis, z, x, small), false, (boreLow, false), (line, true), (boreTop, true), (line, false));
        file.Face(file.Plane(o, -z, x), true, new[] { new[] { (postLow, false) }, new[] { (boreLow, true) } });
        file.Face(file.Plane(up, z, x), true, new[] { new[] { (postTop, true) }, new[] { (boreTop, false) } });
        var got = ReadText(file.Text());
        Assert.True(got.Exact == 1 && got.MeshOnly == 0, "built: " + Warnings(got));
        Assert.True(got.Doc.Warnings.Any(w => w.Contains("1 edges that more than two faces meet in given to each pair of faces")), "and it is said: " + Warnings(got));
        var shape = (BrepShape)got.Bodies[0].Shape!;
        K.Check(shape, "the post with its bore");
        double volume = Math.PI * (big * big - small * small) * high;
        Assert.RelNear(volume, got.Volume, 1e-10, "volume");
        Assert.RelNear(2 * Math.PI * (big * big - small * small) + 2 * Math.PI * (big + small) * high, got.Area, 1e-10, "area");
        Assert.RelNear(volume, got.Bodies[0].Mesh.Volume(), 1e-2, "its mesh");
        Assert.Equal(4, shape.Solids[0].Faces.Count, "faces");
        var lines = shape.Edges().Where(e => e.Curve is Line3).ToList();
        Assert.Equal(2, lines.Count, "the line of touching, once for each side of it");
        Assert.True(Vec3d.Distance(lines[0].At(lines[0].T0), lines[1].At(lines[1].T0)) < 1e-12 && !ReferenceEquals(lines[0], lines[1]), "two edges in one place");
        if (Reference() is { } occ)
            using (occ)
            {
                var theirs = occ.Deserialize(K.Brep.ToOpenCascade(shape));
                Assert.True(occ.IsValid(theirs, out var problem), "handed to OpenCascade: " + problem);
                Assert.RelNear(volume, occ.MassProperties(theirs).Volume, 1e-6, "as OpenCascade measures it");
            }

        // Three faces at an edge are no solid's skin: a block with a wall standing in it. Declined, and said.
        var walled = Blocks((new Vec3d(0, 0, 0), new Vec3d(10, 10, 10)));
        var wall = walled.Faces.Append(new[] { 0, 9, -5, -9 }).ToArray();       // the front face again, as a second face on the same four edges
        var odd = ReadText(Polyhedron(walled.Corners, walled.Edges, wall));
        Assert.True(odd.Exact == 0 && odd.MeshOnly == 1 && odd.Doc.Warnings.Any(w => w.Contains("more than two of its faces meet in one edge")), "a face too many: declined. " + Warnings(odd));
    }

    /// <summary>
    /// An eighth of a ball of radius 5 (the part where x, y and z are all positive: π·5³/6 in volume, three quarter
    /// discs and an eighth of the ball's skin, 5π·5²/4, in area), its round face written the way many programs write
    /// one: as a three-sided spline patch with weights, one side shrunk to a point (here the corner on +X), and the
    /// two sides that leave that point at a right angle to each other. The edges are the file's quarter circles and
    /// lie on the patch exactly.
    /// </summary>
    /// <remarks>
    /// Asked where on the patch a point of one of those two sides is, a little way from the tip, the search came to
    /// rest at the tip itself: every u is the tip there, so nothing changes along the tip's end of the patch, and
    /// going in from the tip along the other side (the line the search happened to be on) the distance only
    /// grows. The edge was then taken to lie half a millimetre off its face, drawn again where the faces were
    /// thought to meet, and the solid given up (two solids of a valve in the survey of STEP files). Followed past
    /// its tip, such a patch also comes back over itself, and a corner was found a second time outside the range.
    /// </remarks>
    [Test]
    public static void APointBesideTheTipOfAThreeSidedPatchIsFoundOnThePatch()
    {
        const double r = 5;
        double h = Math.Sqrt(0.5);
        Vec3d o = Vec3d.Zero, x = new(1, 0, 0), y = new(0, 1, 0), z = new(0, 0, 1);
        // The quarter circle from the tip on +X out to the rim in the plane x = 0, as (distance from the X axis,
        // x, weight); turned a quarter of the way round X, from +Y to +Z, for the rows along u.
        var arc = new (double Out, double X, double W)[] { (0, r, 1), (r, r, h), (r, 0, 1) };
        var round = new (double Y, double Z, double W)[] { (1, 0, 1), (1, 1, h), (0, 1, 1) };
        var poles = new Vec3d[3, 3]; var weights = new double[3, 3];
        for (int i = 0; i < 3; i++)
            for (int j = 0; j < 3; j++) { poles[i, j] = new Vec3d(arc[j].X, arc[j].Out * round[i].Y, arc[j].Out * round[i].Z); weights[i, j] = arc[j].W * round[i].W; }

        // The patch itself, asked about points of its two sides from the tip, blind and from the wrong side.
        var knots = new double[] { 0, 0, 0, 1, 1, 1 };
        var patch = new BSplineSurface(2, 2, knots, knots, poles, weights);
        Assert.Near(0, Vec3d.Distance(patch.At(0.3, 0), x * r), 1e-12, "the patch's tip, whatever u");
        foreach (double angle in new[] { 0.01, 0.05, 0.2, 0.6 })
            foreach (var side in new[] { y, z })
            {
                var p = (x * Math.Cos(angle) + side * Math.Sin(angle)) * r;
                foreach (var from in new[] { new Vec2d(double.NaN, double.NaN), new Vec2d(side == y ? 1 : 0, 0.02), new Vec2d(0.5, 0) })
                {
                    var uv = patch.Inverse(p, from);
                    Assert.Near(0, Vec3d.Distance(patch.At(uv.X, uv.Y), p), 1e-9, $"a point {angle} round from the tip towards {side}, asked from ({from.X}, {from.Y})");
                    Assert.True(uv.Y >= 0 && uv.Y <= 1 && uv.X >= -1e-9 && uv.X <= 1 + 1e-9, $"and found within the patch: ({uv.X}, {uv.Y})");
                }
            }
        // A point of the ball just past the tip is not on the patch: the tip is the nearest the patch comes to it.
        var past = patch.Inverse(new Vec3d(r * Math.Cos(0.05), -r * Math.Sin(0.05), 0), new Vec2d(0, 0.1));
        Assert.True(past.Y >= 0, $"not followed past its tip: v = {past.Y}");

        string Eighth(bool asPatch)
        {
            var file = new RoundFile();
            int cO = file.Corner(o), cX = file.Corner(x * r), cY = file.Corner(y * r), cZ = file.Corner(z * r);
            int xy = file.Arc(cX, cY, o, z, x, r), yz = file.Arc(cY, cZ, o, x, y, r), zx = file.Arc(cZ, cX, o, y, z, r);
            int ox = file.Line(cO, cX, o, x * r), oy = file.Line(cO, cY, o, y * r), oz = file.Line(cO, cZ, o, z * r);
            // (The patch's own normal looks into the ball: u turns from +Y to +Z, v runs out from the tip.)
            if (asPatch) file.Face(file.Patch(2, poles, weights), false, (xy, true), (yz, true), (zx, true));
            else file.Face(file.Ball(o, z, x, r), true, (xy, true), (yz, true), (zx, true));
            file.Face(file.Plane(o, -z, x), true, (oy, true), (xy, false), (ox, false));
            file.Face(file.Plane(o, -x, y), true, (oz, true), (yz, false), (oy, false));
            file.Face(file.Plane(o, -y, z), true, (ox, true), (zx, false), (oz, false));
            return file.Text();
        }
        foreach (bool asPatch in new[] { false, true })
        {
            string what = asPatch ? "the eighth with a patch for its round face" : "the eighth of a ball";
            var got = ReadText(Eighth(asPatch));
            Assert.True(got.Exact == 1 && got.MeshOnly == 0, what + ": built. " + Warnings(got));
            Assert.True(!got.Doc.Warnings.Any(w => w.Contains("drawn again") || w.Contains("kept where the file has")), what + ": its edges are taken as they are. " + Warnings(got));
            var shape = (BrepShape)got.Bodies[0].Shape!;
            K.Check(shape, what);
            Assert.RelNear(Math.PI * r * r * r / 6, got.Volume, 1e-10, what + ": volume");
            Assert.RelNear(1.25 * Math.PI * r * r, got.Area, 1e-10, what + ": area");
            if (Reference() is { } occ)
                using (occ)
                {
                    var theirs = occ.Deserialize(K.Brep.ToOpenCascade(shape));
                    Assert.True(occ.IsValid(theirs, out var problem), what + ", handed to OpenCascade: " + problem);
                    Assert.RelNear(Math.PI * r * r * r / 6, occ.MassProperties(theirs).Volume, 1e-6, what + ", as OpenCascade measures it");
                }
        }
    }

    /// <summary>
    /// A three-sided patch: a spline surface with one side shrunk to a point, and that side at an end of u. A
    /// corner cut off a block (a four-cornered solid, 80 mm³), its slanted face written not as a plane but as a
    /// patch of straight lines whose first row of control points is one point, the corner the boundary passes.
    /// It is read with u and v swapped, so that the point is where this kernel has its poles and the boundary
    /// gets its collapsed edge there. Read as written, the solid measured right here, and OpenCascade, handed it,
    /// found the face's boundary open in (u, v) and the solid invalid.
    /// </summary>
    [Test]
    public static void APatchShrunkToAPointAlongUIsReadWithItsPoleWhereThisKernelHasThem()
    {
        var corners = new[] { new Vec3d(0, 0, 0), new Vec3d(10, 0, 0), new Vec3d(0, 8, 0), new Vec3d(0, 0, 6) };
        var edges = new[] { (0, 1), (0, 2), (0, 3), (1, 2), (2, 3), (3, 1) };
        int B(int k) => -k - 1;
        string text = Polyhedron(corners, edges, new[] { new[] { 1, B(3), B(0) }, new[] { 0, B(5), B(2) }, new[] { 2, B(4), B(1) }, new[] { 3, 4, 5 } });
        var (lines, at, type, _, last) = Parsed(text);
        // The slanted face's plane (the last one written) becomes the patch: rows (X, X) and (Y, Z).
        long plane = type.Where(t => t.Value == "PLANE").Max(t => t.Key);
        static string Point(Vec3d q) => FormattableString.Invariant($"CARTESIAN_POINT('',({q.X:0.0###############},{q.Y:0.0###############},{q.Z:0.0###############}))");
        var added = new List<string>();
        long New(string entity) { added.Add($"#{++last} = {entity};"); return last; }
        long x1 = New(Point(corners[1])), x2 = New(Point(corners[1])), y = New(Point(corners[2])), z = New(Point(corners[3]));
        lines[at[plane]] = $"#{plane} = B_SPLINE_SURFACE_WITH_KNOTS('',1,1,((#{x1},#{x2}),(#{y},#{z})),.UNSPECIFIED.,.F.,.F.,.F.,(2,2),(2,2),(0.,1.),(0.,1.),.UNSPECIFIED.);";
        var got = ReadText(Joined(lines, added));
        Assert.True(got.Exact == 1 && got.MeshOnly == 0, "built: " + Warnings(got));
        var shape = (BrepShape)got.Bodies[0].Shape!;
        K.Check(shape, "the cut-off corner");
        Assert.RelNear(80, got.Volume, 1e-12, "a sixth of 10 × 8 × 6");
        var patch = FreeFormCases.Faces(shape).Single(f => f.Surface is BSplineSurface);
        var surface = (BSplineSurface)patch.Surface;
        Assert.True(Vec3d.Distance(surface.Poles[0, 0], surface.Poles[1, 0]) < 1e-12 && Vec3d.Distance(surface.Poles[0, 1], surface.Poles[1, 1]) > 1,
            "the patch has its point along an end of v now");
        Assert.Equal(1, patch.Loops.Sum(l => l.Coedges.Count(c => c.Edge.IsDegenerate)), "and its boundary a collapsed edge there");
        if (Reference() is { } occ)
            using (occ)
            {
                var theirs = occ.Deserialize(K.Brep.ToOpenCascade(shape));
                Assert.True(occ.IsValid(theirs, out var problem), "handed to OpenCascade: " + problem);
                Assert.RelNear(80, occ.MassProperties(theirs).Volume, 1e-9, "as OpenCascade measures it");
            }
    }

    /// <summary>
    /// A surface model that is solids and sheets together (an electronic module as its maker gives it: hundreds of
    /// parts as closed shells and a label as an open one, all in one surface model). Its closed shells are read as
    /// the solids they are and its open shell is shown as a mesh beside them; before, the one sheet had the whole
    /// model read as a mesh (and by OpenCascade, where that is behind). A closed shell that lies in another is a part
    /// of its own, whether it touches the outer one from inside (a part standing on the floor of its case) or lies free
    /// inside it (the author's ruling, 2026-12-17: until then a free one was read as a hollow, as among the skins of a solid).
    /// </summary>
    [Test]
    public static void ASurfaceModelOfSolidsAndSheetsIsReadAsBoth()
    {
        // A box 10 x 20 x 30 at the origin, written as a solid; then made a surface model of several shells, each a
        // copy of the box's shell with its points scaled and moved, whole or with its first face left out.
        (string Text, int Shells) Model(params (double Scale, Vec3d Move, bool Open)[] others)
        {
            var (lines, at, type, args, last) = Parsed(Written("boxes", K.Brep.Box(Frame3d.XY, 10, 20, 30)));
            long solid = type.First(t => t.Value == "MANIFOLD_SOLID_BREP").Key, shell = type.First(t => t.Value == "CLOSED_SHELL").Key;
            var added = new List<string>();
            var shells = new List<long> { shell };
            for (int k = 0; k < others.Length; k++)
            {
                long by = (k + 1) * last;
                var (scale, move, open) = others[k];
                foreach (long id in at.Keys.OrderBy(x => x).ToList())
                {
                    if (type[id] is not ("CLOSED_SHELL" or "ADVANCED_FACE" or "FACE_BOUND" or "FACE_OUTER_BOUND" or "EDGE_LOOP" or "ORIENTED_EDGE" or "EDGE_CURVE" or "VERTEX_POINT"
                        or "LINE" or "VECTOR" or "DIRECTION" or "PLANE" or "AXIS2_PLACEMENT_3D" or "CARTESIAN_POINT")) continue;
                    string copy = Regex.Replace(args[id], @"#(\d+)", m => "#" + (long.Parse(m.Groups[1].Value) + by));
                    if (type[id] == "CARTESIAN_POINT")
                        copy = Regex.Replace(copy, @"\(([^,()]+),([^,()]+),([^,()]+)\)", m =>
                        {
                            double At(int g, double plus) => double.Parse(m.Groups[g].Value, CultureInfo.InvariantCulture) * scale + plus;
                            return FormattableString.Invariant($"({At(1, move.X):0.0###############},{At(2, move.Y):0.0###############},{At(3, move.Z):0.0###############})");
                        });
                    if (type[id] == "CLOSED_SHELL" && open) copy = $"'',({string.Join(",", Refs(copy).Skip(1).Select(f => "#" + f))})";
                    added.Add($"#{id + by} = {(type[id] == "CLOSED_SHELL" && open ? "OPEN_SHELL" : type[id])}({copy});");
                }
                shells.Add(shell + by);
            }
            lines[at[solid]] = $"#{solid} = SHELL_BASED_SURFACE_MODEL('',({string.Join(",", shells.Select(x => "#" + x))}));";
            return (Joined(lines, added), shells.Count);
        }
        Got Of(string text)
        {
            var file = Temp();
            try { File.WriteAllText(file, text); return Read(file); }
            finally { File.Delete(file); }
        }
        Box3d Shown(ImportedBody b) { var box = Box3d.Empty; foreach (var q in b.Mesh.Positions) box.Add(q); return box; }

        // A box and a sheet (a box 50 further along X with a face left out).
        var one = Model((1, new Vec3d(50, 0, 0), true));
        var got = Of(one.Text);
        Assert.True(got.Exact == 1 && got.MeshOnly == 0, $"a box and a sheet: one solid, none read as a mesh for want of building ({Warnings(got)})");
        Assert.Equal(2, got.Bodies.Count, "the box and the sheet are both shown");
        Assert.RelNear(6000, got.Volume, 1e-12, "the box: 10 x 20 x 30");
        var sheet = got.Bodies.Single(b => b.Shape == null);
        Assert.True(Math.Abs(Shown(sheet).Min.X - 50) < 1e-9 && Math.Abs(Shown(sheet).Max.X - 60) < 1e-9, "the sheet is where the file has it");
        Assert.True(got.Doc.Warnings.Any(w => w.Contains("a surface, not a solid") && w.Contains("shown as a mesh")), "the document says what the sheet is: " + Warnings(got));
        Assert.True(!got.Doc.Warnings.Any(w => w.Contains("is read as a mesh only")), "and calls no solid a mesh: " + Warnings(got));

        // With a small box standing on the big one's floor from inside (it lies in the big box and touches it), and one
        // lying free inside it, with the sheet and without: both are parts of their own, and the big box is whole.
        foreach (bool withSheet in new[] { true, false })
        {
            var parts = new List<(double, Vec3d, bool)> { (0.1, new Vec3d(4, 9, 0), false), (0.1, new Vec3d(5, 5, 5), false) };
            if (withSheet) parts.Add((1, new Vec3d(50, 0, 0), true));
            got = Of(Model(parts.ToArray()).Text);
            string what = withSheet ? "with a sheet" : "without a sheet";
            Assert.True(got.Exact == 3 && got.MeshOnly == 0, $"{what}: three solids ({Warnings(got)})");
            var volumes = got.Bodies.Where(b => b.Shape != null).Select(b => K.Brep.MassProperties(b.Shape!).Volume).OrderBy(v => v).ToList();
            // (The two small boxes: 1 x 2 x 3 each. The big box: 10 x 20 x 30, with nothing taken out.)
            Assert.RelNear(6, volumes[0], 1e-12, $"{what}: the box standing on the floor inside is a part of its own");
            Assert.RelNear(6, volumes[1], 1e-12, $"{what}: the box lying free inside is a part of its own");
            Assert.RelNear(6000, volumes[2], 1e-12, $"{what}: the big box, whole");
            Assert.Equal(withSheet ? 1 : 0, got.Bodies.Count(b => b.Shape == null), $"{what}: the sheets shown");
            Assert.True(got.Doc.Warnings.Any(w => w.Contains("lie in another read as parts of their own")), $"{what}: the document says how the small boxes were read: " + Warnings(got));
            foreach (var b in got.Bodies.Where(b => b.Shape != null)) K.Check(b.Shape!, $"{what}: each body");
        }

        // Three shells one inside the next (a part in a part in a case): three parts, each whole.
        got = Of(Model((0.5, new Vec3d(2.5, 5, 7.5), false), (0.2, new Vec3d(4, 8, 12), false)).Text);
        Assert.True(got.Exact == 3 && got.MeshOnly == 0, $"three shells one inside the next: three solids ({Warnings(got)})");
        var nested = got.Bodies.Where(b => b.Shape != null).Select(b => K.Brep.MassProperties(b.Shape!).Volume).OrderBy(v => v).ToList();
        Assert.RelNear(6000 * 0.008, nested[0], 1e-12, "the innermost: 2 x 4 x 6");
        Assert.RelNear(6000 * 0.125, nested[1], 1e-12, "the middle one: 5 x 10 x 15");
        Assert.RelNear(6000, nested[2], 1e-12, "the outer one, whole");

        // A shell the file calls closed that is not (a face left out, the shell's kind left as it was): no sheet.
        // Something is wrong with the file, and the whole model is a mesh as before.
        got = Of(Model((1, new Vec3d(50, 0, 0), true)).Text.Replace("OPEN_SHELL", "CLOSED_SHELL"));
        Assert.True(got.Exact == 0 && got.MeshOnly == 1, $"a shell called closed that is open: the model is not taken apart ({Warnings(got)})");

        // With OpenCascade behind: the file is the Tarazed kernel's alone, and its solid an Tarazed shape.
        if (!OcctKernel.TryCreate(out var occ, out _)) return;
        using var both = new HybridKernel(occ!);
        var path = Temp();
        try
        {
            File.WriteAllText(path, one.Text);
            var doc = both.ImportStep(path, TessellationOptions.Default);
            var bodies = doc.Walk().SelectMany(n => n.Node.Bodies).ToList();
            Assert.Equal(2, bodies.Count, "with OpenCascade behind: the box and the sheet");
            Assert.True(bodies.Single(b => b.Shape != null).Shape is HybridShape { IsNative: true }, "the box is an Tarazed shape");
            Assert.True(!doc.Warnings.Any(w => w.Contains("OpenCascade")), "and OpenCascade was not asked: " + string.Join("; ", doc.Warnings));
        }
        finally { File.Delete(path); }
    }

    /// <summary>
    /// With OpenCascade behind it (the app's "tarazed" kernel), a file every solid of which the Tarazed kernel can build is
    /// read by the Tarazed kernel and its bodies are Tarazed shapes, ready for its own operations; any other file is read by
    /// OpenCascade as before.
    /// </summary>
    [Test]
    public static void WithOpenCascadeBehindItTheTarazedKernelReadsWhatItCan()
    {
        if (!OcctKernel.TryCreate(out var occ, out _)) { Assert.Skip("OpenCascade is not available"); return; }
        using var both = new HybridKernel(occ!);
        var doc = both.ImportStep(Repo("testdata", "step", "box_hole.step"), TessellationOptions.Default);
        var body = doc.Walk().SelectMany(n => n.Node.Bodies).Single();
        Assert.True(body.Shape is HybridShape { IsNative: true }, "a file it can build: an Tarazed shape");
        Assert.RelNear(37235.3984648, both.MassProperties(body.Shape!).Volume, 1e-9, "its volume");
        // The body is an ordinary one from here on: cut by the Tarazed kernel, rounded by whichever kernel can.
        var cut = both.Boolean(BooleanOp.Subtract, body.Shape!, new[] { both.Box(new Frame3d(new Vec3d(-5, -5, 15), Vec3d.UnitX, Vec3d.UnitY), 20, 20, 20) });
        Assert.True(cut is HybridShape { IsNative: true } && both.IsValid(cut, out _), "cut by the Tarazed kernel");
        Assert.True(both.MassProperties(cut).Volume < 37235, "the cut took something away");

        // A file with a solid it cannot build (the squashed ring) beside one it can (a box, placed 30 along X):
        // OpenCascade supplies the ring, and the box is still an Tarazed shape. Each is where the file has it.
        var path = Temp();
        try
        {
            var squashed = K.Brep.Transform(K.Brep.Torus(Frame3d.XY, 10, 3), Mat4d.Scale(new Vec3d(1, 2, 0.5)));
            K.Brep.ExportStep(path, new[] { new ExportItem("ring", squashed, null, Mat4d.Identity), new ExportItem("box", K.Brep.Box(Frame3d.XY, 1, 2, 3), null, Mat4d.Translate(30, 0, 0)) });
            var read = both.ImportStep(path, TessellationOptions.Default);
            var bodies = read.Walk().SelectMany(n => n.Node.Bodies.Select(x => (Body: x, n.World))).ToList();
            Assert.Equal(2, bodies.Count, "the two bodies");
            var box = bodies.Single(x => x.Body.Shape is HybridShape { IsNative: true });
            var ring = bodies.Single(x => x.Body.Shape is HybridShape { IsNative: false });
            Assert.RelNear(6, both.MassProperties(box.Body.Shape!).Volume, 1e-9, "the box, by the Tarazed kernel: 1 × 2 × 3");
            // A ring of radius 10 and tube radius 3 is 2π²·10·3² in volume; squashed by 1 × 2 × ½ it is the same.
            // (To a part in a thousand: OpenCascade adds up a spline surface coarsely.)
            Assert.RelNear(2 * Math.PI * Math.PI * 90, both.MassProperties(ring.Body.Shape!).Volume, 1e-3, "the ring, by OpenCascade");
            var boxAt = box.Body.Mesh.Transformed(box.World).Bounds(); var ringAt = ring.Body.Mesh.Transformed(ring.World).Bounds();
            Assert.True(Vec3d.Distance(boxAt.Min, new Vec3d(30, 0, 0)) < 1e-9 && Vec3d.Distance(boxAt.Max, new Vec3d(31, 2, 3)) < 1e-9, "the box is where the file has it");
            Assert.True(Vec3d.Distance(ringAt.Min, new Vec3d(-13, -26, -1.5)) < 0.05 && Vec3d.Distance(ringAt.Max, new Vec3d(13, 26, 1.5)) < 0.05, "the ring is where the file has it");
            Assert.True(read.Warnings.Any(w => w.Contains("1 of the file's 2 bodies were read by OpenCascade")), "the document says which kernel read what: " + string.Join("; ", read.Warnings));
            Assert.True(!read.Warnings.Any(w => w.Contains("mesh only")), "and no longer calls the ring a mesh");
            // Both are ordinary bodies from here on, together too: the box moved into the ring and joined to it.
            var joined = both.Boolean(BooleanOp.Union, ring.Body.Shape!, new[] { both.Transform(box.Body.Shape!, Mat4d.Translate(-20.5, -1, -1.5)) });
            Assert.True(both.IsValid(joined, out _), "the two joined");
        }
        finally { File.Delete(path); }

        // A surface that is not a solid (a box with one face left out, as a program that exports surfaces writes it)
        // beside a whole box: the Tarazed kernel builds the whole one and says what the other is.
        {
            string text = Written("boxes", K.Brep.Box(Frame3d.XY, 10, 20, 30));
            var (lines, at, type, args, last) = Parsed(text);
            // The same solid again, 50 further along X: every entity copied under a new number, its points moved.
            var added = new List<string>();
            foreach (long id in at.Keys.OrderBy(k => k).ToList())
            {
                if (type[id] is "MANIFOLD_SOLID_BREP" or "CLOSED_SHELL" or "ADVANCED_FACE" or "FACE_BOUND" or "FACE_OUTER_BOUND" or "EDGE_LOOP" or "ORIENTED_EDGE" or "EDGE_CURVE" or "VERTEX_POINT"
                    or "LINE" or "VECTOR" or "DIRECTION" or "PLANE" or "AXIS2_PLACEMENT_3D" or "CARTESIAN_POINT")
                {
                    string copy = Regex.Replace(args[id], @"#(\d+)", m => "#" + (long.Parse(m.Groups[1].Value) + last));
                    if (type[id] == "CARTESIAN_POINT") copy = Regex.Replace(copy, @"\(([^,()]+),", m => "(" + (double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) + 50).ToString("0.0###############", CultureInfo.InvariantCulture) + ",");
                    if (type[id] == "CLOSED_SHELL")
                    {
                        // (Its first face left out.)
                        var faces = Refs(copy);
                        copy = $"'',({string.Join(",", faces.Skip(1).Select(f => "#" + f))})";
                    }
                    added.Add($"#{id + last} = {(type[id] == "CLOSED_SHELL" ? "OPEN_SHELL" : type[id] == "MANIFOLD_SOLID_BREP" ? "SHELL_BASED_SURFACE_MODEL" : type[id])}({(type[id] == "MANIFOLD_SOLID_BREP" ? Regex.Replace(copy, @",#(\d+)$", ",(#$1)") : copy)});");
                }
            }
            // (Shown with the first solid: the same representation lists both.)
            long solid = type.First(t => t.Value == "MANIFOLD_SOLID_BREP").Key;
            for (int i = 0; i < lines.Count; i++)
                if (lines[i].Contains("SHAPE_REPRESENTATION(") && Regex.IsMatch(lines[i], $@"[(,]#{solid}[,)]"))
                    lines[i] = Regex.Replace(lines[i], $@"([(,])#{solid}([,)])", $"$1#{solid},#{solid + last}$2");
            var file = Temp();
            try
            {
                File.WriteAllText(file, Joined(lines, added));
                var tarazedOnly = Read(file);
                Assert.True(tarazedOnly.Exact == 1 && tarazedOnly.MeshOnly == 1, $"the Tarazed kernel alone: one solid, one mesh ({Warnings(tarazedOnly)})");
                Assert.True(tarazedOnly.Doc.Warnings.Any(w => w.Contains("is read as a mesh only") && w.Contains("a surface, not a solid")), "and says the other is a surface: " + Warnings(tarazedOnly));
                // With OpenCascade behind it nothing of the file is lost, whichever kernel ends up with what. (Here
                // OpenCascade takes the two for one body, being in one representation, and so reads the whole file:
                // the two readings have to agree on the bodies before they are mixed.)
                var seen = Box3d.Empty;
                foreach (var (node, world) in both.ImportStep(file, TessellationOptions.Default).Walk())
                    foreach (var shown in node.Bodies)
                        foreach (var q in shown.Mesh.Positions) seen.Add(world.TransformPoint(q));
                Assert.True(Vec3d.Distance(seen.Min, Vec3d.Zero) < 1e-9 && Vec3d.Distance(seen.Max, new Vec3d(60, 20, 30)) < 1e-9, $"both are shown: {seen.Min} to {seen.Max}");

                // A third body, a whole box 100 along X, in the same representation: OpenCascade, as this program
                // uses it, then takes the part's solids for its bodies and leaves the surface out (a machine's
                // file with a winding drawn as sheets comes in so, without the winding). The two readings count
                // differently, and are put together all the same: every body OpenCascade found is one the Tarazed
                // kernel built, so both solids are Tarazed shapes, and the surface stays the mesh the Tarazed kernel
                // made of it, which OpenCascade's reading alone would not show at all.
                var third = new List<string>();
                foreach (long id in at.Keys.OrderBy(k => k).ToList())
                {
                    if (type[id] is not ("MANIFOLD_SOLID_BREP" or "CLOSED_SHELL" or "ADVANCED_FACE" or "FACE_BOUND" or "FACE_OUTER_BOUND" or "EDGE_LOOP" or "ORIENTED_EDGE" or "EDGE_CURVE" or "VERTEX_POINT"
                        or "LINE" or "VECTOR" or "DIRECTION" or "PLANE" or "AXIS2_PLACEMENT_3D" or "CARTESIAN_POINT")) continue;
                    string copy = Regex.Replace(args[id], @"#(\d+)", m => "#" + (long.Parse(m.Groups[1].Value) + 2 * last));
                    if (type[id] == "CARTESIAN_POINT") copy = Regex.Replace(copy, @"\(([^,()]+),", m => "(" + (double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) + 100).ToString("0.0###############", CultureInfo.InvariantCulture) + ",");
                    third.Add($"#{id + 2 * last} = {type[id]}({copy});");
                }
                for (int i = 0; i < lines.Count; i++)
                    if (lines[i].Contains("SHAPE_REPRESENTATION(") && Regex.IsMatch(lines[i], $@"[(,]#{solid + last}[,)]"))
                        lines[i] = Regex.Replace(lines[i], $@"([(,])#{solid + last}([,)])", $"$1#{solid + last},#{solid + 2 * last}$2");
                File.WriteAllText(file, Joined(lines, third));
                var theirs = occ!.ImportStep(file, TessellationOptions.Default).Walk().SelectMany(n => n.Node.Bodies).ToList();
                var mixed = both.ImportStep(file, TessellationOptions.Default);
                var parts = mixed.Walk().SelectMany(n => n.Node.Bodies).ToList();
                Assert.Equal(2, theirs.Count, "OpenCascade alone: the two solids");
                Assert.Equal(3, parts.Count, "the two together: the two solids and the surface");
                Assert.True(parts.Count(x => x.Shape is HybridShape { IsNative: true }) == 2 && parts.Count(x => x.Shape == null) == 1, "the solids Tarazed shapes, the surface a mesh");
                Assert.RelNear(12000, parts.Where(x => x.Shape != null).Sum(x => both.MassProperties(x.Shape!).Volume), 1e-9, "the solids: twice 10 × 20 × 30");
                Assert.Equal(10, parts.Single(x => x.Shape == null).Mesh.TriangleCount, "the surface: five flat faces");
                Assert.True(mixed.Warnings.Any(w => w.Contains("1 of the file's 3 bodies are shown as meshes only")) && mixed.Warnings.Any(w => w.Contains("is read as a mesh only") && w.Contains("a surface, not a solid")),
                    "and the document says so: " + string.Join("; ", mixed.Warnings));
            }
            finally { File.Delete(file); }
        }
    }
}
