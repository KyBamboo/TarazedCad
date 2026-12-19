using System.Globalization;
using TarazedCad.Core.Data;
using TarazedCad.Core.Eval;
using TarazedCad.Core.Features;
using TarazedCad.Core.RenderBridge;
using TarazedCad.Core.Rna;
using TarazedCad.Core.Session;
using TarazedCad.Geometry;
using TarazedCad.Mathematics;
using TarazedCad.Rendering;

namespace TarazedCad.Core.Ops;

// ============================== configurations (design variants) ==============================
//
// ops.config.add(name="Small", part_number="DESK-1200", description="1200 x 600 mm")
// ops.config.add_column(kind="parameter", target="W")
// ops.config.add_column(kind="suppression", target="Drawer")
// ops.config.add_column(kind="property", target="Top", property="type")
// ops.config.set_cell(config="Small", column="W", value="1200 mm")
// ops.config.activate(config="Small")
// ops.config.export_all(pattern="{name}_{partnumber}.step")

// A configuration table works like a spreadsheet: rows are variants, columns are the items that vary, cells hold a
// variant's value for that item (empty = same as the base design). Activating a row writes its values into the
// document, so everything downstream (viewport, exports, drawings) simply sees that variant.

/// <summary>Shared checks and helpers of the config.* operators.</summary>
public abstract class ConfigOperator : Operator
{
    // Not while a feature dialog or sketch is open: switching variants rewrites document values those editors hold.
    public override bool Poll(OpContext ctx)
    {
        if (ctx.Session.ActiveEdit != null) { PollMessage = "Finish the feature command first."; return false; }
        if (ctx.Session.ActiveSketchId != null) { PollMessage = "Finish the sketch first."; return false; }
        return true;
    }

    protected static ConfigurationTable RequireTable(OpContext ctx) =>
        ctx.Doc.Configurations ?? throw new ConfigException("The design has no configurations yet (ops.config.add).");

    /// <summary>Finds a configuration by name or id; null = the base design ("Default" or empty).</summary>
    protected static ConfigRow? ResolveRow(OpContext ctx, string text, bool allowBase = true)
    {
        var t = ConfigEngine.Table(ctx.Doc);
        if (t.IsBase(text))
        {
            if (!allowBase) throw new ConfigException($"\"{t.BaseName}\" is the base design; name a configuration.");
            return null;
        }
        return t.FindRow(text) ?? throw new ConfigException($"No configuration '{text}'. Configurations: {string.Join(", ", t.Rows.Select(r => r.Name).Prepend(t.BaseName))}.");
    }

    protected static ConfigColumn ResolveColumn(OpContext ctx, string text) =>
        ConfigEngine.ResolveColumn(ctx.Doc, text, ctx.Session.State)
        ?? throw new ConfigException($"No column '{text}'. Columns: {string.Join(", ", ConfigEngine.AllColumns(RequireTable(ctx)).Select(c => ConfigEngine.Key(ctx.Doc, c, ctx.Session.State)))}.");

    /// <summary>Reports text and logs it so the console shows it (Info reports are not journaled otherwise).</summary>
    protected static void Print(OpContext ctx, string text)
    {
        ctx.Session.Journal.Add(new JournalEntry { Time = DateTime.Now, Operator = "report", Label = "Info", Status = "Info", Message = text });
        ctx.Session.Ui?.Report(ReportLevel.Info, text.Split('\n')[0]);
    }

    /// <summary>Warns about features that fail with the active configuration.</summary>
    protected static void ReportFailures(OpContext ctx)
    {
        var failed = ctx.Doc.Features.Where(f => f.Health == FeatureHealth.Error).ToList();
        if (failed.Count > 0)
            ctx.Report(ReportLevel.Warning, $"Configuration \"{ConfigEngine.Table(ctx.Doc).ActiveName}\": {string.Join("; ", failed.Select(f => $"{f.Name} failed: {f.HealthMessage}"))}");
    }

    /// <summary>Runs the body, turning configuration errors into a failed (cancelled) call.</summary>
    protected static OpStatus Run(OpContext ctx, Func<OpStatus> body)
    {
        try { return body(); }
        catch (ConfigException e) { return Fail(ctx, e.Message); }
    }
}

