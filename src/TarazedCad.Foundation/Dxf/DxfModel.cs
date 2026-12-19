using System.Globalization;
using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace TarazedCad.Dxf;

/// <summary>Drawing units as stored in the DXF header variable <c>$INSUNITS</c> (the enum value is the DXF code).</summary>
public enum DxfUnit
{
    Unitless = 0, Inches = 1, Feet = 2, Miles = 3, Millimeters = 4, Centimeters = 5, Meters = 6, Kilometers = 7,
    Microinches = 8, Mils = 9, Yards = 10, Angstroms = 11, Nanometers = 12, Microns = 13, Decimeters = 14,
    Decameters = 15, Hectometers = 16, Gigameters = 17, AstronomicalUnits = 18, LightYears = 19, Parsecs = 20,
    UsSurveyFeet = 21, UsSurveyInch = 22, UsSurveyYard = 23, UsSurveyMile = 24,
}

/// <summary>Unit conversions and parsing for <see cref="DxfUnit"/>.</summary>
public static class DxfUnits
{
    /// <summary>Millimetres per drawing unit (1 for <see cref="DxfUnit.Unitless"/>).</summary>
    public static double ToMillimeters(DxfUnit u) => u switch
    {
        DxfUnit.Inches => 25.4,
        DxfUnit.Feet => 304.8,
        DxfUnit.Miles => 1_609_344,
        DxfUnit.Millimeters => 1,
        DxfUnit.Centimeters => 10,
        DxfUnit.Meters => 1000,
        DxfUnit.Kilometers => 1e6,
        DxfUnit.Microinches => 25.4e-6,
        DxfUnit.Mils => 0.0254,
        DxfUnit.Yards => 914.4,
        DxfUnit.Angstroms => 1e-7,
        DxfUnit.Nanometers => 1e-6,
        DxfUnit.Microns => 1e-3,
        DxfUnit.Decimeters => 100,
        DxfUnit.Decameters => 1e4,
        DxfUnit.Hectometers => 1e5,
        DxfUnit.Gigameters => 1e12,
        DxfUnit.AstronomicalUnits => 1.495978707e14,
        DxfUnit.LightYears => 9.4607304725808e18,
        DxfUnit.Parsecs => 3.0856775814913673e19,
        DxfUnit.UsSurveyFeet => 1200.0 / 3937.0 * 1000,
        DxfUnit.UsSurveyInch => 100.0 / 3937.0 * 1000,
        DxfUnit.UsSurveyYard => 3600.0 / 3937.0 * 1000,
        DxfUnit.UsSurveyMile => 6336000.0 / 3937.0 * 1000,
        _ => 1,
    };

    public static string Symbol(DxfUnit u) => u switch
    {
        DxfUnit.Inches => "in", DxfUnit.Feet => "ft", DxfUnit.Millimeters => "mm", DxfUnit.Centimeters => "cm", DxfUnit.Meters => "m",
        DxfUnit.Mils => "mil", DxfUnit.Microns => "um", DxfUnit.Unitless => "unitless", _ => u.ToString().ToLowerInvariant(),
    };

    /// <summary>
    /// Parses a unit name ("mm", "in", "inch", "ft", "cm", "m", "mil", "um", "micron", or an <c>$INSUNITS</c> code).
    /// Returns null for "", "auto" and "file" (meaning: use the file's units).
    /// </summary>
    public static DxfUnit? Parse(string? text)
    {
        var s = (text ?? "").Trim().ToLowerInvariant();
        switch (s)
        {
            case "": case "auto": case "file": case "default": return null;
            case "mm": case "millimeter": case "millimeters": case "millimetre": case "millimetres": return DxfUnit.Millimeters;
            case "cm": case "centimeter": case "centimeters": return DxfUnit.Centimeters;
            case "m": case "meter": case "meters": case "metre": case "metres": return DxfUnit.Meters;
            case "in": case "inch": case "inches": case "\"": return DxfUnit.Inches;
            case "ft": case "foot": case "feet": case "'": return DxfUnit.Feet;
            case "mil": case "mils": case "thou": return DxfUnit.Mils;
            case "um": case "µm": case "micron": case "microns": return DxfUnit.Microns;
            case "unitless": case "none": return DxfUnit.Unitless;
        }
        if (int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var code) && Enum.IsDefined(typeof(DxfUnit), code)) return (DxfUnit)code;
        throw new ArgumentException($"Unknown unit '{text}'. Use mm, cm, m, in, ft, mil or um.");
    }
}

/// <summary>Thrown for files that are not readable ASCII DXF.</summary>
public sealed class DxfFormatException : Exception
{
    public DxfFormatException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>Options for <see cref="DxfReader"/>.</summary>
public sealed class DxfReadOptions
{
    /// <summary>Units of the file's coordinates. Null: <c>$INSUNITS</c>, else <c>$MEASUREMENT</c> (0 = inches), else millimetres.</summary>
    public DxfUnit? Units { get; set; }
    /// <summary>
    /// Layer filter: names or wildcard patterns (<c>*</c>, <c>?</c>), case-insensitive. Patterns starting with '-' or '!'
    /// exclude. Null or empty: every layer.
    /// </summary>
    public IReadOnlyList<string>? Layers { get; set; }
    /// <summary>Also read entities on layers that are switched off or frozen.</summary>
    public bool IncludeHiddenLayers { get; set; }
    /// <summary>Deepest INSERT nesting followed (deeper references are reported and skipped).</summary>
    public int MaxBlockDepth { get; set; } = 32;
    /// <summary>Stops expanding block references once this many items have been produced (protects against huge arrays).</summary>
    public int MaxItems { get; set; } = 2_000_000;

