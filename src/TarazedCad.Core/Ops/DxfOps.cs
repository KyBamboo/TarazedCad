using TarazedCad.Core.Data;
using TarazedCad.Core.Features;
using TarazedCad.Core.IO;
using TarazedCad.Core.Rna;
using TarazedCad.Dxf;
using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Sketching;

namespace TarazedCad.Core.Ops;

/// <summary>
/// Imports a DXF drawing as sketch geometry: into the active sketch, or into a new sketch on the given plane (XY, XZ, YZ,
/// a construction plane) or the selected plane / planar face.
/// </summary>
[Operator("sketch.import_dxf", "Import DXF...", Description = "Import a DXF drawing (R12–R2018) as sketch curves: into the active sketch, or a new sketch on a plane or planar face.", Icon = "dxf_import")]
public sealed class ImportDxfOp : Operator
{
    [Prop("File Path", Subtype = PropSubtype.FilePath)] public string FilePath { get; set; } = "";
    [Prop("Plane", Description = "XY, XZ, YZ or a construction plane id; empty = active sketch, else the selected plane/face, else XY.")] public string Plane { get; set; } = "";
    [Prop("Units", Description = "auto (from the file: $INSUNITS, else $MEASUREMENT, else mm) or mm, cm, m, in, ft, mil, um.")] public string Units { get; set; } = "auto";
    [Prop("Layers", Description = "Layers to import, comma-separated; * and ? wildcards; -NAME excludes. Empty = all visible layers.")] public string Layers { get; set; } = "";
    [Prop("Hidden Layers", Description = "Also import layers that are off or frozen.")] public bool HiddenLayers { get; set; }
    [Prop("Construction Layers", Description = "Layers (wildcards) imported as construction geometry, e.g. CENTER*, DIM*.")] public string ConstructionLayers { get; set; } = "";
    [Prop("Anchor", Description = "Point of the drawing placed at X, Y: the file origin, the bounding-box corner or its centre.")] public DxfAnchor Anchor { get; set; } = DxfAnchor.File;
    [Prop("X", Subtype = PropSubtype.Distance)] public double X { get; set; }
    [Prop("Y", Subtype = PropSubtype.Distance)] public double Y { get; set; }
    [Prop("Rotation", Description = "Degrees, counter-clockwise about the anchor.")] public double Rotation { get; set; }
    [Prop("Scale", Min = 1e-9)] public double Scale { get; set; } = 1;
    [Prop("Join Tolerance", Subtype = PropSubtype.Distance, Min = 0, Description = "Curve ends closer than this (mm, file scale) are joined so profiles close.")] public double JoinTolerance { get; set; } = 0.01;
    [Prop("Join", Description = "Merge: joined ends share a point. Constrain: separate points tied by coincident constraints (small files).")] public SketchJoinMode Join { get; set; } = SketchJoinMode.Merge;
    [Prop("Points", Description = "Import DXF POINT entities as sketch points.")] public bool Points { get; set; } = true;
    [Prop("Remove Duplicates")] public bool RemoveDuplicates { get; set; } = true;

    /// <summary>Summary of the last run (also reported to the status bar).</summary>
    public string LastReport { get; private set; } = "";
    /// <summary>Sketch the geometry went into.</summary>
    public string? SketchId { get; private set; }

    public override OpStatus Invoke(OpContext ctx, OpEvent? ev)
    {
        if (string.IsNullOrEmpty(FilePath))
        {
            var p = ctx.Ui?.PickFile("Import DXF", false, new[] { ("DXF drawing", "*.dxf") });
            if (p == null) return OpStatus.Cancelled;
            FilePath = p;
        }
        return Execute(ctx);
    }

    /// <summary>The operator's arguments as reader settings (offsets in mm, rotation in degrees).</summary>
    public DxfImportSettings Settings() => new()
    {
        Units = Units, Layers = Layers, IncludeHiddenLayers = HiddenLayers, ConstructionLayers = ConstructionLayers, Anchor = Anchor,
        OffsetX = X, OffsetY = Y, RotationDeg = Rotation, Scale = Scale, JoinTolerance = JoinTolerance, Join = Join,
        ImportPoints = Points, RemoveDuplicates = RemoveDuplicates,
    };

