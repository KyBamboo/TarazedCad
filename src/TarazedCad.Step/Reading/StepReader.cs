using System.Diagnostics;
using TarazedCad.Geometry;
using TarazedCad.Imaging;
using TarazedCad.Kernel;
using TarazedCad.Mathematics;
using TarazedCad.Step.Geometry;
using TarazedCad.Step.Parsing;
using TarazedCad.Step.Reading;

namespace TarazedCad.Step;

/// <summary>
/// Pure C# STEP (ISO 10303-21) reader for AP203 / AP214 / AP242 B-rep geometry. Produces tessellated
/// bodies in an assembly tree (names, placements, colours, units converted to millimetres).
/// </summary>
public static class StepReader
{
    public static ImportedDocument Read(string path, TessellationOptions? options = null, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan);
        return Read(fs, Path.GetFileName(path), options, progress, ct);
    }

    public static ImportedDocument Read(Stream stream, string fileName, TessellationOptions? options = null, IProgress<double>? progress = null, CancellationToken ct = default) =>
        Read(stream, fileName, options, null, progress, ct);

    /// <summary>What a warning about a solid that is not in the document at all says after the solid's number.</summary>
    internal const string LeftOut = " is left out: ";

    /// <summary>
    /// Reads a file with a geometry kernel building the solids: everything else (units, names, colours, the assembly
    /// tree) is read as usual, and each solid is offered to <paramref name="maker"/> first. A solid it returns
    /// nothing for is read as a mesh only, as the plain reader does.
    /// </summary>
    internal static ImportedDocument ReadWith(SolidMaker maker, string path, TessellationOptions? options, CancellationToken ct = default)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan);
        return Read(fs, Path.GetFileName(path), options, maker, null, ct);
    }

    private static ImportedDocument Read(Stream stream, string fileName, TessellationOptions? options, SolidMaker? maker, IProgress<double>? progress, CancellationToken ct)
    {
        byte[] data;
        // The parser needs the whole file as one byte array; a MemoryStream's
        // own buffer is used without copying when it holds exactly the content.
        if (stream is MemoryStream ms && ms.TryGetBuffer(out var seg) && seg.Offset == 0 && seg.Count == seg.Array!.Length && ms.Position == 0) data = seg.Array!;
        else if (stream.CanSeek)
        {
            long remaining = stream.Length - stream.Position;
            if (remaining > int.MaxValue - 64) throw new IOException("STEP file larger than 2 GB is not supported.");
            data = new byte[remaining];
            stream.ReadExactly(data);
        }
        else
        {
            var tmp = new MemoryStream();
            stream.CopyTo(tmp);
            data = tmp.ToArray();
        }
        return new Session(fileName, options ?? TessellationOptions.Default, progress, ct) { Maker = maker }.Run(data);
    }
}

/// <summary>What a geometry kernel is given to build one solid of a STEP file exactly.</summary>
/// <param name="File">The parsed file.</param>
/// <param name="Geometry">Builds (and caches) the curves and surfaces of the file, in the file's own length unit.</param>
/// <param name="Solid">The solid: a MANIFOLD_SOLID_BREP, BREP_WITH_VOIDS, SHELL_BASED_SURFACE_MODEL or faceted solid.</param>
/// <param name="ToMm">Millimetres per length unit of the solid's representation.</param>
/// <param name="ColorOf">The colour a styled item gives to an entity (a face), if any.</param>
/// <param name="Options">How finely the display mesh is to be made.</param>
internal sealed record SolidSource(StepFile File, GeometryBuilder Geometry, StepEntity Solid, double ToMm, Func<long, ColorRgba?> ColorOf, TessellationOptions Options);

/// <summary>
/// Builds the exact shape of one solid and its display mesh (millimetres); null when it cannot, with the reason in
/// <paramref name="why"/>. Called from several threads at once, one solid each. More than one shape comes back for
/// a "solid" that is really several bodies written as one: each is a body of its own in the document.
/// </summary>
/// <remarks>
/// <c>sheets</c>: of a surface model that is solids and sheets together, the file's numbers of its open shells. The
/// solids come back built from its closed shells; the sheets are for the reader to draw as meshes beside them.
/// </remarks>
internal delegate IReadOnlyList<(Shape Shape, ShapeMesh Mesh)>? SolidMaker(SolidSource source, out string? why, out IReadOnlyList<long>? sheets);

/// <summary>
/// One import: parses the file, indexes the entities it needs, reads units and colours, rebuilds the product
/// structure (assemblies, part names, placements) and tessellates every distinct solid in parallel.
/// </summary>
internal sealed class Session
{
    private readonly string _fileName;
    private readonly TessellationOptions _opt;
    private readonly IProgress<double>? _progress;
    private readonly CancellationToken _ct;
    private StepFile _f = null!;
    private GeometryBuilder _g = null!;
    private readonly WarningSink _warn = new();
    // Instances of the Interesting types by type name (a complex instance is listed under each of its partial types).
    private readonly Dictionary<string, List<StepEntity>> _by = new();

    // product structure
    // AP203/AP214 product structure, keyed by instance id:
    //   _pdProduct      PRODUCT_DEFINITION -> its PRODUCT (for names)
    //   _pdReps         PRODUCT_DEFINITION -> its shape representations (through SHAPE_DEFINITION_REPRESENTATION)
    //   _repPd          representation -> the PRODUCT_DEFINITION it describes
    //   _repLinks       representations joined by a representation relationship without a placement
    //   _children       parent PRODUCT_DEFINITION -> its assembly occurrences (NEXT_ASSEMBLY_USAGE_OCCURRENCE ...)
    //   _childPds       definitions used as a child somewhere (so they are not roots)
    //   _nauoTransform  occurrence -> placement of the child in the parent (mm)
    //   _ctxUnits       units of each representation context, cached
    private readonly Dictionary<long, StepEntity> _pdProduct = new();
    private readonly Dictionary<long, List<long>> _pdReps = new();
    private readonly Dictionary<long, long> _repPd = new();
    private readonly Dictionary<long, List<long>> _repLinks = new();
    private readonly Dictionary<long, List<Nauo>> _children = new();
    private readonly HashSet<long> _childPds = new();
    private readonly Dictionary<long, Mat4d> _nauoTransform = new();
    private readonly Dictionary<long, UnitInfo> _ctxUnits = new();
    private StyleMap _styles = new();

