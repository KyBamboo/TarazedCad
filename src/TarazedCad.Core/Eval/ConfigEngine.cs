using System.Diagnostics;
using System.Globalization;
using System.Text;
using TarazedCad.Core.Data;
using TarazedCad.Core.Expressions;
using TarazedCad.Core.Features;
using TarazedCad.Core.Rna;
using TarazedCad.Mathematics;
using TarazedCad.Util;

namespace TarazedCad.Core.Eval;

/// <summary>A configuration-table value or target that cannot be used (reported to the user).</summary>
public sealed class ConfigException : Exception
{
    public ConfigException(string message) : base(message) { }
}

/// <summary>An edit made while a configuration was active that was stored in that configuration's cell.</summary>
public sealed record ConfigCapture(ConfigRow Row, ConfigColumn Column, string Value);

/// <summary>Result of evaluating one configuration (validation, export).</summary>
public sealed class ConfigCheck
{
    public string? RowId { get; init; }
    public string Name { get; init; } = "";
    /// <summary>Features that fail in this configuration.</summary>
    public List<(string FeatureId, string Feature, string Message)> Failures { get; } = new();
    /// <summary>Column id → problem with that column's value in this configuration.</summary>
    public Dictionary<string, string> CellErrors { get; } = new();
    /// <summary>Column id → evaluated value for display ("140 mm").</summary>
    public Dictionary<string, string> Values { get; } = new();
    public int Bodies { get; set; }
    public double Volume { get; set; } = double.NaN;
    public double Milliseconds { get; set; }
    public bool Ok => Failures.Count == 0 && CellErrors.Count == 0;

    public string Summary() => Ok
        ? $"ok · {Bodies} bod{(Bodies == 1 ? "y" : "ies")}" + (double.IsNaN(Volume) ? "" : $" · {Volume.ToString("F1", CultureInfo.InvariantCulture)} mm³")
        : string.Join("; ", Failures.Select(f => $"{f.Feature} failed: {f.Message}").Concat(CellErrors.Select(c => c.Value)));
}

/// <summary>
/// Configurations engine. Applying a configuration writes its cells into the document and keeps the base design's values
/// of every configured item in <see cref="ConfigurationTable.Base"/>; switching puts them back first, so the base design is
/// never lost and switching back reproduces the original document exactly (and therefore hits the evaluator cache, which
/// is keyed by feature content and parameter values).
///
/// Edit rule while a configuration is active: an edit to an item that has a column goes to the active configuration's
/// cell (see <see cref="CaptureEdits"/>, called before every undo step); every other edit changes the base design and
/// therefore all configurations that do not override it.
/// </summary>
public static class ConfigEngine
{
    /// <summary>Cell text for "no value": an empty document or string property.</summary>
    public const string NoneValue = "(none)";
    /// <summary>Appearance cell text for "no material override" (the component's default appearance).</summary>
    public const string DefaultAppearance = "(default)";

    public static readonly ConfigColumn PartNumberColumn = new() { Id = "@PartNumber", Kind = ConfigColumnKind.DocumentProperty, Target = "PartNumber", Label = "Part Number" };
    public static readonly ConfigColumn DescriptionColumn = new() { Id = "@Description", Kind = ConfigColumnKind.DocumentProperty, Target = "Description", Label = "Description" };

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    // ============================== table access ==============================

    /// <summary>The document's table, created on first use.</summary>
    public static ConfigurationTable Table(Document doc) => doc.Configurations ??= new ConfigurationTable();

    /// <summary>Built-in columns (part number, description) followed by the user's columns.</summary>
    public static IEnumerable<ConfigColumn> AllColumns(ConfigurationTable t) => new[] { PartNumberColumn, DescriptionColumn }.Concat(t.Columns);

    public static ConfigColumn? FindColumnById(ConfigurationTable t, string id) => AllColumns(t).FirstOrDefault(c => c.Id == id);

    /// <summary>Cell of a row (null = inherit). Part number and description are row fields.</summary>
    public static string? Cell(ConfigRow row, ConfigColumn c) => c.Id switch
    {
        "@PartNumber" => string.IsNullOrWhiteSpace(row.PartNumber) ? null : row.PartNumber,
        "@Description" => string.IsNullOrWhiteSpace(row.Description) ? null : row.Description,
        _ => row.Cell(c.Id),
    };

    private static void StoreCell(ConfigRow row, ConfigColumn c, string? value)
    {
        value = string.IsNullOrWhiteSpace(value) ? null : value;
        switch (c.Id)
        {
            case "@PartNumber": row.PartNumber = value ?? ""; break;
            case "@Description": row.Description = value ?? ""; break;
            default:
                if (value == null) row.Cells.Remove(c.Id); else row.Cells[c.Id] = value;
                break;
        }
    }

    // ============================== reading and writing the live design ==============================

    /// <summary>Model parameter owner: a feature expression property, or a sketch dimension/text height.</summary>
    /// <remarks>
    /// A feature property has <paramref name="Prop"/> set; a sketch item has <paramref name="Sketch"/> set and
    /// <paramref name="ItemId"/> = the constraint or text id in the sketch.
    /// </remarks>
    private sealed record ModelParam(Feature Feature, RnaProperty? Prop, SketchFeature? Sketch, int ItemId, Expr Expr, UnitKind Kind, string Label);