    /// <summary>Parses a comma/semicolon separated layer list ("OUTLINE, HOLE*, -DIM*").</summary>
    public static List<string> ParseLayerList(string? text) =>
        (text ?? "").Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
}

/// <summary>A layer from the LAYER table (or referenced by an entity without a table entry).</summary>
public sealed class DxfLayer
{
    public string Name { get; init; } = "0";
    // 7 draws white on a dark background and black on a light one. In the LAYER table a negative colour (group 62)
    // means the layer is switched off; the reader stores the positive index here and sets Off.
    /// <summary>AutoCAD colour index 1..255.</summary>
    public int Color { get; set; } = 7;
    public string Linetype { get; set; } = "CONTINUOUS";
    public bool Off { get; set; }
    public bool Frozen { get; set; }
    public bool Locked { get; set; }
    /// <summary>Lineweight in 1/100 mm (−3 default, −2 by block, −1 by layer).</summary>
    public int Lineweight { get; set; } = -3;
    /// <summary>Model-space entities on this layer (block references expanded; one per source entity).</summary>
    public int EntityCount { get; set; }
    /// <summary>Entities read into <see cref="DxfDrawing.Curves"/>/<see cref="DxfDrawing.Points"/>/<see cref="DxfDrawing.Texts"/> after filtering.</summary>
    public int ReadCount { get; set; }
    public bool Visible => !Off && !Frozen;
    public override string ToString() => $"{Name} ({EntityCount} entities{(Visible ? "" : Off ? ", off" : ", frozen")})";
}

/// <summary>A curve of the model space in millimetres (XY plane of the WCS, block references expanded).</summary>
public sealed class DxfCurve
{
    public required Curve2d Curve { get; init; }
    public string Layer { get; init; } = "0";
    /// <summary>Resolved AutoCAD colour index (ByLayer/ByBlock resolved).</summary>
    public int Color { get; init; } = 7;
    /// <summary>Resolved linetype name (upper case).</summary>
    public string Linetype { get; init; } = "CONTINUOUS";
    /// <summary>DXF entity type it came from (LINE, ARC, LWPOLYLINE, SPLINE...).</summary>
    public string EntityType { get; init; } = "";
    /// <summary>Source entity occurrence: segments of one polyline share it.</summary>
    public int SourceId { get; init; }
    /// <summary>Fit points of a SPLINE (mm, WCS), when the file stores them.</summary>
    public List<Vec2d>? FitPoints { get; init; }
    public override string ToString() => $"{EntityType}@{Layer}: {Curve}";
}

public sealed record DxfPoint(Vec2d Position, string Layer, int SourceId);

/// <summary>TEXT, MTEXT or ATTRIB content (not imported into sketches; reported).</summary>
public sealed record DxfText(Vec2d Position, string Text, double Height, double Rotation, string Layer, string EntityType, int HorizontalAlign, int VerticalAlign);

/// <summary>Result of reading a DXF file: model-space geometry in millimetres plus file information.</summary>
public sealed class DxfDrawing
{
    /// <summary><c>$ACADVER</c> (AC1009 = R12, AC1015 = R2000, AC1032 = R2018...).</summary>
    public string Version { get; set; } = "";
    public string VersionName => VersionNameOf(Version);
    /// <summary>Units the file declares (<c>$INSUNITS</c>); Unitless when absent.</summary>
    public DxfUnit FileUnits { get; set; }
    /// <summary>Units the coordinates were interpreted in.</summary>
    public DxfUnit Units { get; set; } = DxfUnit.Millimeters;
    /// <summary>Where <see cref="Units"/> came from: "$INSUNITS", "$MEASUREMENT", "default" or "override".</summary>
    public string UnitsSource { get; set; } = "default";
    /// <summary>Factor applied to file coordinates to get millimetres.</summary>
    public double ScaleToMm { get; set; } = 1;
    public List<DxfCurve> Curves { get; } = new();
    public List<DxfPoint> Points { get; } = new();
    public List<DxfText> Texts { get; } = new();
    /// <summary>Layers in table order (plus layers only referenced by entities).</summary>
    public List<DxfLayer> Layers { get; } = new();
    /// <summary>Model-space entities not read, by DXF type (TEXT, DIMENSION, HATCH...), including those on filtered-out layers under "(filtered)".</summary>
    public SortedDictionary<string, int> Skipped { get; } = new(StringComparer.Ordinal);
    public List<string> Warnings { get; } = new();

    public DxfLayer? Layer(string name) => Layers.FirstOrDefault(l => string.Equals(l.Name, name, StringComparison.OrdinalIgnoreCase));

    public Box2d Bounds()
    {
        var b = Box2d.Empty;
        foreach (var c in Curves) b.Add(c.Curve.Bounds());
        foreach (var p in Points) b.Add(p.Position);
        return b;
    }

    public static string VersionNameOf(string acadVer) => acadVer switch
    {
        "AC1006" => "R10", "AC1009" => "R12", "AC1012" => "R13", "AC1014" => "R14", "AC1015" => "R2000",
        "AC1018" => "R2004", "AC1021" => "R2007", "AC1024" => "R2010", "AC1027" => "R2013", "AC1032" => "R2018",
        "" => "unknown", _ => acadVer,
    };

    /// <summary>One-line description of what was read ("R2000, mm: 120 curves, 4 points; skipped 3 TEXT").</summary>
    public string Summary()
    {
        var parts = new List<string> { $"{Curves.Count} curve(s)" };
        if (Points.Count > 0) parts.Add($"{Points.Count} point(s)");
        var s = $"{VersionName}, {DxfUnits.Symbol(Units)} ({UnitsSource}): {string.Join(", ", parts)}";
        if (Skipped.Count > 0) s += "; skipped " + string.Join(", ", Skipped.Select(k => $"{k.Value} {k.Key}"));
        return s;
    }
}