    // An assembly occurrence: the child definition used in the parent definition, under a name.
    private sealed record Nauo(long Id, string Name, long ParentPd, long ChildPd);
    // Units of a context: mm per length unit, radians per angle unit and the length unit's short name.
    private readonly record struct UnitInfo(double LengthToMm, double AngleToRad, string Name);
    // A solid to tessellate and the factor from its representation's length unit to mm.
    private sealed record SolidRef(long Id, double Scale);
    // What one solid of the file came to as a body. (One body each, but for a "solid" that is several bodies written as one.)
    private sealed class SolidResult { public ShapeMesh Mesh = new(); public Shape? Shape; public ColorRgba? Color; public string Name = ""; }
    /// <summary>The kernel that builds the solids exactly, when there is one (see <see cref="StepReader"/>).</summary>
    public SolidMaker? Maker { get; init; }

    // Node of the tree being built: name, placement in the parent (mm), solids (with product names) and children.
    private sealed class NodeSpec
    {
        public string Name = ""; public Mat4d Transform = Mat4d.Identity;
        public List<(SolidRef Solid, string ProductName)> Solids = new();
        public List<NodeSpec> Children = new();
    }

    // Entity types worth indexing; everything else is reached by following references from these.
    private static readonly HashSet<string> Interesting = new()
    {
        "PRODUCT", "PRODUCT_DEFINITION", "PRODUCT_DEFINITION_FORMATION", "PRODUCT_DEFINITION_FORMATION_WITH_SPECIFIED_SOURCE",
        "PRODUCT_DEFINITION_SHAPE", "SHAPE_DEFINITION_REPRESENTATION", "NEXT_ASSEMBLY_USAGE_OCCURRENCE",
        "SPECIFIED_HIGHER_USAGE_OCCURRENCE", "PROMISSORY_USAGE_OCCURRENCE", "CONTEXT_DEPENDENT_SHAPE_REPRESENTATION",
        "REPRESENTATION_RELATIONSHIP", "SHAPE_REPRESENTATION_RELATIONSHIP", "STYLED_ITEM", "OVER_RIDING_STYLED_ITEM",
        "CONTEXT_DEPENDENT_OVER_RIDING_STYLED_ITEM", "MANIFOLD_SOLID_BREP", "BREP_WITH_VOIDS", "FACETED_BREP",
        "FACETED_BREP_WITH_VOIDS", "SHELL_BASED_SURFACE_MODEL", "MAPPED_ITEM", "REPRESENTATION_MAP",
        "REPRESENTATION_RELATIONSHIP_WITH_TRANSFORMATION", "GLOBAL_UNIT_ASSIGNED_CONTEXT",
    };

    public Session(string fileName, TessellationOptions opt, IProgress<double>? progress, CancellationToken ct)
    {
        _fileName = fileName; _opt = opt; _progress = progress; _ct = ct;
    }

    private List<StepEntity> Of(string type) => _by.TryGetValue(type, out var l) ? l : EmptyList;
    private static readonly List<StepEntity> EmptyList = new();