    public override OpStatus Execute(OpContext ctx)
    {
        if (string.IsNullOrEmpty(FilePath)) return Fail(ctx, "No file path.");
        if (!File.Exists(FilePath)) return Fail(ctx, $"File not found: {FilePath}");
        var name = Path.GetFileName(FilePath);
        var settings = Settings();
        DxfDrawing drawing;
        try { drawing = DxfExchange.Read(FilePath, settings); }
        catch (Exception e) when (e is DxfFormatException or ArgumentException or IOException)
        {
            return Fail(ctx, $"Cannot read {name}: {e.Message}");
        }
        if (drawing.Curves.Count == 0 && drawing.Points.Count == 0)
        {
            var layers = drawing.Layers.Where(l => l.EntityCount > 0).Select(l => $"{l.Name} ({l.EntityCount})");
            return Fail(ctx, $"{name} has no importable geometry{(string.IsNullOrEmpty(Layers) ? "" : $" on layers '{Layers}'")}. Layers: {string.Join(", ", layers)}.");
        }
        var s = ctx.Session;
        DxfImportReport report;
        // Into the sketch being edited (coordinates are that sketch's 2D frame), or into a new sketch feature on the
        // chosen plane. A new sketch is solved before insertion and removed again if it cannot be evaluated there.
        if (s.ActiveSketch is { } active)
        {
            report = DxfExchange.AddToSketch(active.Model, drawing, settings);
            SketchId = active.Id;
            SketchEditing.Solve(s, active);
            s.Recompute();
        }
        else
        {
            var plane = ResolvePlane(ctx, out var error);
            if (plane == null) return Fail(ctx, error!);
            var f = new SketchFeature { Plane = plane, Name = UniqueName(ctx.Doc, Path.GetFileNameWithoutExtension(FilePath)) };
            report = DxfExchange.AddToSketch(f.Model, drawing, settings);
            f.Model.Solve();
            ctx.Doc.InsertFeature(f);
            s.Recompute();
            if (f.Health == FeatureHealth.Error) { ctx.Doc.RemoveFeature(f.Id); s.Recompute(); return Fail(ctx, f.HealthMessage ?? "Cannot sketch there."); }
            SketchId = f.Id;
        }
        // Closed regions found in the evaluated sketch: the user's check that the outline joined up.
        int profiles = s.State.Sketches.TryGetValue(SketchId!, out var ev) ? ev.Regions.Count : 0;
        LastReport = $"{report.Summary(name)}; {profiles} profile(s). Layers: {report.LayerSummary()}";
        ctx.Report(ReportLevel.Info, LastReport);
        foreach (var w in drawing.Warnings.Take(3)) ctx.Report(ReportLevel.Warning, $"{name}: {w}");
        if (report.Result.OpenEnds > 0 && profiles == 0)
            ctx.Report(ReportLevel.Warning, $"{name}: {report.Result.OpenEnds} curve end(s) are not connected; raise Join Tolerance if the outline should be closed.");
        return OpStatus.Finished;
    }

    private PlaneRef? ResolvePlane(OpContext ctx, out string? error)
    {
        error = null;
        switch (Plane.Trim().ToUpperInvariant())
        {
            case "XY": return PlaneRef.XY;
            case "XZ": return PlaneRef.XZ;
            case "YZ": return PlaneRef.YZ;
            case "":
                {
                    var sel = ctx.Selection.Items.LastOrDefault(i => i.Kind is SelKind.Face or SelKind.ConstructionPlane or SelKind.OriginPlane);
                    return sel?.Kind switch
                    {
                        SelKind.Face when sel.Topo != null => PlaneRef.OfFace(sel.Key, sel.Topo.Value, CreateSketchOp.FaceNote(ctx.Session, sel.Key, sel.Index)),
                        SelKind.ConstructionPlane => PlaneRef.OfConstruction(sel.Key),
                        SelKind.OriginPlane => sel.Key switch { "XZ" => PlaneRef.XZ, "YZ" => PlaneRef.YZ, _ => PlaneRef.XY },
                        _ => PlaneRef.XY,
                    };
                }
            default:
                if (ctx.Doc.FindFeature(Plane) is ConstructionPlaneFeature) return PlaneRef.OfConstruction(Plane);
                error = $"Unknown plane '{Plane}' (use XY, XZ, YZ or a construction plane id).";
                return null;
        }
    }