[Operator("config.add", "Add Configuration", Description = "Add a design variant to the configuration table.", Icon = "config")]
public sealed class ConfigAddOp : ConfigOperator
{
    [Prop("Name")] public string Name { get; set; } = "";
    [Prop("Description")] public string Description { get; set; } = "";
    [Prop("Part Number")] public string PartNumber { get; set; } = "";
    [Prop("Copy From", Description = "Start with the cells of this configuration.")] public string CopyFrom { get; set; } = "";
    [Prop("Activate", Description = "Make the new configuration active.")] public bool Activate { get; set; }

    public override OpStatus Execute(OpContext ctx) => Run(ctx, () =>
    {
        var copy = CopyFrom.Trim().Length > 0 ? ResolveRow(ctx, CopyFrom) : null;
        var row = ConfigEngine.AddRow(ctx.Doc, Name, Description.Trim(), PartNumber.Trim(), copy);
        // The engine trims the name and invents one when it is empty; keep it for the undo label and journal.
        Name = row.Name;
        if (Activate) { ConfigEngine.Activate(ctx.Doc, row); ctx.Session.Recompute(); ReportFailures(ctx); }
        else ctx.Session.Ui?.Redraw();
        return OpStatus.Finished;
    });

    public override string UndoLabel => $"Add Configuration {Name}";
}

[Operator("config.remove", "Remove Configuration", Description = "Delete a configuration (the base design stays).", Icon = "delete")]
public sealed class ConfigRemoveOp : ConfigOperator
{
    [Prop("Configuration")] public string Config { get; set; } = "";

    public override OpStatus Execute(OpContext ctx) => Run(ctx, () =>
    {
        var row = ResolveRow(ctx, Config, allowBase: false)!;
        var wasActive = ConfigEngine.Table(ctx.Doc).ActiveRow == row;
        ConfigEngine.RemoveRow(ctx.Doc, row);
        if (wasActive) ctx.Session.Recompute(); else ctx.Session.Ui?.Redraw();
        return OpStatus.Finished;
    });

    public override string UndoLabel => $"Remove Configuration {Config}";
}

[Operator("config.rename", "Rename Configuration", Icon = "rename")]
public sealed class ConfigRenameOp : ConfigOperator
{
    [Prop("Configuration", Description = "Configuration to rename (\"Default\" renames the base design's row).")] public string Config { get; set; } = "";
    [Prop("New Name")] public string NewName { get; set; } = "";

    public override OpStatus Execute(OpContext ctx) => Run(ctx, () =>
    {
        var row = ResolveRow(ctx, Config);
        ConfigEngine.RenameRow(ctx.Doc, row, NewName);
        ctx.Session.Ui?.Redraw();
        return OpStatus.Finished;
    });

    public override string UndoLabel => $"Rename Configuration {Config}";
}

[Operator("config.add_column", "Add Configuration Column",
    Description = "Make an item vary between configurations: parameter (user or model, e.g. d3), suppression (feature), property (feature + property, e.g. hole type), appearance or visibility (body), document (property key).",
    Icon = "config")]
public sealed class ConfigAddColumnOp : ConfigOperator
{
    /// <summary>parameter, suppression, property, appearance, visibility or document.</summary>
    [Prop("Kind", Description = "parameter | suppression | property | appearance | visibility | document")] public string Kind { get; set; } = "parameter";
    [Prop("Target", Description = "Parameter name, feature name, body or component name, or document property key.")] public string Target { get; set; } = "";
    [Prop("Property", Description = "Feature property (kind=property), e.g. type, flip, extent.")] public string Property { get; set; } = "";
    [Prop("Label", Description = "Column header (optional).")] public string Label { get; set; } = "";

    public string? CreatedColumnId { get; private set; }

    public static ConfigColumnKind ParseKind(string s) => s.Trim().ToLowerInvariant().Replace("_", "").Replace(" ", "") switch
    {
        "parameter" or "param" or "userparameter" or "modelparameter" or "value" => ConfigColumnKind.Parameter,
        "suppression" or "suppress" or "suppressed" => ConfigColumnKind.Suppression,
        "property" or "featureproperty" or "prop" or "option" => ConfigColumnKind.FeatureProperty,
        "appearance" or "material" => ConfigColumnKind.Appearance,
        "visibility" or "visible" or "show" => ConfigColumnKind.Visibility,
        "document" or "documentproperty" or "doc" or "metadata" => ConfigColumnKind.DocumentProperty,
        _ => throw new ConfigException($"Unknown column kind '{s}' (parameter, suppression, property, appearance, visibility, document)."),
    };