    public ImportedDocument Run(byte[] data)
    {
        var doc = new ImportedDocument { FileName = _fileName };
        _f = StepParser.Parse(data, _progress, _ct);
        _g = new GeometryBuilder(_f);
        foreach (var w in _f.Warnings) doc.Warnings.Add(w);
        ReadMetadata(doc);

        // ---- index ----
        foreach (var e in _f.All())
        {
            if (e.IsComplex)
            {
                foreach (var p in e.Parts) if (Interesting.Contains(p.Type)) Add(p.Type, e);
            }
            else if (Interesting.Contains(e.Type)) Add(e.Type, e);
        }

        // ---- units (document level angle factor and source unit) ----
        var docUnit = new UnitInfo(1, 1, "mm");
        bool haveUnit = false;
        // The first unit context sets the angle unit for all geometry (conical surface semi-angles); lengths are scaled
        // per representation instead (SolidRef.Scale).
        foreach (var c in Of("GLOBAL_UNIT_ASSIGNED_CONTEXT")) { docUnit = ReadUnits(c); haveUnit = true; break; }
        _g.AngleFactor = docUnit.AngleToRad;
        doc.SourceUnit = docUnit.Name;

        _styles = BuildStyles();
        BuildProductIndexes();

        // ---- tree ----
        // Each solid is tessellated once, however many occurrences use it; its nodes then share the mesh.
        var specs = BuildTree(out bool structured);
        var solidsNeeded = new Dictionary<long, SolidRef>();
        void Collect(NodeSpec n) { foreach (var (s, _) in n.Solids) solidsNeeded.TryAdd(s.Id, s); foreach (var c in n.Children) Collect(c); }
        foreach (var s in specs) Collect(s);
        if (solidsNeeded.Count == 0)
        {
            // fallback: every solid in the file under one root
            var root = new NodeSpec { Name = Path.GetFileNameWithoutExtension(_fileName) };
            foreach (var type in new[] { "MANIFOLD_SOLID_BREP", "BREP_WITH_VOIDS", "FACETED_BREP", "FACETED_BREP_WITH_VOIDS", "SHELL_BASED_SURFACE_MODEL" })
                foreach (var e in Of(type)) { var sr = new SolidRef(e.Id, docUnit.LengthToMm); if (solidsNeeded.TryAdd(e.Id, sr)) root.Solids.Add((sr, "")); }
            specs = new List<NodeSpec>();
            if (root.Solids.Count > 0) specs.Add(root);
            if (structured && root.Solids.Count > 0) doc.Warnings.Add("No solids reachable through the product structure; all solids placed under one root.");
        }

        // ---- tessellate distinct solids ----
        var results = new Dictionary<long, List<SolidResult>>();
        var list = solidsNeeded.Values.ToList();
        int done = 0;
        var resultsArr = new List<SolidResult>?[list.Count];
        var po = new ParallelOptions { CancellationToken = _ct };
        // One SolidTessellator per solid; GeometryBuilder's curve
        // and surface caches and the warning sink are thread-safe.
        Parallel.For(0, list.Count, po, i =>
        {
            var sr = list[i];
            var se = _f.Get(sr.Id);
            if (se == null) return;
            try
            {
                // The kernel's exact solid, with the mesh it made of it; else (no kernel, or a solid it cannot build)
                // the mesh made here straight from the file.
                IReadOnlyList<(Shape Shape, ShapeMesh Mesh)>? exact = null;
                string? unbuilt = null;
                IReadOnlyList<long>? sheets = null;
                if (Maker != null)
                {
                    string? why;
                    try { exact = Maker(new SolidSource(_f, _g, se, sr.Scale, _styles.Get, _opt), out why, out sheets); }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) { why = ex.GetType().Name + ": " + ex.Message; }
                    if (exact == null) unbuilt = why ?? "it could not be built exactly";
                }
                var color = _styles.Get(se.Id);
                // Many systems style the solid's CLOSED_SHELL rather than the solid itself.
                if (color == null && !se.IsComplex && se.Is("MANIFOLD_SOLID_BREP")) color = _styles.Get(se.Arg(1).RefId);
                var made = new List<SolidResult>();
                if (exact == null)
                {
                    var drawer = new SolidTessellator(_f, _g, _styles, _warn, _ct);
                    var mesh = drawer.Tessellate(se, sr.Scale, _opt, out _);
                    // A solid of which nothing at all can be drawn, and which has nothing in it to draw (see Bare:
                    // no face of it has a boundary that goes round anything; something the program that wrote the
                    // file left behind), is left out, and that is said. As a body it would be a name in the list
                    // with nothing to see, pick or measure.
                    if (mesh.TriangleCount == 0 && drawer.Bare(se)) _warn.Add($"Solid #{sr.Id}{StepReader.LeftOut}nothing of it can be drawn{(unbuilt == null ? "" : $" ({unbuilt})")}");
                    else
                    {
                        if (unbuilt != null) _warn.Add($"Solid #{sr.Id} is read as a mesh only: {unbuilt}");
                        made.Add(new SolidResult { Mesh = mesh, Name = se.Name, Color = color });
                    }
                }
                else
                {
                    foreach (var (shape, mesh) in exact) made.Add(new SolidResult { Mesh = mesh, Shape = shape, Name = se.Name, Color = color });
                    // The open shells of a surface model whose closed shells were built as solids: sheets, which
                    // can only be looked at. They are drawn straight from the file, as one body beside the solids.
                    if (sheets is { Count: > 0 })
                    {
                        var drawer = new SolidTessellator(_f, _g, _styles, _warn, _ct);
                        var mesh = drawer.Tessellate(se, sr.Scale, _opt, out _, sheets);
                        string these = sheets.Count == 1 ? "one of its shells is a surface, not a solid (the file gives it as open)" : $"{sheets.Count} of its shells are surfaces, not solids (the file gives them as open)";
                        if (mesh.TriangleCount > 0) made.Add(new SolidResult { Mesh = mesh, Name = se.Name, Color = color });
                        _warn.Add($"Solid #{sr.Id}: {these}; {(mesh.TriangleCount > 0 ? "shown as a mesh" : "nothing of it can be drawn")}, beside the {exact.Count} solid{(exact.Count == 1 ? "" : "s")} its other shells make.");
                    }
                }
                resultsArr[i] = made;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { _warn.Add($"Solid #{sr.Id} failed to tessellate: {ex.GetType().Name}: {ex.Message}"); }
            int d = Interlocked.Increment(ref done);
            _progress?.Report(0.3 + 0.7 * d / list.Count);
        });
        for (int i = 0; i < list.Count; i++) if (resultsArr[i] != null) results[list[i].Id] = resultsArr[i]!;

        // ---- build document ----
        ImportedNode Make(NodeSpec n)
        {
            var node = new ImportedNode { Name = n.Name, Transform = n.Transform };
            foreach (var (s, prodName) in n.Solids)
            {
                if (!results.TryGetValue(s.Id, out var bodies)) continue;
                // (Bodies that were written as one solid share its name: each is given its number after it.)
                for (int k = 0; k < bodies.Count; k++)
                {
                    var r = bodies[k];
                    string name = string.IsNullOrEmpty(r.Name) ? prodName : r.Name;
                    node.Bodies.Add(new ImportedBody { Name = bodies.Count == 1 ? name : (name + " " + (k + 1)).TrimStart(), Color = r.Color, Mesh = r.Mesh, Shape = r.Shape });
                }
            }
            foreach (var c in n.Children) node.Children.Add(Make(c));
            return node;
        }
        foreach (var s in specs) doc.Roots.Add(Make(s));
        // Report the unit the solids were scaled from (the first
        // solid's), named from its factor when it is a common one.
        if (haveUnit || specs.Count > 0) { var first = list.FirstOrDefault(); if (first != null) doc.SourceUnit = UnitName(first.Scale, docUnit); }
        doc.Warnings.AddRange(_warn.Summarize());
        _progress?.Report(1.0);
        return doc;
    }