    private static ModelParam? FindModelParam(Document doc, string name)
    {
        foreach (var f in doc.Features)
        {
            foreach (var p in RnaStruct.For(f.GetType()).Properties)
                if (p.IsExpr && p.Get(f) is Expr e && string.Equals(e.ParamName, name, StringComparison.OrdinalIgnoreCase))
                    return new ModelParam(f, p, null, -1, e, p.UnitKind == UnitKind.None && p.Meta.Subtype == PropSubtype.Count ? UnitKind.Count : p.UnitKind, p.Label);
            if (f is SketchFeature sk)
                foreach (var (id, pname) in sk.DimensionParams)
                    if (string.Equals(pname, name, StringComparison.OrdinalIgnoreCase) && sk.Model.Exists(id))
                    {
                        var x = sk.ExpressionProps().FirstOrDefault(t => string.Equals(t.Expr.ParamName, pname, StringComparison.OrdinalIgnoreCase));
                        if (x.Expr != null) return new ModelParam(f, null, sk, id, x.Expr, x.Kind, x.Label);
                    }
        }
        return null;
    }

    private static UserParameter? FindUserParam(Document doc, string name) =>
        doc.Parameters.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

    private static Feature? FindFeature(Document doc, string idOrName) =>
        doc.FindFeature(idOrName) ?? doc.Features.FirstOrDefault(f => string.Equals(f.Name, idOrName, StringComparison.OrdinalIgnoreCase));

    /// <summary>Property of a feature that a FeatureProperty column may control.</summary>
    public static bool IsConfigurableProperty(RnaProperty p) =>
        p.CanWrite && !p.Meta.Hidden && p.Name != nameof(Feature.Name) && (p.IsEnum || p.IsBool || p.IsString || p.IsNumber);

    /// <summary>Unit of a parameter column (for display and expression checks).</summary>
    public static UnitKind ParameterUnit(Document doc, string name) =>
        FindUserParam(doc, name)?.Unit ?? FindModelParam(doc, name)?.Kind ?? UnitKind.Length;

    /// <summary>
    /// Reads the current value of the item a column controls. Returns false when the target no longer exists (deleted
    /// feature, parameter or body). <paramref name="raw"/> may be null for "not set" (no body override, no metadata key).
    /// </summary>
    public static bool TryRead(Document doc, ConfigColumn c, out string? raw)
    {
        raw = null;
        switch (c.Kind)
        {
            case ConfigColumnKind.Parameter:
                if (FindUserParam(doc, c.Target) is { } up) { raw = up.Expression.Trim(); return true; }
                if (FindModelParam(doc, c.Target) is { } mp) { raw = mp.Expr.Text; return true; }
                return false;
            case ConfigColumnKind.Suppression:
                if (doc.FindFeature(c.Target) is not { } sf) return false;
                raw = sf.Suppressed ? "suppressed" : "unsuppressed";
                return true;
            case ConfigColumnKind.FeatureProperty:
                {
                    if (doc.FindFeature(c.Target) is not { } f || RnaStruct.For(f.GetType()).Find(c.Property ?? "") is not { } p) return false;
                    raw = FormatProperty(p, p.Get(f));
                    return true;
                }
            case ConfigColumnKind.Appearance:
                raw = doc.Bodies.TryGetValue(c.Target, out var am) ? am.Material ?? DefaultAppearance : null;
                return true;
            case ConfigColumnKind.Visibility:
                if (doc.FindComponent(c.Target) is { } comp) { raw = comp.Visible ? "visible" : "hidden"; return true; }
                raw = doc.Bodies.TryGetValue(c.Target, out var vm) ? (vm.Visible ? "visible" : "hidden") : null;
                return true;
            case ConfigColumnKind.DocumentProperty:
                raw = doc.Metadata.TryGetValue(c.Target, out var mv) ? mv : null;
                return true;
        }
        return false;
    }

    /// <summary>Display/compare form of a raw value (fills in what "not set" means for the column kind).</summary>
    public static string Text(ConfigColumn c, string? raw) => c.Kind switch
    {
        ConfigColumnKind.Appearance => raw ?? DefaultAppearance,
        ConfigColumnKind.Visibility => raw ?? "visible",
        ConfigColumnKind.DocumentProperty => string.IsNullOrEmpty(raw) ? NoneValue : raw,
        _ => raw ?? "",
    };

