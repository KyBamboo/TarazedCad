using System.Collections;
using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using TarazedCad.Core.Expressions;
using TarazedCad.Imaging;
using TarazedCad.Mathematics;
using TarazedCad.Util;

namespace TarazedCad.Core.Rna;

// The property system ("RNA").
//
// The name comes from Blender, whose source splits its data into "DNA" (the plain structs that are saved to disk)
// and "RNA" (a description layer on top that lists each struct's properties with names, types, units and limits, so
// generic code can read and write any of them by name). TarazedCad keeps the names but not Blender's code: here the
// saved data is ordinary C# classes (see Data/Document.cs), and this file is the description layer, built by
// reflection from [Prop] attributes.
//
// Declaring a property once, e.g. (from the Extrude feature)
//     [Prop("Taper Angle", Subtype = PropSubtype.Angle, ShowIf = "Extent=Distance|Symmetric|TwoSides")]
//     public Expr Taper { get; set; } = "0 deg";
// is all that is needed for it to become:
//   - a dialog field: feature dialogs and panels walk RnaStruct.Properties and draw a widget per property, with the
//     label, unit (an angle, shown in degrees), limits, grouping and ShowIf visibility taken from the attribute;
//   - a script argument: the console accepts it as taper=... (the snake_case Identifier of the C# name), and
//     RnaProperty.Set converts the text, number or JSON it is given into the C# type;
//   - an undo step: an edit changes the object inside the document, the next commit snapshots the whole document,
//     and undo restores that snapshot, so no per-property undo code exists;
//   - a journaled and saved value: Rna.Snapshot turns every [Prop] value into a plain value for the journal and for
//     "Repeat Last". Saving to the .apx file and undo snapshots use JSON serialisation (Serialization.Json), which
//     writes every public property of the document's objects whether or not it has [Prop]; [JsonIgnore] keeps
//     derived values out. Values that come back from a file are therefore the same ones the dialogs and scripts edit.
// RnaStruct (one per C# type, cached) is the ordered list of an object's [Prop] properties; RnaProperty is one of
// them, with Get/Set/Format; the static Rna class holds the conversions.

/// <summary>How a property is edited and displayed (Blender's RNA subtype).</summary>
public enum PropSubtype
{
    None,
    /// <summary>Length in mm (or an <see cref="Expr"/> evaluated as a length).</summary>
    Distance,
    /// <summary>Angle in radians (or an <see cref="Expr"/> evaluated as an angle).</summary>
    Angle,
    Factor,
    Percentage,
    Color,
    FilePath,
    Name,
    Multiline,
    Pixel,
    Count,
    /// <summary>List of picked faces/edges (TopoRef) — edited by viewport selection.</summary>
    TopoSelection,
    /// <summary>List of sketch profile references — edited by viewport selection.</summary>
    ProfileSelection,
    /// <summary>List of body keys — edited by viewport selection.</summary>
    BodySelection,
    /// <summary>Plane reference — edited by viewport selection.</summary>
    PlaneSelection,
    /// <summary>Axis reference — edited by viewport selection.</summary>
    AxisSelection,
    /// <summary>Name of a material in the library.</summary>
    Material,
    /// <summary>Sweep path (sketch curves or body edges) — edited by viewport selection.</summary>
    PathSelection,
    /// <summary>List of sketch points — edited by viewport selection.</summary>
    PointSelection,
}