    private void Add(string type, StepEntity e)
    {
        if (!_by.TryGetValue(type, out var l)) _by[type] = l = new List<StepEntity>();
        l.Add(e);
    }

    // ------------------------------------------------------------------ metadata

    /// <summary>
    /// Header metadata: FILE_DESCRIPTION(description, implementation_level), FILE_NAME(name, time_stamp, author,
    /// organization, preprocessor_version, originating_system, authorization) and FILE_SCHEMA(schema identifiers).
    /// </summary>
    private void ReadMetadata(ImportedDocument doc)
    {
        static string Join(StepValue v) => string.Join("; ", v.AsList().Select(x => x.AsString() ?? "").Where(s => s.Length > 0));
        var d = _f.HeaderArgs("FILE_DESCRIPTION");
        if (d is { Length: > 0 }) { doc.Metadata["Description"] = Join(d[0]); if (d.Length > 1) doc.Metadata["ImplementationLevel"] = d[1].AsString() ?? ""; }
        var n = _f.HeaderArgs("FILE_NAME");
        if (n != null)
        {
            string S(int i) => i < n.Length ? (n[i].AsString() ?? "") : "";
            doc.Metadata["Name"] = S(0);
            doc.Metadata["Timestamp"] = S(1);
            if (n.Length > 2) doc.Metadata["Author"] = Join(n[2]);
            if (n.Length > 3) doc.Metadata["Organization"] = Join(n[3]);
            doc.Metadata["Preprocessor"] = S(4);
            doc.Metadata["OriginatingSystem"] = S(5);
            doc.Metadata["Authorization"] = S(6);
        }
        var s = _f.HeaderArgs("FILE_SCHEMA");
        if (s is { Length: > 0 }) doc.Metadata["Schema"] = Join(s[0]);
    }

    // ------------------------------------------------------------------ units

    /// <summary>
    /// Units of a GLOBAL_UNIT_ASSIGNED_CONTEXT (usually a complex instance that is also the geometric representation
    /// context): its LENGTH_UNIT gives mm per unit, its PLANE_ANGLE_UNIT radians per unit. Cached per context.
    /// </summary>
    private UnitInfo ReadUnits(StepEntity ctx)
    {
        if (_ctxUnits.TryGetValue(ctx.Id, out var cached)) return cached;
        double len = 1, ang = 1; string name = "mm";
        var a = ctx.PartArgs("GLOBAL_UNIT_ASSIGNED_CONTEXT");
        if (a is { Length: > 0 })
        {
            foreach (var uv in a[0].AsList())
            {
                var u = _f.Get(uv);
                if (u == null) continue;
                if (u.Is("LENGTH_UNIT")) { len = LengthToMm(u, 0, out name); }
                else if (u.Is("PLANE_ANGLE_UNIT")) ang = AngleToRad(u, 0);
            }
        }
        var info = new UnitInfo(len, ang, name);
        lock (_ctxUnits) _ctxUnits[ctx.Id] = info;
        return info;
    }

    /// <summary>SI prefixes (si_prefix of ISO 10303-41) as factors.</summary>
    private static double Prefix(string? p) => p switch
    {
        "EXA" => 1e18, "PETA" => 1e15, "TERA" => 1e12, "GIGA" => 1e9, "MEGA" => 1e6, "KILO" => 1e3, "HECTO" => 1e2, "DECA" => 10,
        "DECI" => 0.1, "CENTI" => 1e-2, "MILLI" => 1e-3, "MICRO" => 1e-6, "NANO" => 1e-9, "PICO" => 1e-12, _ => 1.0,
    };

    /// <summary>
    /// Millimetres per unit: SI_UNIT(prefix, METRE) gives prefix × 1000; CONVERSION_BASED_UNIT(name,
    /// LENGTH_MEASURE_WITH_UNIT(value, base unit)), e.g. INCH = 25.4 × mm, gives value × the base unit's factor
    /// (followed at most 4 levels deep).
    /// </summary>
    private double LengthToMm(StepEntity u, int depth, out string name)
    {
        name = "mm";
        var si = u.PartArgs("SI_UNIT");
        if (si != null && si.Length >= 2)
        {
            string? pre = si[0].AsEnum();
            double f = Prefix(pre) * 1000.0;
            name = pre switch { "MILLI" => "mm", "CENTI" => "cm", "KILO" => "km", "MICRO" => "um", "NANO" => "nm", null => "m", _ => "m" };
            return f;
        }
        var cb = u.PartArgs("CONVERSION_BASED_UNIT");
        if (cb != null && cb.Length >= 2 && depth < 4)
        {
            name = (cb[0].AsString() ?? "").ToLowerInvariant() switch { "inch" or "in" => "in", "foot" or "feet" or "ft" => "ft", "yard" => "yd", "mile" => "mi", "thou" or "mil" => "mil", var s => s };
            var m = _f.Get(cb[1]);
            if (m != null)
            {
                double val = m.Arg(0).AsDouble(1);
                var baseUnit = _f.Get(m.Arg(1));
                double bf = baseUnit != null ? LengthToMm(baseUnit, depth + 1, out _) : 1.0;
                return val * bf;
            }
        }
        return 1.0;
    }

    /// <summary>
    /// Radians per unit: an SI_UNIT (RADIAN) is 1; a CONVERSION_BASED_UNIT such as DEGREE is value × its base unit.
    /// </summary>
    private double AngleToRad(StepEntity u, int depth)
    {
        var si = u.PartArgs("SI_UNIT");
        if (si != null) return 1.0;
        var cb = u.PartArgs("CONVERSION_BASED_UNIT");
        if (cb != null && cb.Length >= 2 && depth < 4)
        {
            var m = _f.Get(cb[1]);
            if (m != null)
            {
                double val = m.Arg(0).AsDouble(1);
                var baseUnit = _f.Get(m.Arg(1));
                return val * (baseUnit != null ? AngleToRad(baseUnit, depth + 1) : 1.0);
            }
        }
        return 1.0;
    }