    /// <summary>Writes a canonical value (or a raw base value, null = not set) to the item a column controls.</summary>
    public static void Write(Document doc, ConfigColumn c, string? value)
    {
        switch (c.Kind)
        {
            case ConfigColumnKind.Parameter:
                {
                    var text = string.IsNullOrWhiteSpace(value) ? throw new ConfigException($"{c.Target} needs an expression.") : value.Trim();
                    if (FindUserParam(doc, c.Target) is { } up) { up.Expression = text; return; }
                    var mp = FindModelParam(doc, c.Target) ?? throw new ConfigException($"Parameter '{c.Target}' no longer exists.");
                    // An Expr's text is read-only: a feature property gets a new Expr with the same parameter name; a
                    // sketch item stores its expression text directly (text height or dimension constraint).
                    if (mp.Prop != null) mp.Prop.Info.SetValue(mp.Feature, mp.Expr.WithText(text));
                    else if (mp.Sketch!.Model.TryText(mp.ItemId) is { } st) st.HeightExpression = text;
                    else mp.Sketch.Model.Constraint(mp.ItemId).Expression = text;
                    return;
                }
            case ConfigColumnKind.Suppression:
                {
                    var f = doc.FindFeature(c.Target) ?? throw new ConfigException("The feature no longer exists.");
                    f.Suppressed = ParseSuppression(value ?? "unsuppressed");
                    return;
                }
            case ConfigColumnKind.FeatureProperty:
                {
                    var f = doc.FindFeature(c.Target) ?? throw new ConfigException("The feature no longer exists.");
                    var p = RnaStruct.For(f.GetType()).Find(c.Property ?? "") ?? throw new ConfigException($"{f.Name} has no property '{c.Property}'.");
                    var v = value ?? "";
                    try
                    {
                        if (p.IsString) p.Set(f, v == NoneValue ? "" : v);
                        else if (p.IsBool) p.Set(f, ParseBool(v));
                        else p.Set(f, v);
                    }
                    catch (Exception e) when (e is ArgumentException or FormatException or InvalidCastException or OverflowException or ExpressionException)
                    {
                        throw new ConfigException($"{f.Name}.{p.Label}: '{v}' is not a valid value ({e.Message})");
                    }
                    return;
                }
            case ConfigColumnKind.Appearance:
                {
                    if (value == null)
                    {
                        // Base had no override entry: remove ours if nothing else is stored in it.
                        if (doc.Bodies.TryGetValue(c.Target, out var m)) { m.Material = null; if (IsDefaultMeta(m)) doc.Bodies.Remove(c.Target); }
                        return;
                    }
                    if (value == DefaultAppearance) { if (doc.Bodies.TryGetValue(c.Target, out var m)) m.Material = null; return; }
                    doc.Meta(c.Target).Material = value;
                    return;
                }
            case ConfigColumnKind.Visibility:
                {
                    if (doc.FindComponent(c.Target) is { } comp) { comp.Visible = value != "hidden"; return; }
                    if (value == null)
                    {
                        if (doc.Bodies.TryGetValue(c.Target, out var m)) { m.Visible = true; if (IsDefaultMeta(m)) doc.Bodies.Remove(c.Target); }
                        return;
                    }
                    var visible = value != "hidden";
                    if (visible && !doc.Bodies.ContainsKey(c.Target)) return;
                    doc.Meta(c.Target).Visible = visible;
                    return;
                }
            case ConfigColumnKind.DocumentProperty:
                if (value == null || value == NoneValue) doc.Metadata.Remove(c.Target);
                else doc.Metadata[c.Target] = value;
                return;
        }
    }

    private static bool IsDefaultMeta(BodyMeta m) => m.Name == null && m.Visible && m.Selectable && m.Material == null && m.Color == null && m.Opacity == 1;

    /// <summary>
    /// Normalises a cell value typed by the user ("S", "counterbore", "anodized blue", "yes") to its canonical form, or
    /// throws <see cref="ConfigException"/> when it cannot be a value of the column. Expressions are checked separately
    /// (they may legitimately fail until other cells change).
    /// </summary>
    public static string Canonicalize(Document doc, ConfigColumn c, string text)
    {
        text = text.Trim();
        switch (c.Kind)
        {
            case ConfigColumnKind.Parameter:
                if (text.Length == 0) throw new ConfigException("Enter an expression.");
                return text;
            case ConfigColumnKind.Suppression:
                return ParseSuppression(text) ? "suppressed" : "unsuppressed";
            case ConfigColumnKind.Visibility:
                return ParseVisible(text) ? "visible" : "hidden";
            case ConfigColumnKind.Appearance:
                {
                    if (text.Equals("default", StringComparison.OrdinalIgnoreCase) || text == DefaultAppearance || text.Equals("none", StringComparison.OrdinalIgnoreCase)) return DefaultAppearance;
                    var all = Rendering.MaterialLibrary.All;
                    var m = all.FirstOrDefault(x => string.Equals(x.Name, text, StringComparison.OrdinalIgnoreCase));
                    if (m == null)
                    {
                        var partial = all.Where(x => x.Name.Contains(text, StringComparison.OrdinalIgnoreCase)).Take(2).ToList();
                        if (partial.Count == 1) m = partial[0];
                    }
                    return m?.Name ?? throw new ConfigException($"Unknown material '{text}'.");
                }
            case ConfigColumnKind.FeatureProperty:
                {
                    var f = doc.FindFeature(c.Target) ?? throw new ConfigException("The feature no longer exists.");
                    var p = RnaStruct.For(f.GetType()).Find(c.Property ?? "") ?? throw new ConfigException($"{f.Name} has no property '{c.Property}'.");
                    if (p.IsString) return text.Length == 0 ? NoneValue : text;
                    if (p.IsBool) return ParseBool(text) ? "true" : "false";
                    try
                    {
                        if (p.IsEnum) return Enum.Parse(p.Type, text.Replace(" ", "").Replace("-", ""), ignoreCase: true).ToString()!;
                        var v = Rna.Rna.Convert(text, p.Type, p.UnitKind);
                        return FormatProperty(p, v);
                    }
                    catch (Exception e) when (e is ArgumentException or FormatException or InvalidCastException or OverflowException or ExpressionException)
                    {
                        throw new ConfigException(p.IsEnum ? $"'{text}' is not one of {string.Join(", ", p.EnumNames)}." : $"'{text}': {e.Message}");
                    }
                }
            case ConfigColumnKind.DocumentProperty:
                return text.Length == 0 ? NoneValue : text;
        }
        return text;
    }