/// <summary>
/// Declares a property as part of the RNA reflection layer: it becomes visible in auto-generated
/// UI panels, scriptable from the console (ops.x.y(prop=value)), serialised into the journal and
/// recorded by undo. Put it on public get/set properties of operators, features and datablocks.
/// </summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class PropAttribute : Attribute
{
    public PropAttribute() { }
    public PropAttribute(string label) { Label = label; }
    /// <summary>Dialog label; null = the C# name split into words ("TaperAngle" → "Taper Angle").</summary>
    public string? Label { get; set; }
    /// <summary>Tooltip text, also listed by the console's "help ops.x.y".</summary>
    public string? Description { get; set; }
    public PropSubtype Subtype { get; set; }
    /// <summary>
    /// Lower limit applied by <see cref="RnaProperty.Set"/> to double, float and int values, in base units (mm for
    /// distances, radians for angles), not display units. Expressions (<see cref="Expr"/>) are not clamped.
    /// </summary>
    public double Min { get; set; } = double.NegativeInfinity;
    /// <summary>Upper limit; same rules as <see cref="Min"/>.</summary>
    public double Max { get; set; } = double.PositiveInfinity;
    /// <summary>Drag step for number widgets (in display units).</summary>
    public double Step { get; set; }
    /// <summary>Decimal places shown by number widgets.</summary>
    public int Precision { get; set; } = 3;
    /// <summary>
    /// Section name (e.g. "Advanced") that panels can use to draw some properties apart; null = the main section.
    /// </summary>
    public string? Group { get; set; }
    /// <summary>
    /// Sort key within the type; properties with equal Order keep declaration order (base class first).
    /// </summary>
    public int Order { get; set; }
    /// <summary>Never drawn in auto-generated panels (still settable from scripts and saved).</summary>
    public bool Hidden { get; set; }
    /// <summary>
    /// Shown but not editable in panels (<see cref="RnaProperty.CanWrite"/> is false). <see cref="RnaProperty.Set"/>
    /// does not check it, so scripts and code can still assign the value.
    /// </summary>
    public bool ReadOnly { get; set; }
    /// <summary>Visibility condition "Other=Value" or "Other" (bool), "Other!=Value" — panels hide the property when false.</summary>
    public string? ShowIf { get; set; }
    public string? Icon { get; set; }
    /// <summary>Selection input that takes one item (Fusion's Target Body): a new pick replaces it and the dialog moves on to its next empty input.</summary>
    public bool Single { get; set; }
    /// <summary>
    /// A setting that changes only how the feature's result is drawn, never the result (Wall Infill's Show Inside).
    /// Two things follow from it: the Properties panel lets it be changed on the selected feature without opening
    /// the feature's dialog, and the evaluator leaves it out of the feature's key, so changing it does not run the
    /// feature again.
    /// </summary>
    public bool ViewOnly { get; set; }
}

/// <summary>Reflected property of an RNA struct.</summary>
/// <remarks>
/// One [Prop] property of a type, as the property system sees it: names for C#, scripts and dialogs, its kind (number,
/// enum, expression, list, ...), and Get/Set that work on any object of that type by name rather than through code
/// written for that type.
/// </remarks>
public sealed class RnaProperty
{
    internal RnaProperty(PropertyInfo info, PropAttribute meta)
    {
        Info = info; Meta = meta;
        Name = info.Name;
        Identifier = ToSnake(info.Name);
        Label = meta.Label ?? Humanize(info.Name);
        Type = info.PropertyType;
    }

    public PropertyInfo Info { get; }
    public PropAttribute Meta { get; }
    /// <summary>C# property name.</summary>
    public string Name { get; }
    /// <summary>Script identifier (snake_case), e.g. "taper_angle".</summary>
    public string Identifier { get; }
    public string Label { get; }
    public Type Type { get; }
    public string Description => Meta.Description ?? "";
    public bool IsEnum => Type.IsEnum;
    public bool IsBool => Type == typeof(bool);
    public bool IsNumber => Type == typeof(double) || Type == typeof(float) || Type == typeof(int) || Type == typeof(long);
    public bool IsInteger => Type == typeof(int) || Type == typeof(long);
    public bool IsString => Type == typeof(string);
    /// <summary>
    /// A parametric value (expression text such as "width / 2"), edited as text and evaluated on recompute.
    /// </summary>
    public bool IsExpr => Type == typeof(Expr);
    public bool IsColor => Type == typeof(ColorRgba);
    // Lists usually hold picked references (faces, edges, profiles, bodies) or names.
    public bool IsList => Type != typeof(string) && typeof(IList).IsAssignableFrom(Type);
    public bool CanWrite => Info.CanWrite && !Meta.ReadOnly;
    public string[] EnumNames => IsEnum ? Enum.GetNames(Type) : Array.Empty<string>();
    /// <summary>Menu labels of <see cref="EnumNames"/>: a member's [Display(Name = …)], else its name split into words.</summary>
    public string[] EnumLabels => IsEnum ? EnumLabelsOf(Type) : Array.Empty<string>();