    /// <summary>
    /// Short name of a length factor (mm per unit) when it is a common one, else the context's unit name.
    /// </summary>
    private static string UnitName(double scaleToMm, UnitInfo fallback)
    {
        if (Math.Abs(scaleToMm - 1) < 1e-9) return "mm";
        if (Math.Abs(scaleToMm - 25.4) < 1e-6) return "in";
        if (Math.Abs(scaleToMm - 304.8) < 1e-6) return "ft";
        if (Math.Abs(scaleToMm - 10) < 1e-9) return "cm";
        if (Math.Abs(scaleToMm - 1000) < 1e-9) return "m";
        if (Math.Abs(scaleToMm - 0.001) < 1e-12) return "um";
        return fallback.Name;
    }

    /// <summary>
    /// Units of a representation's context of items, else the file's first unit context, else mm and radians.
    /// </summary>
    private UnitInfo UnitsOfRep(StepEntity? rep)
    {
        if (rep == null) return new UnitInfo(1, 1, "mm");
        // representation(name, items, context_of_items)
        var ctx = _f.Get(rep.Arg(2));
        if (ctx != null && ctx.Is("GLOBAL_UNIT_ASSIGNED_CONTEXT")) return ReadUnits(ctx);
        foreach (var c in Of("GLOBAL_UNIT_ASSIGNED_CONTEXT")) return ReadUnits(c);
        return new UnitInfo(1, 1, "mm");
    }

    // ------------------------------------------------------------------ colours

    /// <summary>
    /// Colours by styled item id. STYLED_ITEM(name, styles, item) gives presentation styles to a solid, shell or face;
    /// OVER_RIDING_STYLED_ITEM and CONTEXT_DEPENDENT_OVER_RIDING_STYLED_ITEM are applied afterwards, so they win.
    /// </summary>
    private StyleMap BuildStyles()
    {
        var map = new StyleMap();
        void Apply(StepEntity e, bool overriding)
        {
            // STYLED_ITEM(name, styles, item) ; OVER_RIDING_STYLED_ITEM adds over_ridden_style
            var styles = e.IsComplex ? (e.PartArgs("STYLED_ITEM") ?? e.PartArgs("OVER_RIDING_STYLED_ITEM")) : e.Args;
            if (styles == null) return;
            // In a complex instance the name belongs to the REPRESENTATION_ITEM
            // part, so the STYLED_ITEM part starts with styles.
            int off = e.IsComplex ? -1 : 0;
            var itemV = styles.Length > 2 + off && 2 + off >= 0 ? styles[2 + off] : StepValue.Missing;
            var listV = styles.Length > 1 + off && 1 + off >= 0 ? styles[1 + off] : StepValue.Missing;
            if (!itemV.IsRef) return;
            var c = ResolveColor(listV);
            if (c != null) map.Colors[itemV.RefId] = c.Value;
        }
        foreach (var e in Of("STYLED_ITEM")) if (!e.Is("OVER_RIDING_STYLED_ITEM")) Apply(e, false);
        foreach (var e in Of("OVER_RIDING_STYLED_ITEM")) Apply(e, true);
        foreach (var e in Of("CONTEXT_DEPENDENT_OVER_RIDING_STYLED_ITEM")) if (!e.Is("OVER_RIDING_STYLED_ITEM")) Apply(e, true);
        return map;
    }

    /// <summary>
    /// Follows the AP214 presentation chain PRESENTATION_STYLE_ASSIGNMENT → SURFACE_STYLE_USAGE(side, style) →
    /// SURFACE_SIDE_STYLE(name, styles) → SURFACE_STYLE_FILL_AREA → FILL_AREA_STYLE → FILL_AREA_STYLE_COLOUR → colour,
    /// or SURFACE_STYLE_RENDERING(_WITH_PROPERTIES)(method, colour, properties) whose SURFACE_STYLE_TRANSPARENT gives
    /// alpha = 1 - transparency. The first colour found wins.
    /// </summary>
    private ColorRgba? ResolveColor(StepValue stylesList)
    {
        float alpha = 1f;
        foreach (var psaRef in stylesList.AsList())
        {
            var psa = _f.Get(psaRef);
            if (psa == null) continue;
            foreach (var sv in psa.Arg(0).AsList())   // PRESENTATION_STYLE_ASSIGNMENT(styles)
            {
                var su = _f.Get(sv);
                if (su == null || !su.Is("SURFACE_STYLE_USAGE")) continue;
                var side = _f.Get(su.Arg(1));
                if (side == null) continue;
                foreach (var ssv in side.Arg(1).AsList())
                {
                    var ss = _f.Get(ssv);
                    if (ss == null) continue;
                    StepEntity? colourEnt = null;
                    if (ss.Is("SURFACE_STYLE_FILL_AREA"))
                    {
                        var fas = _f.Get(ss.Arg(0));
                        if (fas == null) continue;
                        foreach (var fv in fas.Arg(1).AsList())
                        {
                            var fc = _f.Get(fv);
                            if (fc != null && fc.Is("FILL_AREA_STYLE_COLOUR")) { colourEnt = _f.Get(fc.Arg(1)); break; }
                        }
                    }
                    else if (ss.Is("SURFACE_STYLE_RENDERING_WITH_PROPERTIES") || ss.Is("SURFACE_STYLE_RENDERING"))
                    {
                        colourEnt = _f.Get(ss.Arg(1));
                        foreach (var pv in ss.Arg(2).AsList())
                        {
                            var pe = _f.Get(pv);
                            if (pe != null && pe.Is("SURFACE_STYLE_TRANSPARENT")) alpha = 1f - (float)Math.Clamp(pe.Arg(0).AsDouble(0), 0, 1);
                        }
                    }
                    var col = ColourOf(colourEnt);
                    if (col != null) return col.Value.WithAlpha(alpha);
                }
            }
        }
        return null;
    }