    public override OpStatus Execute(OpContext ctx) => Run(ctx, () =>
    {
        var kind = ParseKind(Kind);
        var target = Target;
        // Appearance and visibility columns target a body or component, which may be given by its display name.
        if (kind is ConfigColumnKind.Appearance or ConfigColumnKind.Visibility) target = SelectItemOp.ResolveKey(ctx, Target);
        var col = ConfigEngine.AddColumn(ctx.Doc, kind, target, Property, Label, ctx.Session.State);
        CreatedColumnId = col.Id;
        ctx.Session.Recompute(); // a sketch dimension may have been given its value as text
        return OpStatus.Finished;
    });

    public override string UndoLabel => $"Add Configuration Column {Target}";
}

[Operator("config.remove_column", "Remove Configuration Column", Description = "Stop varying an item: its cells are dropped and every configuration uses the base design's value.", Icon = "delete")]
public sealed class ConfigRemoveColumnOp : ConfigOperator
{
    [Prop("Column")] public string Column { get; set; } = "";

    public override OpStatus Execute(OpContext ctx) => Run(ctx, () =>
    {
        var col = ResolveColumn(ctx, Column);
        if (col.IsBuiltIn) throw new ConfigException("Part number and description are built into every configuration.");
        ConfigEngine.RemoveColumn(ctx.Doc, col);
        ctx.Session.Recompute();
        return OpStatus.Finished;
    });

    public override string UndoLabel => $"Remove Configuration Column {Column}";
}

[Operator("config.set_cell", "Set Configuration Value",
    Description = "Set a configuration's value for a column (expression, suppressed/unsuppressed, choice, material, visible/hidden); empty = inherit the base design. config=\"Default\" changes the base design.",
    Icon = "config")]
public sealed class ConfigSetCellOp : ConfigOperator
{
    [Prop("Configuration")] public string Config { get; set; } = "";
    [Prop("Column")] public string Column { get; set; } = "";
    [Prop("Value")] public string Value { get; set; } = "";

    public override OpStatus Execute(OpContext ctx) => Run(ctx, () =>
    {
        var doc = ctx.Doc;
        var t = RequireTable(ctx);
        // row == null means the base design ("Default"): its value lives in the document itself, not in a cell.
        // The previous value is kept so a refused edit can be put back.
        var row = ResolveRow(ctx, Config);
        var col = ResolveColumn(ctx, Column);
        var before = row != null ? ConfigEngine.Cell(row, col) : ConfigEngine.BaseText(doc, col);
        var stored = ConfigEngine.SetCell(doc, row, col, Value);
        if (col.Kind == ConfigColumnKind.Parameter && stored != null)
        {
            // Unit-aware check of the expression in that configuration's context; cycles are refused like param.set.
            var variant = ConfigEngine.Variant(doc, row);
            var entry = ParameterTable.Build(variant).Find(col.Target);
            if (entry?.Error is { } err)
            {
                if (err.StartsWith("Circular", StringComparison.Ordinal))
                {
                    ConfigEngine.SetCell(doc, row, col, before);
                    throw new ConfigException($"'{Value}' would make {col.Target} depend on itself.");
                }
                ctx.Report(ReportLevel.Warning, $"{row?.Name ?? t.BaseName}: {col.Target} = {stored}: {err}");
            }
        }
        // Only an edit of what is currently shown (the active row, or the base design) needs a recompute.
        if (row == null || row == t.ActiveRow) { ctx.Session.Recompute(); ReportFailures(ctx); }
        else ctx.Session.Ui?.Redraw();
        return OpStatus.Finished;
    });

    public override string UndoLabel => $"{Config}: {Column} = {(Value.Length == 0 ? "(inherit)" : Value)}";
}

[Operator("config.activate", "Activate Configuration", Description = "Switch the design to a configuration (\"Default\" = the base design). Undoable.", Icon = "config")]
public sealed class ConfigActivateOp : ConfigOperator
{
    [Prop("Configuration")] public string Config { get; set; } = "";

    private string _label = "";

    public override OpStatus Execute(OpContext ctx) => Run(ctx, () =>
    {
        var row = ResolveRow(ctx, Config);
        var t = ConfigEngine.Table(ctx.Doc);
        _label = row?.Name ?? t.BaseName;
        if (t.ActiveRow == row) return OpStatus.Cancelled; // already active: no undo step
        var issues = ConfigEngine.Activate(ctx.Doc, row);
        ctx.Session.Recompute();
        foreach (var (colId, msg) in issues) ctx.Report(ReportLevel.Warning, $"{_label}: {msg}");
        ReportFailures(ctx);
        ctx.Session.Ui?.Report(ReportLevel.Info, $"Configuration \"{_label}\" active ({ctx.Session.Result?.TotalMilliseconds:F0} ms, {ctx.Session.Result?.Recomputed} recomputed).");
        return OpStatus.Finished;
    });