    private static string UniqueName(Document doc, string stem)
    {
        if (string.IsNullOrWhiteSpace(stem)) stem = "DXF";
        var name = stem; int k = 2;
        while (doc.Features.Any(f => f.Name == name)) name = $"{stem} {k++}";
        return name;
    }

    public override string UndoLabel => $"Import {Path.GetFileName(FilePath)}";
}

/// <summary>
/// Exports a sketch (all or non-construction curves) or selected planar faces (outline and holes in the face's own 2D
/// frame) as DXF for laser/waterjet cutting and CAD exchange.
/// </summary>
[Operator("export.dxf", "Export DXF...", Description = "Export a sketch, or selected planar faces (outline + holes), to DXF.", Icon = "dxf_export", Flags = OpFlags.Register)]
public sealed class ExportDxfOp : Operator
{
    [Prop("File Path", Subtype = PropSubtype.FilePath)] public string FilePath { get; set; } = "";
    [Prop("Source", Description = "auto: selected planar faces if any, else the active/selected sketch.")] public DxfExportSource Source { get; set; } = DxfExportSource.Auto;
    [Prop("Sketch", Description = "Sketch name or id (default: active or selected sketch).")] public string Sketch { get; set; } = "";
    [Prop("Units", Description = "mm, cm, m, in, ft, mil, um.")] public string Units { get; set; } = "mm";
    [Prop("Version", Description = "R2000 (default, widest support) or R12 (legacy CAM: splines/ellipses become polylines).")] public DxfVersion Version { get; set; } = DxfVersion.R2000;
    [Prop("Layer")] public string Layer { get; set; } = "0";
    [Prop("Hole Layer", Description = "Faces: layer for inner loops; empty = same as Layer.")] public string HoleLayer { get; set; } = "";
    [Prop("Construction", Description = "Sketches: include construction curves (dashed, own layer).")] public bool Construction { get; set; }
    [Prop("Construction Layer")] public string ConstructionLayer { get; set; } = "CONSTRUCTION";
    [Prop("Points", Description = "Sketches: free sketch points as DXF POINTs.")] public bool Points { get; set; }
    [Prop("Point Layer")] public string PointLayer { get; set; } = "POINTS";
    [Prop("Mirror")] public DxfMirror Mirror { get; set; } = DxfMirror.None;
    [Prop("Polylines", Description = "Chain touching lines and arcs into polylines with bulges (exact).")] public bool Polylines { get; set; }
    [Prop("Spline Fit Points", Description = "Also store fit points of fit-point splines (control points always define the curve).")] public bool SplineFitPoints { get; set; }
    [Prop("Face Anchor", Description = "Faces: corner of each face at the origin (laid out side by side) or the face plane's own frame.")] public DxfFaceAnchor FaceAnchor { get; set; } = DxfFaceAnchor.Corner;

    public string LastReport { get; private set; } = "";

    public override OpStatus Invoke(OpContext ctx, OpEvent? ev)
    {
        if (string.IsNullOrEmpty(FilePath))
        {
            var p = ctx.Ui?.PickFile("Export DXF", true, new[] { ("DXF drawing", "*.dxf") }, ctx.Doc.Name + ".dxf");
            if (p == null) return OpStatus.Cancelled;
            FilePath = p;
        }
        return Execute(ctx);
    }

    public DxfExportSettings Settings() => new()
    {
        Version = Version, Units = DxfUnits.Parse(Units) ?? DxfUnit.Millimeters, Layer = Layer, HoleLayer = HoleLayer,
        IncludeConstruction = Construction, ConstructionLayer = ConstructionLayer, IncludePoints = Points, PointLayer = PointLayer,
        Mirror = Mirror, Polylines = Polylines, SplineFitPoints = SplineFitPoints, FaceAnchor = FaceAnchor,
    };