    private static string FormatProperty(RnaProperty p, object? v) => v switch
    {
        null => p.IsString ? NoneValue : "",
        string s => s.Length == 0 ? NoneValue : s,
        bool b => b ? "true" : "false",
        Enum e => e.ToString(),
        double or float or int or long => p.UnitKind switch
        {
            UnitKind.Length => System.Convert.ToDouble(v, Inv).ToString("G10", Inv) + " mm",
            UnitKind.Angle => MathX.Deg(System.Convert.ToDouble(v, Inv)).ToString("G10", Inv) + " deg",
            _ => p.IsInteger ? System.Convert.ToInt64(v, Inv).ToString(Inv) : System.Convert.ToDouble(v, Inv).ToString("G10", Inv),
        },
        _ => System.Convert.ToString(v, Inv) ?? "",
    };

    private static bool ParseSuppression(string s) => s.Trim().ToLowerInvariant() switch
    {
        "suppressed" or "suppress" or "s" or "true" or "yes" or "1" or "off" or "x" => true,
        "unsuppressed" or "unsuppress" or "u" or "active" or "false" or "no" or "0" or "on" => false,
        _ => throw new ConfigException($"'{s}': use suppressed or unsuppressed."),
    };

    private static bool ParseVisible(string s) => s.Trim().ToLowerInvariant() switch
    {
        "visible" or "show" or "shown" or "true" or "yes" or "1" or "on" => true,
        "hidden" or "hide" or "false" or "no" or "0" or "off" => false,
        _ => throw new ConfigException($"'{s}': use visible or hidden."),
    };

    private static bool ParseBool(string s) => s.Trim().ToLowerInvariant() switch
    {
        "true" or "yes" or "1" or "on" => true,
        "false" or "no" or "0" or "off" => false,
        _ => throw new ConfigException($"'{s}': use true or false."),
    };

    private static bool Same(ConfigColumn c, string a, string b) =>
        c.Kind == ConfigColumnKind.Parameter ? string.Equals(a.Trim(), b.Trim(), StringComparison.Ordinal) : string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    // ============================== activation ==============================

    /// <summary>Puts the base design's values back and makes the base design active.</summary>
    public static void Deactivate(Document doc)
    {
        var t = doc.Configurations;
        if (t == null) return;
        // Restore in the reverse of the order Activate wrote, and only for items that still exist.
        if (t.Active != null)
            foreach (var c in AllColumns(t).Reverse())
                if (t.Base.TryGetValue(c.Id, out var raw) && TryRead(doc, c, out _))
                {
                    try { Write(doc, c, raw); }
                    catch (ConfigException) { /* target changed shape; keep what is there */ }
                }
        t.Base.Clear();
        t.Active = null;
    }

    /// <summary>
    /// Applies a configuration (null = the base design) to the document. Returns the cells that could not be applied
    /// (column id → message); those items keep their base value.
    /// </summary>
    public static Dictionary<string, string> Activate(Document doc, ConfigRow? row)
    {
        var issues = new Dictionary<string, string>();
        Deactivate(doc);
        if (row == null) return issues;
        var t = Table(doc);
        if (!t.Rows.Contains(row)) row = t.FindRow(row.Id) ?? throw new ConfigException($"No configuration '{row.Name}'.");
        // Two passes: stash the base value of every column first, then write the row's cells. A column whose item is
        // gone has no stash entry and is reported instead of written.
        foreach (var c in AllColumns(t))
            if (TryRead(doc, c, out var raw)) t.Base[c.Id] = raw;
        foreach (var c in AllColumns(t))
        {
            if (Cell(row, c) is not { } v) continue;
            if (!t.Base.ContainsKey(c.Id)) { issues[c.Id] = $"{Label(doc, c)}: the item no longer exists."; continue; }
            try { Write(doc, c, v); }
            catch (ConfigException e) { issues[c.Id] = e.Message; }
        }
        t.Active = row.Id;
        return issues;
    }

    /// <summary>
    /// Re-applies the active configuration around a change of the table or of base values, so that the stash and the
    /// document stay consistent: the change runs with the base design applied.
    /// </summary>
    public static void WithBaseApplied(Document doc, Action<ConfigurationTable> change)
    {
        var t = Table(doc);
        var active = t.ActiveRow;
        Deactivate(doc);
        try { change(t); }
        finally { if (active != null && t.Rows.Contains(active)) Activate(doc, active); }
    }