    /// <summary>Menu labels of the members of enum <paramref name="type"/> in <see cref="Enum.GetNames(Type)"/> order.</summary>
    public static string[] EnumLabelsOf(Type type) => Enum.GetNames(type).Select(n =>
        type.GetField(n)?.GetCustomAttribute<System.ComponentModel.DataAnnotations.DisplayAttribute>()?.Name ?? Humanize(n)).ToArray();

    /// <summary>
    /// Unit family used to parse and format the value: Distance → length (mm), Angle → angle (radians), else none.
    /// </summary>
    public UnitKind UnitKind => Meta.Subtype switch
    {
        PropSubtype.Distance => UnitKind.Length,
        PropSubtype.Angle => UnitKind.Angle,
        _ => UnitKind.None,
    };

    public object? Get(object owner) => Info.GetValue(owner);

    /// <summary>Assigns a value, converting from strings, numbers, JSON or compatible types; clamps numbers to Min/Max.</summary>
    public void Set(object owner, object? value)
    {
        if (!Info.CanWrite) throw new InvalidOperationException($"Property '{Identifier}' is read-only.");
        // A value that follows another until one is typed: an empty text is "none of its own", so it follows again.
        if (value is string blank && string.IsNullOrWhiteSpace(blank) && owner is Features.IFollowingValues fv && fv.Following(Name) != null) { fv.Follow(Name); return; }
        var v = Rna.Convert(value, Type, UnitKind);
        // New text for an expression keeps its model parameter name ("d3" stays "d3"), so references to it and
        // configuration columns survive edits made by scripts, timeline.set_property and feature dialogs.
        if (v is Expr ne && ne.ParamName == null && Info.GetValue(owner) is Expr { ParamName: { } pn }) v = new Expr(ne.Text, pn);
        // Clamp to [Min, Max] (base units). For int and float the clamp is done in double and cast back, so a
        // fractional limit on an int property is truncated toward zero.
        if (v is double d && (d < Meta.Min || d > Meta.Max)) v = Math.Clamp(d, Meta.Min, Meta.Max);
        if (v is int i && (i < Meta.Min || i > Meta.Max)) v = (int)Math.Clamp(i, Meta.Min, Meta.Max);
        if (v is float f && (f < Meta.Min || f > Meta.Max)) v = (float)Math.Clamp(f, Meta.Min, Meta.Max);
        Info.SetValue(owner, v);
    }

    /// <summary>Evaluates <see cref="PropAttribute.ShowIf"/> against the owner.</summary>
    public bool IsVisible(object owner)
    {
        if (Meta.Hidden) return false;
        var cond = Meta.ShowIf;
        if (string.IsNullOrEmpty(cond)) return true;
        // Grammar: clauses joined by '&' (all must hold). Each clause is one of
        //   "Other"            bool true, or any other value non-empty;   "!Other"  the opposite;
        //   "Other=A|B"        value's text equals A or B (case-insensitive, enums by name);
        //   "Other!=A|B"       value's text is neither.
        // A clause naming a property that does not exist is ignored rather than hiding the property.
        foreach (var clause in cond.Split('&', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            bool neg = clause.Contains("!=");
            var parts = clause.Split(neg ? "!=" : "=", 2, StringSplitOptions.TrimEntries);
            var other = RnaStruct.For(owner.GetType()).Find(parts[0].TrimStart('!'));
            if (other == null) continue;
            var val = other.Get(owner);
            bool ok;
            if (parts.Length == 1)
                ok = val is bool b ? (parts[0].StartsWith('!') ? !b : b)
                   : parts[0].StartsWith('!') ? string.IsNullOrEmpty(val?.ToString()) : !string.IsNullOrEmpty(val?.ToString());
            else
            {
                // '|' separates alternatives; the clause holds when the value matches any of them.
                var options = parts[1].Split('|', StringSplitOptions.TrimEntries);
                ok = options.Any(o => string.Equals(val?.ToString(), o, StringComparison.OrdinalIgnoreCase));
                if (neg) ok = !ok;
            }
            if (!ok) return false;
        }
        return true;
    }

    /// <summary>Human-readable value for UI and journal display.</summary>
    public string Format(object owner)
    {
        var v = Get(owner);
        return v switch
        {
            null => "",
            double d when UnitKind == UnitKind.Length => Units.Format(d, "mm"),
            double d when UnitKind == UnitKind.Angle => Units.Format(d, "deg"),
            double d => d.ToString("G6", CultureInfo.InvariantCulture),
            Expr e => e.Text,
            IList l => $"{l.Count} item{(l.Count == 1 ? "" : "s")}",
            _ => v.ToString() ?? "",
        };
    }

    /// <summary>
    /// C# PascalCase name to the script identifier: "TaperAngle" → "taper_angle". An underscore goes before a capital
    /// that follows a lower-case letter or that starts a new word after an acronym, so "STEPFile" → "step_file" and
    /// "FilePath" → "file_path".
    /// </summary>
    public static string ToSnake(string s)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < s.Length; i++)
        {
            var c = s[i];
            if (char.IsUpper(c) && i > 0 && (char.IsLower(s[i - 1]) || (i + 1 < s.Length && char.IsLower(s[i + 1])))) sb.Append('_');
            sb.Append(char.ToLowerInvariant(c));
        }
        return sb.ToString();
    }

    /// <summary>
    /// Default label: a space before each capital that follows a non-capital ("MaxBounces" → "Max Bounces").
    /// </summary>
    internal static string Humanize(string s)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < s.Length; i++)
        {
            if (i > 0 && char.IsUpper(s[i]) && !char.IsUpper(s[i - 1])) sb.Append(' ');
            sb.Append(s[i]);
        }
        return sb.ToString();
    }

    public override string ToString() => $"{Identifier}: {Type.Name}";
}