    public override string UndoLabel => $"Configuration: {_label}";
}

[Operator("config.list", "List Configurations", Description = "Print the configuration table (check=True also evaluates every configuration).", Icon = "config", Flags = OpFlags.Register)]
public sealed class ConfigListOp : ConfigOperator
{
    [Prop("Check", Description = "Evaluate every configuration and show failures, body counts and volumes.")] public bool Check { get; set; }
    public string LastReport { get; private set; } = "";
    public override bool Poll(OpContext ctx) => true;

    public override OpStatus Execute(OpContext ctx)
    {
        var checks = Check && ctx.Doc.Configurations != null ? ConfigEngine.CheckAll(ctx.Session.Evaluator, ctx.Doc) : null;
        LastReport = ConfigEngine.Describe(ctx.Doc, ctx.Session.State, checks);
        Print(ctx, LastReport);
        return OpStatus.Finished;
    }
}

[Operator("config.validate", "Check Configurations", Description = "Evaluate every configuration and report which configuration and feature fail (errors fail --strict runs).", Icon = "inspect", Flags = OpFlags.Register)]
public sealed class ConfigValidateOp : ConfigOperator
{
    public List<ConfigCheck> Results { get; private set; } = new();
    public override bool Poll(OpContext ctx) => true;

    public override OpStatus Execute(OpContext ctx)
    {
        if (ctx.Doc.Configurations == null) return Fail(ctx, "The design has no configurations.");
        Results = ConfigEngine.CheckAll(ctx.Session.Evaluator, ctx.Doc);
        Print(ctx, string.Join('\n', Results.Select(r => $"{r.Name}: {(r.Ok ? "" : "FAILED: ")}{r.Summary()}")));
        foreach (var r in Results.Where(r => !r.Ok)) ctx.Report(ReportLevel.Error, $"Configuration \"{r.Name}\": {r.Summary()}");
        return OpStatus.Finished;
    }
}

/// <summary>Batch export formats: model files, a sketch DXF, a render, or the drawing (PDF, or DXF with every sheet side by side).</summary>
public enum ConfigExportFormat { Auto, Step, Stl, Obj, Dxf, Png, DrawingPdf, DrawingDxf }

[Operator("config.export_all", "Export Configurations...",
    Description = "Export every (or the listed) configuration to STEP, STL, OBJ, DXF (a sketch), a PNG render or its drawing (PDF / DXF, each with that configuration's part number in the title block), named by a pattern such as {name}_{partnumber}.step.",
    Icon = "export", Flags = OpFlags.Register)]
public sealed class ConfigExportAllOp : ConfigOperator
{
    [Prop("Pattern", Description = "File name pattern: {name} {partnumber} {description} {index} {design}; the extension picks the format.")] public string Pattern { get; set; } = "{name}_{partnumber}.step";
    [Prop("Format", Description = "Auto = from the pattern's extension (STEP if none).")] public ConfigExportFormat Format { get; set; } = ConfigExportFormat.Auto;
    [Prop("Folder", Subtype = PropSubtype.FilePath, Description = "Output folder (created); empty = the current folder.")] public string Folder { get; set; } = "";
    [Prop("Configurations", Description = "Comma-separated names; empty = every configuration. \"Default\" adds the base design.")] public string Configs { get; set; } = "";
    [Prop("Sketch", Description = "DXF: sketch to export in each configuration (default: the selected planar faces, re-found in each configuration).")] public string Sketch { get; set; } = "";
    [Prop("Refinement", Description = "STL/OBJ mesh deviation in mm.", Min = 0.001, Max = 10)] public double Deviation { get; set; } = 0.02;
    [Prop("Width", Min = 16, Max = 8192, Subtype = PropSubtype.Pixel)] public int Width { get; set; } = 800;
    [Prop("Height", Min = 16, Max = 8192, Subtype = PropSubtype.Pixel)] public int Height { get; set; } = 500;
    [Prop("Samples", Min = 1, Max = 100000, Description = "PNG: path-tracing samples per pixel.")] public int Samples { get; set; } = 48;
    [Prop("View", Description = "PNG: iso, left-iso, front, top, right.")] public string View { get; set; } = "iso";