    /// <summary>
    /// Moves edits of configured items made while a configuration is active into that configuration's cells (the
    /// documented edit rule). Called before every undo step. Returns what was stored.
    /// </summary>
    public static List<ConfigCapture> CaptureEdits(Document doc)
    {
        var captured = new List<ConfigCapture>();
        var t = doc.Configurations;
        var row = t?.ActiveRow;
        if (t == null || row == null) return captured;
        foreach (var c in AllColumns(t))
        {
            if (!TryRead(doc, c, out var raw)) continue;
            // Compare the live value with what activation put there (the row's cell, or the stashed base value when the
            // row inherits); a difference is a user edit made since, and becomes the row's cell.
            var live = Text(c, raw);
            var cell = Cell(row, c);
            var expected = cell ?? (t.Base.TryGetValue(c.Id, out var b) ? Text(c, b) : live);
            if (Same(c, live, expected)) continue;
            if (cell != null && !CanApply(doc, c, cell)) continue; // a cell that could not be applied is kept, not overwritten

            StoreCell(row, c, live);
            captured.Add(new ConfigCapture(row, c, live));
        }
        return captured;
    }

    private static bool CanApply(Document doc, ConfigColumn c, string cell)
    {
        try { Canonicalize(doc, c, cell); return true; }
        catch (ConfigException) { return false; }
    }

    /// <summary>The base design's value of a column (stashed while a configuration is active).</summary>
    public static string? BaseText(Document doc, ConfigColumn c)
    {
        var t = doc.Configurations;
        if (t?.Active != null && t.Base.TryGetValue(c.Id, out var raw)) return Text(c, raw);
        return TryRead(doc, c, out var live) ? Text(c, live) : null;
    }

    /// <summary>Value a configuration uses for a column: its cell, or the base design's value.</summary>
    public static string? EffectiveText(Document doc, ConfigRow? row, ConfigColumn c) => (row != null ? Cell(row, c) : null) ?? BaseText(doc, c);

    /// <summary>A copy of the document with a configuration applied (the document itself is untouched).</summary>
    public static Document Variant(Document doc, ConfigRow? row)
    {
        // Deep copy by a JSON round trip (the same form as the saved file). Attachments (imported files' bytes) are not
        // in the JSON, so the copy shares the original's dictionary.
        var clone = Serialization.Json.Deserialize<Document>(Serialization.Json.Serialize(doc, compact: true));
        clone.Attachments = doc.Attachments;
        var t = clone.Configurations;
        if (t == null) return clone;
        Activate(clone, row == null ? null : t.FindRow(row.Id));
        return clone;
    }

    // ============================== editing the table ==============================

    public static ConfigRow AddRow(Document doc, string name, string description = "", string partNumber = "", ConfigRow? copyFrom = null)
    {
        var t = Table(doc);
        name = name.Trim();
        if (name.Length == 0) name = UniqueName(t, "Configuration");
        if (t.IsBase(name) || t.FindRow(name) != null) throw new ConfigException($"A configuration named '{name}' already exists.");
        var row = new ConfigRow { Id = t.NewId("r"), Name = name, Description = description, PartNumber = partNumber };
        if (copyFrom != null)
        {
            foreach (var (k, v) in copyFrom.Cells) row.Cells[k] = v;
            if (row.Description.Length == 0) row.Description = copyFrom.Description;
        }
        t.Rows.Add(row);
        return row;
    }

    public static string UniqueName(ConfigurationTable t, string stem)
    {
        for (int i = t.Rows.Count + 1; ; i++)
            if (t.FindRow(stem + i) == null) return stem + i;
    }

    public static void RemoveRow(Document doc, ConfigRow row) => WithBaseApplied(doc, t => t.Rows.Remove(row));

    public static void RenameRow(Document doc, ConfigRow? row, string newName)
    {
        var t = Table(doc);
        newName = newName.Trim();
        if (newName.Length == 0) throw new ConfigException("Enter a name.");
        var clash = t.FindRow(newName);
        if ((clash != null && clash != row) || (row != null && t.IsBase(newName))) throw new ConfigException($"A configuration named '{newName}' already exists.");
        if (row == null) t.BaseName = newName; else row.Name = newName;
    }