    public override OpStatus Execute(OpContext ctx)
    {
        if (string.IsNullOrEmpty(FilePath)) return Fail(ctx, "No file path.");
        var settings = Settings();
        var s = ctx.Session;
        var faces = ctx.Selection.OfKind(SelKind.Face).Where(f => f.Topo != null).ToList();
        DxfWriter w;
        string what;
        if (Source == DxfExportSource.Faces || (Source == DxfExportSource.Auto && faces.Count > 0 && string.IsNullOrEmpty(Sketch)))
        {
            if (faces.Count == 0) return Fail(ctx, "Select planar faces to export.");
            var profiles = new List<PlanarProfile>();
            foreach (var f in faces)
            {
                var body = s.State.Body(f.Key);
                if (body == null) return Fail(ctx, "The selected face's body no longer exists.");
                if (body.Shape == null) return Fail(ctx, "Reference (mesh) bodies have no exact faces; convert the body first.");
                // The face's boundary loops as 2D curves in the face plane. The mesh kernel returns boundaries as
                // polylines; RecoverArcs turns runs it knows lie on a circular edge back into exact arcs and circles.
                // CanonicalFrame re-expresses the profile in one fixed 2D frame per face plane, so both kernels
                // export the same coordinates.
                PlanarProfile p;
                try { p = s.Kernel.FaceProfile(body.Shape, f.Index); }
                catch (KernelException e) { return Fail(ctx, $"Face {f.Index}: {e.Message}"); }
                if ((s.Kernel.Capabilities & KernelCaps.ExactBrep) == 0)
                    p = DxfExchange.RecoverArcs(p, body.Mesh(s.Kernel, s.Evaluator.Tessellation), f.Index);
                profiles.Add(DxfExchange.CanonicalFrame(p));
            }
            w = DxfExchange.ExportFaces(profiles, settings);
            what = $"{profiles.Count} face(s)";
        }
        else
        {
            var sk = FindSketch(ctx);
            if (sk == null) return Fail(ctx, string.IsNullOrEmpty(Sketch) ? "Select a sketch (or planar faces) to export." : $"Sketch '{Sketch}' not found.");
            // The evaluated sketch is solved with current parameter values.
            var model = s.ActiveSketchId != sk.Id && s.State.Sketches.TryGetValue(sk.Id, out var ev) ? ev.Model : sk.Model;
            w = DxfExchange.ExportSketch(model, settings);
            what = $"sketch {sk.Name}";
        }
        if (w.EntityCount == 0) return Fail(ctx, $"Nothing to export in {what}.");
        try { w.Save(FilePath); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Fail(ctx, $"Cannot write {FilePath}: {e.Message}"); }
        LastReport = $"Exported {w.EntityCount} entities ({what}) to {Path.GetFileName(FilePath)} (DXF {Version}, {DxfUnits.Symbol(settings.Units)}).";
        ctx.Report(ReportLevel.Info, LastReport);
        return OpStatus.Finished;
    }

    private SketchFeature? FindSketch(OpContext ctx)
    {
        var doc = ctx.Doc;
        if (!string.IsNullOrEmpty(Sketch))
            return doc.FindFeature<SketchFeature>(Sketch) ?? doc.Features.OfType<SketchFeature>().FirstOrDefault(f => f.Name == Sketch);
        if (ctx.Session.ActiveSketch is { } a) return a;
        // Most recently selected first: anything belonging to a sketch (the sketch, a profile, a curve or point,
        // or the sketch's timeline entry) picks that sketch.
        foreach (var it in Enumerable.Reverse(ctx.Selection.Items))
            if (it.Kind is SelKind.Sketch or SelKind.Profile or SelKind.SketchCurve or SelKind.SketchPoint or SelKind.Feature
                && doc.FindFeature<SketchFeature>(it.Key) is { } f) return f;
        var all = doc.Features.OfType<SketchFeature>().ToList();
        return all.Count == 1 ? all[0] : null;
    }
}

public enum DxfExportSource { Auto, Sketch, Faces }