/// <summary>Reflected type: the ordered set of [Prop] properties of a class.</summary>
public sealed class RnaStruct
{
    // Reflection is slow, so each type is scanned once and kept for the life of the process; ConcurrentDictionary
    // makes the cache safe to use from any thread.
    private static readonly ConcurrentDictionary<Type, RnaStruct> Cache = new();
    // Lookup by script identifier ("taper_angle") or C# name ("Taper"), case-insensitive.
    private readonly Dictionary<string, RnaProperty> _byId;

    private RnaStruct(Type type)
    {
        Type = type;
        Identifier = RnaProperty.ToSnake(type.Name);
        // Base-class properties first, then declaration order, then explicit Order.
        var chain = new List<Type>();
        for (var t = type; t != null && t != typeof(object); t = t.BaseType) chain.Insert(0, t);
        var props = new List<RnaProperty>();
        foreach (var t in chain)
            // MetadataToken order is the order the properties appear in the source file; GetProperties alone does not
            // guarantee any order.
            foreach (var pi in t.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly).OrderBy(p => p.MetadataToken))
            {
                var meta = pi.GetCustomAttribute<PropAttribute>(true);
                if (meta == null) continue;
                props.RemoveAll(p => p.Name == pi.Name); // overridden
                props.Add(new RnaProperty(pi, meta));
            }
        // Stable sort by Order: pair each property with its position so ties keep the order found above.
        Properties = props.Select((p, i) => (p, i)).OrderBy(x => x.p.Meta.Order).ThenBy(x => x.i).Select(x => x.p).ToList();
        _byId = new Dictionary<string, RnaProperty>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Properties) { _byId[p.Identifier] = p; _byId[p.Name] = p; }
    }

    public static RnaStruct For(Type t) => Cache.GetOrAdd(t, x => new RnaStruct(x));
    public static RnaStruct For<T>() => For(typeof(T));

    public Type Type { get; }
    public string Identifier { get; }
    public IReadOnlyList<RnaProperty> Properties { get; }
    public RnaProperty? Find(string idOrName) => _byId.TryGetValue(idOrName, out var p) ? p : null;
    public RnaProperty Get(string idOrName) => Find(idOrName) ?? throw new KeyNotFoundException($"{Type.Name} has no property '{idOrName}'.");
}

/// <summary>Conversion and path helpers for RNA.</summary>
public static class Rna
{
    /// <summary>Snapshot of all [Prop] values as JSON-ready primitives (for journal / redo / scripts).</summary>
    /// <remarks>
    /// Keyed by script identifier. Expressions are stored as their text, so replaying the snapshot re-evaluates them.
    /// </remarks>
    public static Dictionary<string, object?> Snapshot(object owner)
    {
        var d = new Dictionary<string, object?>();
        foreach (var p in RnaStruct.For(owner.GetType()).Properties)
        {
            var v = p.Get(owner);
            d[p.Identifier] = v is Expr e ? e.Text : v;
        }
        return d;
    }