    /// <summary>
    /// COLOUR_RGB(name, r, g, b): components 0..1, taken as sRGB and converted to linear. DRAUGHTING_PRE_DEFINED_COLOUR
    /// by name (the basic colours of AP214).
    /// </summary>
    private ColorRgba? ColourOf(StepEntity? c)
    {
        if (c == null) return null;
        if (c.Is("COLOUR_RGB"))
        {
            var a = c.IsComplex ? c.PartArgs("COLOUR_RGB")! : c.Args;
            int o = c.IsComplex ? -1 : 0;
            float r = (float)a[1 + o].AsDouble(0), g = (float)a[2 + o].AsDouble(0), b = (float)a[3 + o].AsDouble(0);
            return new ColorRgba(ColorRgba.SrgbToLinear(Math.Clamp(r, 0f, 1f)), ColorRgba.SrgbToLinear(Math.Clamp(g, 0f, 1f)), ColorRgba.SrgbToLinear(Math.Clamp(b, 0f, 1f)));
        }
        if (c.Is("DRAUGHTING_PRE_DEFINED_COLOUR") || c.Is("PRE_DEFINED_COLOUR"))
        {
            string n = (c.IsComplex ? c.PartArgs("PRE_DEFINED_ITEM")?[0].AsString() : c.Arg(0).AsString())?.ToLowerInvariant() ?? "";
            (float r, float g, float b)? rgb = n switch
            {
                "red" => (1, 0, 0), "green" => (0, 1, 0), "blue" => (0, 0, 1), "yellow" => (1, 1, 0), "cyan" => (0, 1, 1),
                "magenta" => (1, 0, 1), "black" => (0, 0, 0), "white" => (1, 1, 1), _ => null,
            };
            if (rgb == null) return null;
            return new ColorRgba(ColorRgba.SrgbToLinear(rgb.Value.r), ColorRgba.SrgbToLinear(rgb.Value.g), ColorRgba.SrgbToLinear(rgb.Value.b));
        }
        return null;
    }

    // ------------------------------------------------------------------ product structure

    /// <summary>
    /// Indexes the product structure: PRODUCT ← PRODUCT_DEFINITION_FORMATION(id, description, of_product) ←
    /// PRODUCT_DEFINITION(id, description, formation, frame_of_reference) ← PRODUCT_DEFINITION_SHAPE(name, description,
    /// definition) ← SHAPE_DEFINITION_REPRESENTATION(definition, used_representation); assembly occurrences
    /// NEXT_ASSEMBLY_USAGE_OCCURRENCE(id, name, description, relating = parent, related = child, designator); and their
    /// placements, CONTEXT_DEPENDENT_SHAPE_REPRESENTATION(representation_relation, represented_product_relation).
    /// </summary>
    private void BuildProductIndexes()
    {
        // PD -> PRODUCT
        var pdfProduct = new Dictionary<long, StepEntity>();
        foreach (var t in new[] { "PRODUCT_DEFINITION_FORMATION", "PRODUCT_DEFINITION_FORMATION_WITH_SPECIFIED_SOURCE" })
            foreach (var pdf in Of(t))
            {
                var prod = _f.Get(pdf.Arg(2));
                if (prod != null && prod.Is("PRODUCT")) pdfProduct[pdf.Id] = prod;
            }
        foreach (var pd in Of("PRODUCT_DEFINITION"))
            if (pdfProduct.TryGetValue(pd.Arg(2).RefId, out var prod)) _pdProduct[pd.Id] = prod;

        // SDR: PDS -> PD, rep
        foreach (var sdr in Of("SHAPE_DEFINITION_REPRESENTATION"))
        {
            var pds = _f.Get(sdr.Arg(0));
            if (pds == null || !pds.Is("PRODUCT_DEFINITION_SHAPE")) continue;
            var def = _f.Get(pds.Arg(2));
            if (def == null || !def.Is("PRODUCT_DEFINITION")) continue;
            long repId = sdr.Arg(1).RefId;
            if (_f.Get(repId) == null) continue;
            if (!_pdReps.TryGetValue(def.Id, out var l)) _pdReps[def.Id] = l = new List<long>();
            l.Add(repId);
            _repPd.TryAdd(repId, def.Id);
        }

        // NAUO
        var nauoById = new Dictionary<long, Nauo>();
        foreach (var t in new[] { "NEXT_ASSEMBLY_USAGE_OCCURRENCE", "SPECIFIED_HIGHER_USAGE_OCCURRENCE", "PROMISSORY_USAGE_OCCURRENCE" })
            foreach (var n in Of(t))
            {
                if (nauoById.ContainsKey(n.Id)) continue;
                var parent = n.Arg(3).RefId; var child = n.Arg(4).RefId;
                if (_f.Get(parent) == null || _f.Get(child) == null) continue;
                var nn = new Nauo(n.Id, n.Arg(1).AsString() ?? "", parent, child);
                nauoById[n.Id] = nn;
                if (!_children.TryGetValue(parent, out var l)) _children[parent] = l = new List<Nauo>();
                l.Add(nn);
                _childPds.Add(child);
            }

        // relationships between representations
        var cdsrRr = new HashSet<long>();
        foreach (var cd in Of("CONTEXT_DEPENDENT_SHAPE_REPRESENTATION"))
        {
            // The relationship carries the placement; the product relation is a PRODUCT_DEFINITION_SHAPE whose
            // definition is the occurrence (NAUO) being placed.
            long rrId = cd.Arg(0).RefId;
            var rr = _f.Get(rrId);
            var pds = _f.Get(cd.Arg(1));
            if (rr == null || pds == null) continue;
            cdsrRr.Add(rrId);
            var def = _f.Get(pds.Arg(2));
            if (def == null || nauoById.TryGetValue(def.Id, out var nauo) == false) continue;
            _nauoTransform[nauo!.Id] = ComputeNauoTransform(rr, nauo);
        }
        // Relationships without a placement join representations of one product, e.g. a SHAPE_REPRESENTATION and the
        // B-rep representation it refers to; they are followed both ways.
        foreach (var rr in Of("REPRESENTATION_RELATIONSHIP"))
        {
            if (cdsrRr.Contains(rr.Id)) continue;
            if (rr.Is("REPRESENTATION_RELATIONSHIP_WITH_TRANSFORMATION")) continue;
            var a = rr.IsComplex ? rr.PartArgs("REPRESENTATION_RELATIONSHIP") : rr.Args;
            if (a == null) continue;
            int o = rr.IsComplex ? 0 : 0;
            long r1 = a[2].RefId, r2 = a[3].RefId;
            if (r1 == 0 || r2 == 0) continue;
            if (!_repLinks.TryGetValue(r1, out var l1)) _repLinks[r1] = l1 = new List<long>();
            if (!_repLinks.TryGetValue(r2, out var l2)) _repLinks[r2] = l2 = new List<long>();
            l1.Add(r2); l2.Add(r1);
        }
        foreach (var rr in Of("SHAPE_REPRESENTATION_RELATIONSHIP"))
        {
            if (rr.IsComplex || cdsrRr.Contains(rr.Id)) continue;
            long r1 = rr.Arg(2).RefId, r2 = rr.Arg(3).RefId;
            if (r1 == 0 || r2 == 0) continue;
            if (!_repLinks.TryGetValue(r1, out var l1)) _repLinks[r1] = l1 = new List<long>();
            if (!_repLinks.TryGetValue(r2, out var l2)) _repLinks[r2] = l2 = new List<long>();
            l1.Add(r2); l2.Add(r1);
        }
    }