    /// <summary>Resolves a column target typed by the user and adds the column (refusing duplicates).</summary>
    public static ConfigColumn AddColumn(Document doc, ConfigColumnKind kind, string target, string? property = null, string? label = null, EvalState? state = null)
    {
        target = target.Trim();
        if (target.Length == 0) throw new ConfigException("Choose what the column controls.");
        string resolved; string? prop = null;
        switch (kind)
        {
            case ConfigColumnKind.Parameter:
                {
                    var name = FindUserParam(doc, target)?.Name ?? FindModelParam(doc, target)?.Expr.ParamName;
                    resolved = name ?? throw new ConfigException($"No parameter '{target}'.");
                    break;
                }
            case ConfigColumnKind.Suppression:
                resolved = (FindFeature(doc, target) ?? throw new ConfigException($"No feature '{target}'.")).Id;
                break;
            case ConfigColumnKind.FeatureProperty:
                {
                    var f = FindFeature(doc, target) ?? throw new ConfigException($"No feature '{target}'.");
                    var rna = RnaStruct.For(f.GetType());
                    var p = rna.Find(property ?? "") ?? rna.Properties.FirstOrDefault(x => string.Equals(x.Label, property, StringComparison.OrdinalIgnoreCase))
                            ?? throw new ConfigException($"{f.Name} has no property '{property}'. Configurable: {string.Join(", ", rna.Properties.Where(IsConfigurableProperty).Select(x => x.Identifier))}");
                    if (p.IsExpr)
                    {
                        // Expression properties are model parameters: configure the parameter.
                        if (p.Get(f) is Expr { ParamName: { } pn }) { kind = ConfigColumnKind.Parameter; resolved = pn; break; }
                        throw new ConfigException($"{f.Name}.{p.Label} has no parameter name.");
                    }
                    if (!IsConfigurableProperty(p)) throw new ConfigException($"{f.Name}.{p.Label} cannot vary between configurations (only choices, switches, text and numbers can).");
                    resolved = f.Id; prop = p.Identifier;
                    break;
                }
            case ConfigColumnKind.Appearance:
            case ConfigColumnKind.Visibility:
                {
                    if (kind == ConfigColumnKind.Visibility && (doc.FindComponent(target) ?? doc.Components.FirstOrDefault(c => string.Equals(c.Name, target, StringComparison.OrdinalIgnoreCase))) is { ParentId: not null } comp)
                    { resolved = comp.Id; break; }
                    var body = state?.Bodies.FirstOrDefault(b => b.Key == target)
                               ?? state?.Bodies.FirstOrDefault(b => string.Equals(BodyName(doc, b), target, StringComparison.OrdinalIgnoreCase));
                    if (body == null && state != null && !doc.Bodies.ContainsKey(target)) throw new ConfigException($"No body '{target}'.");
                    resolved = body?.Key ?? target;
                    break;
                }
            case ConfigColumnKind.DocumentProperty:
                resolved = target.Replace(" ", "");
                if (resolved.Equals("PartNumber", StringComparison.OrdinalIgnoreCase) || resolved.Equals("Description", StringComparison.OrdinalIgnoreCase))
                    throw new ConfigException("Part number and description are built-in columns of every configuration.");
                break;
            default: throw new ConfigException($"Unknown column kind {kind}.");
        }
        var t = Table(doc);
        if (t.Columns.Any(c => c.Kind == kind && c.Target == resolved && c.Property == prop))
            throw new ConfigException($"There is already a column for {Label(doc, new ConfigColumn { Kind = kind, Target = resolved, Property = prop }, state)}.");
        var col = new ConfigColumn { Id = t.NewId("c"), Kind = kind, Target = resolved, Property = prop, Label = string.IsNullOrWhiteSpace(label) ? null : label.Trim() };
        WithBaseApplied(doc, _ =>
        {
            // A sketch dimension without expression text gets its value as text, so it can be stored and restored exactly.
            if (kind == ConfigColumnKind.Parameter && FindUserParam(doc, resolved) == null && FindModelParam(doc, resolved) is { Sketch: not null } mp)
                Write(doc, col, mp.Expr.Text);
            t.Columns.Add(col);
        });
        return col;
    }

    public static void RemoveColumn(Document doc, ConfigColumn col) => WithBaseApplied(doc, t =>
    {
        t.Columns.Remove(col);
        foreach (var r in t.Rows) r.Cells.Remove(col.Id);
    });

    /// <summary>
    /// Sets a cell (row null = the base design's value). Empty = inherit (rows only). Returns the stored canonical text.
    /// </summary>
    public static string? SetCell(Document doc, ConfigRow? row, ConfigColumn col, string? value)
    {
        var t = Table(doc);
        var text = string.IsNullOrWhiteSpace(value) ? null : Canonicalize(doc, col, value);
        if (row == null)
        {
            text ??= col.Kind switch
            {
                ConfigColumnKind.Appearance => DefaultAppearance,
                ConfigColumnKind.Visibility => "visible",
                ConfigColumnKind.DocumentProperty => NoneValue,
                _ => throw new ConfigException("The base design needs a value here; empty cells (inherit) are for configurations."),
            };
            WithBaseApplied(doc, _ => Write(doc, col, text));
            return text;
        }
        if (row == t.ActiveRow) WithBaseApplied(doc, _ => StoreCell(row, col, text));
        else StoreCell(row, col, text);
        return text;
    }

    // ============================== naming ==============================

    public static string BodyName(Document doc, EvalBody b) => doc.Bodies.TryGetValue(b.Key, out var m) && m.Name != null ? m.Name : b.DefaultName;

    private static string BodyLabel(Document doc, string key, EvalState? state)
    {
        if (doc.Bodies.TryGetValue(key, out var m) && m.Name != null) return m.Name;
        return state?.Body(key)?.DefaultName ?? key;
    }

    /// <summary>Header text of a column.</summary>
    public static string Label(Document doc, ConfigColumn c, EvalState? state = null)
    {
        if (c.Label != null) return c.Label;
        string Feat(string id) => doc.FindFeature(id)?.Name ?? "(deleted feature)";
        return c.Kind switch
        {
            ConfigColumnKind.Parameter => c.Target,
            ConfigColumnKind.Suppression => $"{Feat(c.Target)} · Suppress",
            ConfigColumnKind.FeatureProperty => $"{Feat(c.Target)} · {(doc.FindFeature(c.Target) is { } f ? RnaStruct.For(f.GetType()).Find(c.Property ?? "")?.Label : null) ?? c.Property}",
            ConfigColumnKind.Appearance => $"{(doc.FindComponent(c.Target)?.Name ?? BodyLabel(doc, c.Target, state))} · Appearance",
            ConfigColumnKind.Visibility => $"{(doc.FindComponent(c.Target)?.Name ?? BodyLabel(doc, c.Target, state))} · Visible",
            _ => c.Target,
        };
    }