    /// <summary>Applies a dictionary of values (identifiers or C# names) to an object.</summary>
    /// <remarks>
    /// An unknown name throws an <see cref="ArgumentException"/> listing the valid identifiers, which the console shows
    /// as the error.
    /// </remarks>
    public static void Apply(object owner, IReadOnlyDictionary<string, object?> values)
    {
        var s = RnaStruct.For(owner.GetType());
        foreach (var (k, v) in values)
        {
            var p = s.Find(k) ?? throw new ArgumentException($"{owner.GetType().Name} has no property '{k}'. Valid: {string.Join(", ", s.Properties.Select(x => x.Identifier))}");
            p.Set(owner, v);
        }
    }

    /// <summary>
    /// Converts a value from any source (console text, a number, a JSON element from a file or journal, a C# object)
    /// to <paramref name="target"/>. Numbers given as text may carry units ("10 mm", "1.5in", "45 deg") and are
    /// returned in base units (mm, radians) according to <paramref name="unit"/>. Tries the cases in order and falls
    /// back to a JSON round trip for structured types; throws (format, cast, JSON or expression exceptions) when
    /// nothing fits.
    /// </summary>
    public static object? Convert(object? value, Type target, UnitKind unit = UnitKind.None)
    {
        if (value is JsonElement je) return FromJson(je, target, unit);
        // null → default(T) for value types (0, false), null for references.
        if (value == null) return target.IsValueType ? Activator.CreateInstance(target) : null;
        if (target.IsInstanceOfType(value)) return value;
        // int? / double? / bool? targets: convert to the underlying type (null was handled above).
        var underlying = Nullable.GetUnderlyingType(target);
        if (underlying != null) return Convert(value, underlying, unit);

        // A number for an expression property becomes expression text with its unit spelled out, so it means the
        // same thing whatever the display unit is ("10 mm", angles written in degrees).
        if (target == typeof(Expr))
            return value switch
            {
                string s => new Expr(s),
                double d => new Expr(FormatNumber(d, unit)),
                float f => new Expr(FormatNumber(f, unit)),
                int i => new Expr(FormatNumber(i, unit)),
                _ => new Expr(System.Convert.ToString(value, CultureInfo.InvariantCulture) ?? "0"),
            };
        if (target == typeof(string)) return System.Convert.ToString(value, CultureInfo.InvariantCulture);
        if (target.IsEnum)
        {
            // Accepts the member name in any case, with or without spaces ("new body" → NewBody), or its number.
            if (value is string es) return Enum.Parse(target, es.Replace(" ", ""), ignoreCase: true);
            return Enum.ToObject(target, System.Convert.ToInt32(value, CultureInfo.InvariantCulture));
        }
        if (target == typeof(bool))
            return value is string bs ? bs.Trim().ToLowerInvariant() is "true" or "1" or "yes" or "on" : System.Convert.ToBoolean(value, CultureInfo.InvariantCulture);
        if (target == typeof(double) || target == typeof(float) || target == typeof(int) || target == typeof(long))
        {
            // Text is evaluated as a constant expression with units ("2 * 5 mm"); an Expr gives its last evaluated
            // value. Integers are rounded to nearest (midpoint to even), not truncated.
            double d = value is string ns ? ParseNumberWithUnit(ns, unit) : value is Expr ex ? ex.Value : System.Convert.ToDouble(value, CultureInfo.InvariantCulture);
            if (target == typeof(double)) return d;
            if (target == typeof(float)) return (float)d;
            if (target == typeof(int)) return (int)Math.Round(d);
            return (long)Math.Round(d);
        }
        // Colours come as hex text ("#D9D2C5").
        if (target == typeof(ColorRgba))
            return value is string cs ? ColorRgba.FromHex(cs) : throw new InvalidCastException($"Cannot convert {value.GetType().Name} to colour.");
        // Vectors: "(x, y, z)", "[x, y]" or any list of numbers; components are plain numbers (no units).
        if (target == typeof(Vec3d))
        {
            var arr = ToDoubles(value);
            return new Vec3d(arr[0], arr[1], arr[2]);
        }
        if (target == typeof(Vec2d))
        {
            var arr = ToDoubles(value);
            return new Vec2d(arr[0], arr[1]);
        }
        // Plane and axis references have a short text form for scripts: an origin plane/axis name, otherwise the id of
        // a construction plane/axis feature. Text starting with '{' is a full JSON object and is handled below.
        if (target == typeof(Data.PlaneRef) && value is string ps && !ps.TrimStart().StartsWith('{'))
            return ps.Trim().ToUpperInvariant() switch
            {
                "XY" => Data.PlaneRef.XY, "XZ" => Data.PlaneRef.XZ, "YZ" => Data.PlaneRef.YZ,
                _ => Data.PlaneRef.OfConstruction(ps.Trim()),
            };
        if (target == typeof(Data.AxisRef) && value is string axs && !axs.TrimStart().StartsWith('{'))
            return axs.Trim().ToUpperInvariant() switch
            {
                "X" => Data.AxisRef.X, "Y" => Data.AxisRef.Y, "Z" => Data.AxisRef.Z,
                _ => new Data.AxisRef { Kind = Data.AxisRefKind.Construction, FeatureId = axs.Trim() },
            };
        if (value is string js && (js.TrimStart().StartsWith('[') || js.TrimStart().StartsWith('{')))
            return JsonSerializer.Deserialize(js, target, Serialization.Json.Options);
        // Last resort: JSON round trip (e.g. anonymous objects → records).
        var json = JsonSerializer.Serialize(value, Serialization.Json.Options);
        return JsonSerializer.Deserialize(json, target, Serialization.Json.Options);
    }