    /// <summary>
    /// The product definition a representation belongs to, also through linked representations; 0 if none.
    /// </summary>
    private long PdOfRep(long repId)
    {
        if (_repPd.TryGetValue(repId, out var pd)) return pd;
        var seen = new HashSet<long> { repId };
        var q = new Queue<long>(); q.Enqueue(repId);
        while (q.Count > 0)
        {
            var r = q.Dequeue();
            if (_repPd.TryGetValue(r, out pd)) return pd;
            if (_repLinks.TryGetValue(r, out var ls)) foreach (var n in ls) if (seen.Add(n)) q.Enqueue(n);
        }
        return 0;
    }

    private Mat4d PlacementMatrix(StepValue v)
    {
        var fr = _g.Axis2(v);
        return fr?.ToMatrix() ?? Mat4d.Identity;
    }

    /// <summary>
    /// Placement of an occurrence's child in its parent (mm), from (REPRESENTATION_RELATIONSHIP(name, description,
    /// rep_1, rep_2) REPRESENTATION_RELATIONSHIP_WITH_TRANSFORMATION(ITEM_DEFINED_TRANSFORMATION(name, description,
    /// item_1, item_2))): item_2 × item_1^-1 carries coordinates relative to item_1 to the same point relative to
    /// item_2. Files that put the parent's representation first are detected from the product definitions and inverted.
    /// </summary>
    private Mat4d ComputeNauoTransform(StepEntity rr, Nauo nauo)
    {
        StepValue[]? rel = rr.IsComplex ? rr.PartArgs("REPRESENTATION_RELATIONSHIP") : rr.Args;
        if (rel == null || rel.Length < 4) return Mat4d.Identity;
        long rep1 = rel[2].RefId, rep2 = rel[3].RefId;
        StepValue tv = StepValue.Missing;
        if (rr.IsComplex) { var wt = rr.PartArgs("REPRESENTATION_RELATIONSHIP_WITH_TRANSFORMATION"); if (wt is { Length: > 0 }) tv = wt[0]; }
        else if (rr.Type == "REPRESENTATION_RELATIONSHIP_WITH_TRANSFORMATION" || rr.Type == "SHAPE_REPRESENTATION_RELATIONSHIP_WITH_TRANSFORMATION") tv = rr.Arg(4);
        var te = _f.Get(tv);
        if (te == null) return Mat4d.Identity;
        Mat4d m;
        if (te.Is("ITEM_DEFINED_TRANSFORMATION"))
        {
            var a = te.IsComplex ? te.PartArgs("ITEM_DEFINED_TRANSFORMATION")! : te.Args;
            int o = te.IsComplex ? -2 : 0;
            m = PlacementMatrix(a[3 + o]) * PlacementMatrix(a[2 + o]).Inverse();
        }
        else return Mat4d.Identity;
        // m maps rep1 -> rep2. Standard: rep1 = child, rep2 = parent.
        long pd1 = PdOfRep(rep1), pd2 = PdOfRep(rep2);
        bool reversed = pd1 == nauo.ParentPd && pd2 == nauo.ChildPd && pd1 != pd2;
        if (reversed) m = m.Inverse();
        // translation is expressed in the parent's length unit
        double scale = UnitsOfRep(_f.Get(reversed ? rep1 : rep2)).LengthToMm;
        if (Math.Abs(scale - 1) > 1e-12)
        {
            var t = m.Translation * scale;
            m = new Mat4d(m.M00, m.M01, m.M02, t.X, m.M10, m.M11, m.M12, t.Y, m.M20, m.M21, m.M22, t.Z, 0, 0, 0, 1);
        }
        return m;
    }