    /// <summary>Script key of a column ("L", "Fins.suppressed", "Bolt Holes.type", "Body1.appearance", "Revision").</summary>
    public static string Key(Document doc, ConfigColumn c, EvalState? state = null) => c.Kind switch
    {
        ConfigColumnKind.Parameter => c.Target,
        ConfigColumnKind.Suppression => $"{doc.FindFeature(c.Target)?.Name ?? c.Target}.suppressed",
        ConfigColumnKind.FeatureProperty => $"{doc.FindFeature(c.Target)?.Name ?? c.Target}.{c.Property}",
        ConfigColumnKind.Appearance => $"{BodyLabel(doc, c.Target, state)}.appearance",
        ConfigColumnKind.Visibility => $"{doc.FindComponent(c.Target)?.Name ?? BodyLabel(doc, c.Target, state)}.visible",
        _ => c.Id == "@PartNumber" ? "part_number" : c.Id == "@Description" ? "description" : c.Target,
    };

    /// <summary>Finds a column by id, script key, header text or target (when unique).</summary>
    public static ConfigColumn? ResolveColumn(Document doc, string text, EvalState? state = null)
    {
        var t = doc.Configurations;
        if (t == null) return null;
        text = text.Trim();
        var norm = text.Replace(" ", "").Replace("_", "");
        if (norm.Equals("PartNumber", StringComparison.OrdinalIgnoreCase) || norm.Equals("pn", StringComparison.OrdinalIgnoreCase)) return PartNumberColumn;
        if (norm.Equals("Description", StringComparison.OrdinalIgnoreCase)) return DescriptionColumn;
        var all = AllColumns(t).ToList();
        var exact = all.FirstOrDefault(c => c.Id == text)
                    ?? all.FirstOrDefault(c => string.Equals(Key(doc, c, state), text, StringComparison.OrdinalIgnoreCase))
                    ?? all.FirstOrDefault(c => string.Equals(Label(doc, c, state), text, StringComparison.OrdinalIgnoreCase));
        if (exact != null) return exact;
        var byTarget = all.Where(c => string.Equals(c.Target, text, StringComparison.OrdinalIgnoreCase)
                                      || string.Equals(doc.FindFeature(c.Target)?.Name, text, StringComparison.OrdinalIgnoreCase)
                                      || (c.Kind is ConfigColumnKind.Appearance or ConfigColumnKind.Visibility && string.Equals(BodyLabel(doc, c.Target, state), text, StringComparison.OrdinalIgnoreCase))).ToList();
        return byTarget.Count == 1 ? byTarget[0] : null;
    }

    // ============================== checking ==============================

    /// <summary>Evaluates one configuration (null = base design) on a copy of the document.</summary>
    public static ConfigCheck Check(Evaluator evaluator, Document doc, ConfigRow? row, bool volumes = true)
    {
        var sw = Stopwatch.StartNew();
        var check = new ConfigCheck { RowId = row?.Id, Name = row?.Name ?? doc.Configurations?.BaseName ?? "Default" };
        var variant = Serialization.Json.Deserialize<Document>(Serialization.Json.Serialize(doc, compact: true));
        variant.Attachments = doc.Attachments;
        var issues = variant.Configurations == null ? new Dictionary<string, string>() : Activate(variant, row == null ? null : variant.Configurations.FindRow(row.Id));
        foreach (var (k, v) in issues) check.CellErrors[k] = v;
        // The shared evaluator's cache makes this cheap for the parts of the timeline the configuration does not
        // change.
        var result = evaluator.Evaluate(variant);
        foreach (var st in result.Statuses.Where(s => s.Health == FeatureHealth.Error))
            check.Failures.Add((st.FeatureId, variant.FindFeature(st.FeatureId)?.Name ?? st.FeatureId, st.Message ?? "failed"));
        foreach (var c in (doc.Configurations?.Columns ?? new List<ConfigColumn>()).Where(c => c.Kind == ConfigColumnKind.Parameter))
        {
            var e = result.Parameters.Find(c.Target);
            if (e == null) { check.CellErrors.TryAdd(c.Id, $"Parameter '{c.Target}' no longer exists."); continue; }
            if (e.Error != null) check.CellErrors.TryAdd(c.Id, $"{c.Target}: {e.Error}");
            else check.Values[c.Id] = FormatValue(e.BaseValue, e.Unit, doc.DisplayLengthUnit);
        }
        check.Bodies = result.State.Bodies.Count;
        if (volumes)
        {
            try { check.Volume = result.State.Bodies.Where(b => b.Shape != null).Sum(b => evaluator.Kernel.MassProperties(b.Shape!).Volume); }
            catch (TarazedCad.Kernel.KernelException) { check.Volume = double.NaN; }
        }
        check.Milliseconds = sw.Elapsed.TotalMilliseconds;
        return check;
    }