    /// <summary>
    /// JSON scalars are unwrapped and sent back through <see cref="Convert"/> so they get the same unit and enum
    /// handling as console text; arrays and objects are deserialised directly (vectors from number arrays).
    /// </summary>
    private static object? FromJson(JsonElement je, Type target, UnitKind unit)
    {
        switch (je.ValueKind)
        {
            case JsonValueKind.String: return Convert(je.GetString(), target, unit);
            case JsonValueKind.Number: return Convert(je.GetDouble(), target, unit);
            case JsonValueKind.True: return Convert(true, target, unit);
            case JsonValueKind.False: return Convert(false, target, unit);
            case JsonValueKind.Null: return Convert(null, target, unit);
            default:
                if (target == typeof(Vec3d) || target == typeof(Vec2d)) return Convert(je.EnumerateArray().Select(x => x.GetDouble()).ToArray(), target, unit);
                return je.Deserialize(target, Serialization.Json.Options);
        }
    }

    private static double[] ToDoubles(object value) => value switch
    {
        double[] a => a,
        IEnumerable<double> e => e.ToArray(),
        string s => s.Trim('(', ')', '[', ']', ' ').Split(',', StringSplitOptions.TrimEntries).Select(x => double.Parse(x, CultureInfo.InvariantCulture)).ToArray(),
        IEnumerable e => e.Cast<object>().Select(o => System.Convert.ToDouble(o, CultureInfo.InvariantCulture)).ToArray(),
        _ => throw new InvalidCastException($"Cannot convert {value.GetType().Name} to a vector."),
    };

    // Base-unit number to expression text: lengths as mm, angles converted from radians to degrees. G10 (ten
    // significant digits) drops floating-point noise such as 9.999999999999998 but is not an exact round trip of
    // every double.
    private static string FormatNumber(double d, UnitKind unit) => unit switch
    {
        UnitKind.Length => d.ToString("G10", CultureInfo.InvariantCulture) + " mm",
        UnitKind.Angle => MathX.Deg(d).ToString("G10", CultureInfo.InvariantCulture) + " deg",
        _ => d.ToString("G10", CultureInfo.InvariantCulture),
    };

    /// <summary>Parses "10", "10 mm", "1.5in", "45 deg" or a full expression (no parameters) into base units.</summary>
    public static double ParseNumberWithUnit(string s, UnitKind unit) => ExpressionEvaluator.EvaluateConstant(s, unit);
}