    /// <summary>Files written by the last call, in order.</summary>
    public List<string> Written { get; } = new();

    public static ConfigExportFormat FormatOf(string pattern, ConfigExportFormat format)
    {
        if (format != ConfigExportFormat.Auto) return format;
        return Path.GetExtension(pattern).ToLowerInvariant() switch
        {
            ".stl" => ConfigExportFormat.Stl, ".obj" => ConfigExportFormat.Obj, ".dxf" => ConfigExportFormat.Dxf, ".png" => ConfigExportFormat.Png,
            ".pdf" => ConfigExportFormat.DrawingPdf,
            _ => ConfigExportFormat.Step,
        };
    }

    public static string Extension(ConfigExportFormat f) => f switch
    {
        ConfigExportFormat.Stl => "stl", ConfigExportFormat.Obj => "obj", ConfigExportFormat.Dxf or ConfigExportFormat.DrawingDxf => "dxf", ConfigExportFormat.Png => "png",
        ConfigExportFormat.DrawingPdf => "pdf", _ => "step",
    };

    public override OpStatus Execute(OpContext ctx) => Run(ctx, () =>
    {
        var s = ctx.Session;
        var doc = ctx.Doc;
        var t = RequireTable(ctx);
        var rows = new List<ConfigRow?>();
        if (Configs.Trim().Length == 0) rows.AddRange(t.Rows);
        else foreach (var name in Configs.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)) rows.Add(ResolveRow(ctx, name));
        if (rows.Count == 0) throw new ConfigException("No configurations to export.");
        var format = FormatOf(Pattern, Format);
        var ext = Extension(format);
        var pattern = Pattern.Trim().Length == 0 ? "{name}_{partnumber}" : Pattern.Trim();
        var known = new[] { ".step", ".stp", ".stl", ".obj", ".dxf", ".png", ".pdf" };
        if (format is ConfigExportFormat.DrawingPdf or ConfigExportFormat.DrawingDxf && doc.Drawing.Sheets.Count == 0) throw new ConfigException("The design has no drawing sheets to export.");
        // An explicit Format wins over the pattern: a known extension that disagrees with it is replaced (".stp" is
        // accepted for STEP). An unknown extension is left alone and the format's extension is added by
        // FormatFileName.
        if (known.Contains(Path.GetExtension(pattern).ToLowerInvariant()) && !Path.GetExtension(pattern).TrimStart('.').Equals(ext, StringComparison.OrdinalIgnoreCase) && !(ext == "step" && Path.GetExtension(pattern) == ".stp"))
            pattern = Path.ChangeExtension(pattern, ext);
        if (Folder.Trim().Length > 0) Directory.CreateDirectory(Folder.Trim());
        // Faces selected for DXF are re-found in each configuration by their reference.
        var faces = ctx.Selection.OfKind(SelKind.Face).Where(f => f.Topo != null).ToList();
        if (format == ConfigExportFormat.Dxf && Sketch.Trim().Length == 0 && faces.Count == 0)
            throw new ConfigException("DXF: name a sketch (sketch=...) or select planar faces.");
        Written.Clear();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int index = 0, failedRows = 0;
        foreach (var row in rows)
        {
            index++;
            var name = ConfigEngine.FormatFileName(pattern, doc, row, index, ext == "step" && Path.GetExtension(pattern) == ".stp" ? "stp" : ext);
            var path = Folder.Trim().Length > 0 ? Path.Combine(Folder.Trim(), name) : name;
            // Two configurations that format to the same file name (e.g. no part numbers) get _2, _3, ... instead of
            // overwriting each other.
            if (!used.Add(Path.GetFullPath(path)))
            {
                var stem = Path.Combine(Path.GetDirectoryName(path) ?? "", Path.GetFileNameWithoutExtension(path));
                int k = 2;
                while (!used.Add(Path.GetFullPath($"{stem}_{k}{Path.GetExtension(path)}"))) k++;
                path = $"{stem}_{k}{Path.GetExtension(path)}";
            }
            var dir = Path.GetDirectoryName(Path.GetFullPath(path));
            if (dir != null) Directory.CreateDirectory(dir);
            var label = row?.Name ?? t.BaseName;
            // Evaluate a copy of the document with this row's values applied and export from it; the design itself,
            // its selection and undo history stay as they are (see CadSession.WithTemporaryDocument).
            var variant = ConfigEngine.Variant(doc, row);
            var st = s.WithTemporaryDocument(variant, () =>
            {
                var failed = s.Doc.Features.Where(f => f.Health == FeatureHealth.Error).ToList();
                if (failed.Count > 0)
                {
                    failedRows++;
                    ctx.Report(ReportLevel.Warning, $"Configuration \"{label}\": {string.Join("; ", failed.Select(f => $"{f.Name} failed: {f.HealthMessage}"))} (exported as computed)");
                }
                return ExportOne(ctx, format, path, faces);
            });
            if (st != OpStatus.Finished) return Fail(ctx, $"Export of configuration \"{label}\" to {Path.GetFileName(path)} failed.");
            Written.Add(path);
        }
        Print(ctx, $"Exported {Written.Count} configuration(s): {string.Join(", ", Written.Select(Path.GetFileName))}" + (failedRows > 0 ? $" ({failedRows} with failing features)" : ""));
        return OpStatus.Finished;
    });

    // Runs the matching single-design export operator directly (Execute, not CadSession.Call), so a batch export is
    // one journal entry rather than one per file.
    private OpStatus ExportOne(OpContext ctx, ConfigExportFormat format, string path, List<SelItem> faces)
    {
        var s = ctx.Session;
        switch (format)
        {
            case ConfigExportFormat.Png:
                RenderPng(s, path);
                return OpStatus.Finished;
            case ConfigExportFormat.DrawingPdf:
                return new DrawingExportPdfOp { FilePath = path }.Execute(ctx);
            case ConfigExportFormat.DrawingDxf:
                return new DrawingExportDxfOp { FilePath = path, Mode = DrawingDxfMode.Combined }.Execute(ctx);
            case ConfigExportFormat.Dxf:
                if (Sketch.Trim().Length == 0)
                {
                    // Re-find each selected face in this configuration's geometry.
                    var items = new List<SelItem>();
                    foreach (var f in faces)
                    {
                        var body = s.State.Body(f.Key);
                        if (body == null) continue;
                        var mesh = body.Mesh(s.Kernel, s.Evaluator.Tessellation);
                        var idx = TopoResolver.Resolve(mesh, f.Topo!.Value);
                        if (idx >= 0) items.Add(new SelItem(SelKind.Face, f.Key, idx, TopoRef.Face(mesh, idx)));
                    }
                    if (items.Count == 0) { ctx.Report(ReportLevel.Error, "The selected faces do not exist in this configuration."); return OpStatus.Cancelled; }
                    ctx.Selection.Set(items.ToArray());
                }
                return new ExportDxfOp { FilePath = path, Sketch = Sketch.Trim() }.Execute(ctx);
            default:
                return new ExportOp { FilePath = path, Deviation = Deviation }.Execute(ctx);
        }
    }

    private void RenderPng(CadSession s, string path)
    {
        // Direction from the model toward the camera (world, Z up; front looks along +Y). Each has a small tilt so
        // no face is seen exactly edge-on; "top" is nudged off vertical so the up vector stays defined.
        var dir = View.Trim().ToLowerInvariant() switch
        {
            "front" => new Vec3d(0, -1, 0.15), "top" => new Vec3d(0.01, -0.01, 1), "right" => new Vec3d(1, 0, 0.15),
            "left-iso" or "iso-left" => new Vec3d(-1, -1.1, 0.75),
            _ => new Vec3d(1, -1.25, 0.85),
        };
        // FrameAll takes the viewing direction (camera → model, hence -dir), a 35° vertical field of view and the
        // image aspect, and frames all visible bodies.
        var cam = RenderService.FrameAll(s, -dir, MathX.Rad(35), Width / (double)Height);
        var scene = RenderService.BuildScene(s, cam);
        var settings = RenderService.Settings(s.Doc.Render);
        settings.Width = Width; settings.Height = Height; settings.SamplesPerPixel = Samples;
        using var tracer = new PathTracer(scene, settings);
        var img = tracer.Render(default);
        img.SavePng(path, settings.Exposure, settings.ToneMapping);
    }

    public override string UndoLabel => "Export Configurations";
}

/// <summary>Formatting helpers shared with the UI.</summary>
public static class ConfigText
{
    public static string Kind(ConfigColumnKind k) => k switch
    {
        ConfigColumnKind.Parameter => "parameter",
        ConfigColumnKind.Suppression => "suppression",
        ConfigColumnKind.FeatureProperty => "property",
        ConfigColumnKind.Appearance => "appearance",
        ConfigColumnKind.Visibility => "visibility",
        _ => "document",
    };
}