    /// <summary>Checks the base design and every configuration.</summary>
    public static List<ConfigCheck> CheckAll(Evaluator evaluator, Document doc, bool volumes = true)
    {
        var list = new List<ConfigCheck> { Check(evaluator, doc, null, volumes) };
        foreach (var r in doc.Configurations?.Rows ?? new List<ConfigRow>()) list.Add(Check(evaluator, doc, r, volumes));
        return list;
    }

    public static string FormatValue(double v, UnitKind unit, string lengthUnit = "mm") => double.IsNaN(v) ? "" : unit switch
    {
        UnitKind.Length => Units.Format(v, lengthUnit, 4),
        UnitKind.Angle => Units.Format(v, "deg", 3),
        _ => Math.Round(v, 6).ToString(Inv),
    };

    // ============================== export names ==============================

    /// <summary>
    /// File name from a pattern: {name}, {partnumber} ({pn}), {description}, {index}, {design}, {ext}. Characters that
    /// file systems reject become '_'; a missing extension is added.
    /// </summary>
    public static string FormatFileName(string pattern, Document doc, ConfigRow? row, int index, string ext)
    {
        var baseName = doc.Configurations?.BaseName ?? "Default";
        string pn = row != null && !string.IsNullOrWhiteSpace(row.PartNumber) ? row.PartNumber : row == null ? Text(PartNumberColumn, BaseRaw(doc, PartNumberColumn)) : "";
        if (pn == NoneValue) pn = "";
        string desc = row?.Description ?? "";
        // Token values are cleaned before they are inserted, so a name like "S/C" cannot create folders.
        static string Clean(string v)
        {
            var sb = new StringBuilder();
            foreach (var ch in v) sb.Append(ch is '/' or '\\' or ':' or '*' or '?' or '"' or '<' or '>' or '|' || char.IsControl(ch) ? '_' : ch);
            return sb.ToString();
        }
        var name = pattern;
        foreach (var (token, value) in new[]
                 {
                     ("{name}", row?.Name ?? baseName), ("{config}", row?.Name ?? baseName), ("{partnumber}", pn), ("{part_number}", pn), ("{pn}", pn),
                     ("{description}", desc), ("{index}", index.ToString(Inv)), ("{design}", doc.Name), ("{doc}", doc.Name), ("{ext}", ext.TrimStart('.')),
                 })
            name = name.Replace(token, Clean(value), StringComparison.OrdinalIgnoreCase);
        var dir = Path.GetDirectoryName(name) ?? "";
        var file = Clean(Path.GetFileName(name));
        var dotExt = "." + ext.TrimStart('.');
        var stem = file.EndsWith(dotExt, StringComparison.OrdinalIgnoreCase) ? file[..^dotExt.Length] : file;
        // Empty tokens ("{name}_{partnumber}" without a part number) leave no dangling separators.
        while (stem.Contains("__")) stem = stem.Replace("__", "_");
        stem = stem.Trim(' ', '_', '-', '.');
        if (stem.Length == 0) stem = Clean(row?.Name ?? baseName);
        file = stem + dotExt;
        return dir.Length > 0 ? Path.Combine(dir, file) : file;
    }

    private static string? BaseRaw(Document doc, ConfigColumn c)
    {
        var t = doc.Configurations;
        if (t?.Active != null && t.Base.TryGetValue(c.Id, out var raw)) return raw;
        return TryRead(doc, c, out var live) ? live : null;
    }

    // ============================== listing ==============================

    /// <summary>Text table of the configurations (console, journal), optionally with check results.</summary>
    public static string Describe(Document doc, EvalState? state, IReadOnlyList<ConfigCheck>? checks = null)
    {
        var t = doc.Configurations;
        if (t == null || (t.Rows.Count == 0 && t.Columns.Count == 0)) return "No configurations (add one with ops.config.add(name=...)).";
        var cols = t.Columns;
        var sb = new StringBuilder();
        sb.AppendLine($"Configurations ({t.Rows.Count}; active: {t.ActiveName}); edits to configured items go to the active configuration, other edits to the base design.");
        sb.AppendLine("Columns: " + (cols.Count == 0 ? "(none)" : string.Join(", ", cols.Select(c => $"{Key(doc, c, state)} [{c.Kind}]{(TryRead(doc, c, out _) ? "" : " (missing)")}"))));
        void Line(ConfigRow? r)
        {
            var name = r?.Name ?? t.BaseName + " (base)";
            var mark = (r?.Id ?? null) == t.Active ? "→" : " ";
            var pn = r == null ? Text(PartNumberColumn, BaseRaw(doc, PartNumberColumn)) : r.PartNumber.Length > 0 ? r.PartNumber : "·";
            var cells = cols.Select(c => r == null ? BaseText(doc, c) ?? "(missing)" : Cell(r, c) ?? "·");
            sb.Append($"{mark} {name}  pn={pn}");
            if (r != null && r.Description.Length > 0) sb.Append($"  \"{r.Description}\"");
            if (cols.Count > 0) sb.Append("  | " + string.Join(" | ", cells));
            if (checks?.FirstOrDefault(k => k.RowId == r?.Id) is { } ck) sb.Append($"  => {(ck.Ok ? "" : "FAILED: ")}{ck.Summary()}");
            sb.AppendLine();
        }
        Line(null);
        foreach (var r in t.Rows) Line(r);
        return sb.ToString().TrimEnd();
    }
}