    /// <summary>PRODUCT name, else its id, else "Product" + the definition's id.</summary>
    private string ProductName(long pd)
    {
        if (_pdProduct.TryGetValue(pd, out var p))
        {
            var n = p.Arg(1).AsString(); if (!string.IsNullOrWhiteSpace(n)) return n;
            n = p.Arg(0).AsString(); if (!string.IsNullOrWhiteSpace(n)) return n;
        }
        return "Product" + pd;
    }

    /// <summary>Solid items and mapped items of the product's representations.</summary>
    private void GatherRepItems(long pd, NodeSpec node, HashSet<long> visitedReps, int depth)
    {
        if (!_pdReps.TryGetValue(pd, out var reps)) return;
        var queue = new Queue<long>(reps);
        var seen = new HashSet<long>(reps);
        while (queue.Count > 0)
        {
            long rid = queue.Dequeue();
            var rep = _f.Get(rid);
            if (rep == null) continue;
            if (!visitedReps.Add(rid)) continue;
            double scale = UnitsOfRep(rep).LengthToMm;
            foreach (var iv in rep.Arg(1).AsList())
            {
                var item = _f.Get(iv);
                if (item == null) continue;
                if (SolidTessellator.IsSolidEntity(item)) node.Solids.Add((new SolidRef(item.Id, scale), ProductName(pd)));
                else if (item.Is("MAPPED_ITEM") && depth < 32) AddMapped(item, node, scale, visitedReps, depth);
            }
            // Follow linked representations, staying within this product (a linked
            // representation of another product is that product's geometry).
            if (_repLinks.TryGetValue(rid, out var links))
                foreach (var l in links)
                {
                    long otherPd = _repPd.TryGetValue(l, out var op) ? op : pd;
                    if (otherPd != pd) continue;
                    if (seen.Add(l)) queue.Enqueue(l);
                }
        }
    }

    /// <summary>
    /// MAPPED_ITEM(name, mapping_source, mapping_target) instancing a REPRESENTATION_MAP(mapping_origin,
    /// mapped_representation): a child node placed by target × origin^-1 that holds the mapped representation's solids
    /// (and nested mapped items, at most 32 levels). The translation is scaled to mm with the parent's unit.
    /// </summary>
    private void AddMapped(StepEntity mi, NodeSpec parent, double parentScale, HashSet<long> visitedReps, int depth)
    {
        var map = _f.Get(mi.Arg(1));
        if (map == null || !map.Is("REPRESENTATION_MAP")) return;
        var mappedRep = _f.Get(map.Arg(1));
        if (mappedRep == null) return;
        var m = PlacementMatrix(mi.Arg(2)) * PlacementMatrix(map.Arg(0)).Inverse();
        if (Math.Abs(parentScale - 1) > 1e-12)
        {
            var t = m.Translation * parentScale;
            m = new Mat4d(m.M00, m.M01, m.M02, t.X, m.M10, m.M11, m.M12, t.Y, m.M20, m.M21, m.M22, t.Z, 0, 0, 0, 1);
        }
        long pd = PdOfRep(mappedRep.Id);
        var child = new NodeSpec { Name = !string.IsNullOrEmpty(mi.Name) ? mi.Name : (pd != 0 ? ProductName(pd) : "Instance"), Transform = m };
        var seen = new HashSet<long>(visitedReps);
        // items of the mapped representation (and anything it maps in turn)
        double scale = UnitsOfRep(mappedRep).LengthToMm;
        foreach (var iv in mappedRep.Arg(1).AsList())
        {
            var item = _f.Get(iv);
            if (item == null) continue;
            if (SolidTessellator.IsSolidEntity(item)) child.Solids.Add((new SolidRef(item.Id, scale), pd != 0 ? ProductName(pd) : ""));
            else if (item.Is("MAPPED_ITEM") && depth < 32) AddMapped(item, child, scale, seen, depth + 1);
        }
        if (child.Solids.Count > 0 || child.Children.Count > 0) parent.Children.Add(child);
    }

    /// <summary>
    /// Node of a product definition: its own solids, then one child per assembly occurrence (at most 64 levels; a child
    /// that is already on the path, a cycle, is skipped with a warning).
    /// </summary>
    private NodeSpec BuildNode(long pd, string name, Mat4d transform, HashSet<long> path, int depth)
    {
        var node = new NodeSpec { Name = name, Transform = transform };
        GatherRepItems(pd, node, new HashSet<long>(), 0);
        if (depth < 64 && _children.TryGetValue(pd, out var kids))
        {
            path.Add(pd);
            foreach (var k in kids)
            {
                if (path.Contains(k.ChildPd)) { _warn.Add("Cyclic assembly reference ignored"); continue; }
                var t = _nauoTransform.TryGetValue(k.Id, out var m) ? m : Mat4d.Identity;
                string nm = !string.IsNullOrWhiteSpace(k.Name) ? k.Name : ProductName(k.ChildPd);
                node.Children.Add(BuildNode(k.ChildPd, nm, t, path, depth + 1));
            }
            path.Remove(pd);
        }
        return node;
    }

    private static bool HasContent(NodeSpec n) => n.Solids.Count > 0 || n.Children.Any(HasContent);

    /// <summary>
    /// Roots: product definitions with shapes or children that are never used
    /// as a child. Roots without solids anywhere below them are dropped.
    /// </summary>
    private List<NodeSpec> BuildTree(out bool structured)
    {
        var roots = new List<NodeSpec>();
        var allPds = new HashSet<long>();
        foreach (var k in _pdReps.Keys) allPds.Add(k);
        foreach (var k in _children.Keys) allPds.Add(k);
        structured = allPds.Count > 0;
        foreach (var pd in allPds.OrderBy(x => x))
        {
            if (_childPds.Contains(pd)) continue;
            var n = BuildNode(pd, ProductName(pd), Mat4d.Identity, new HashSet<long>(), 0);
            if (HasContent(n)) roots.Add(n);
        }
        return roots;
    }
}
