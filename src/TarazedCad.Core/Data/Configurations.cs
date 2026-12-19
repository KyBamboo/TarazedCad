using System.Text.Json.Serialization;

namespace TarazedCad.Core.Data;

/// <summary>What a configuration-table column controls.</summary>
public enum ConfigColumnKind
{
    /// <summary>A user parameter or model parameter (feature or sketch value, "d3"): the cell is an expression.</summary>
    Parameter,
    /// <summary>A timeline feature's suppression: "suppressed" or "unsuppressed".</summary>
    Suppression,
    /// <summary>A non-expression feature property (enum, bool, string, number): hole type, extrude direction, cutout type.</summary>
    FeatureProperty,
    /// <summary>A body's appearance: a material library name or "(default)".</summary>
    Appearance,
    /// <summary>A body's or component's visibility: "visible" or "hidden".</summary>
    Visibility,
    /// <summary>A document property (<see cref="Document.Metadata"/> key) such as Revision or Finish.</summary>
    DocumentProperty,
}

/// <summary>One column of the configuration table.</summary>
public sealed class ConfigColumn
{
    public string Id { get; set; } = "";
    public ConfigColumnKind Kind { get; set; }
    /// <summary>Parameter name, feature id, body key or component id, or document property key.</summary>
    public string Target { get; set; } = "";
    /// <summary>RNA identifier of the property (FeatureProperty columns).</summary>
    public string? Property { get; set; }
    /// <summary>Header text; null = generated from the target.</summary>
    public string? Label { get; set; }

    /// <summary>
    /// Built-in columns ("@PartNumber", "@Description") are backed by fields of <see cref="ConfigRow"/> rather than by
    /// <see cref="ConfigRow.Cells"/>; their ids start with '@', which generated ids never do.
    /// </summary>
    public bool IsBuiltIn => Id.StartsWith('@');
}

/// <summary>A configuration (design variant): its identity and the cells that override the base design.</summary>
public sealed class ConfigRow
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string PartNumber { get; set; } = "";
    /// <summary>Column id → value or expression. Missing or empty = inherit the base design.</summary>
    public Dictionary<string, string> Cells { get; set; } = new();

    public string? Cell(string columnId) => Cells.TryGetValue(columnId, out var v) && !string.IsNullOrWhiteSpace(v) ? v : null;
}

/// <summary>
/// Configurations of one design (Fusion's Configurations, SolidWorks design tables): rows are variants, columns are
/// the parameters, suppressions, properties, appearances, visibilities and document properties that vary.
///
/// While a configuration is active, the document holds that variant's values (so every editor, exporter and renderer
/// shows it as it is) and <see cref="Base"/> holds the base design's values of the configured items, which are put back
/// when switching. The base design is the "Default" row (<see cref="BaseName"/>).
/// </summary>
public sealed class ConfigurationTable
{
    /// <summary>Name shown for the base design (the Default row).</summary>
    public string BaseName { get; set; } = "Default";
    /// <summary>Id of the active row; null = the base design.</summary>
    public string? Active { get; set; }
    public List<ConfigColumn> Columns { get; set; } = new();
    public List<ConfigRow> Rows { get; set; } = new();
    /// <summary>Base-design values of every configured item while a configuration is active (column id → value; null = not set).</summary>
    public Dictionary<string, string?> Base { get; set; } = new();
    /// <summary>Counter for row and column ids.</summary>
    public int NextId { get; set; } = 1;

    [JsonIgnore] public ConfigRow? ActiveRow => Active == null ? null : Rows.FirstOrDefault(r => r.Id == Active);
    [JsonIgnore] public string ActiveName => ActiveRow?.Name ?? BaseName;

    public string NewId(string prefix) => prefix + NextId++;

    /// <summary>A row by exact id first, else by name (trimmed, case-insensitive).</summary>
    public ConfigRow? FindRow(string idOrName) =>
        Rows.FirstOrDefault(r => r.Id == idOrName) ?? Rows.FirstOrDefault(r => string.Equals(r.Name.Trim(), idOrName.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>True for every way of naming the base design: empty text, <see cref="BaseName"/> or "@base".</summary>
    public bool IsBase(string idOrName) =>
        idOrName.Length == 0 || string.Equals(idOrName.Trim(), BaseName, StringComparison.OrdinalIgnoreCase) || idOrName.Equals("@base", StringComparison.OrdinalIgnoreCase);
}
