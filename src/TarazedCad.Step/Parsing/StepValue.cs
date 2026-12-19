using System.Globalization;
using System.Runtime.CompilerServices;

namespace TarazedCad.Step.Parsing;

/// <summary>Kind of a Part 21 parameter value.</summary>
internal enum StepValueKind : byte
{
    /// <summary><c>$</c>: unset optional attribute.</summary>
    Missing,
    /// <summary><c>*</c>: attribute redeclared as derived.</summary>
    Derived,
    Integer,
    Real,
    String,
    /// <summary>Enumeration or boolean/logical such as <c>.T.</c> or <c>.MILLI.</c> (stored without dots).</summary>
    Enum,
    /// <summary>Entity instance reference <c>#123</c>.</summary>
    Ref,
    List,
    /// <summary>Typed parameter such as <c>LENGTH_MEASURE(1.)</c>.</summary>
    Typed,
    /// <summary>Binary literal <c>"0FF"</c> (kept as its hex text).</summary>
    Binary,
}

/// <summary>A typed parameter <c>NAME(value)</c> (select-type disambiguation).</summary>
internal sealed class StepTyped
{
    public StepTyped(string name, StepValue[] args) { Name = name; Args = args; }
    public string Name { get; }
    public StepValue[] Args { get; }
    public StepValue Value => Args.Length > 0 ? Args[0] : default;
}

/// <summary>
/// One parameter of an entity instance. A compact tagged union: numbers and references live in a
/// 64-bit payload, strings/lists/typed parameters in an object slot.
/// </summary>
internal readonly struct StepValue
{
    // _bits holds integers, reference ids and bit-cast reals; _obj strings, enums, lists, typed values and binaries.
    private readonly long _bits;
    private readonly object? _obj;
    public readonly StepValueKind Kind;

    private StepValue(StepValueKind kind, long bits, object? obj) { Kind = kind; _bits = bits; _obj = obj; }

    public static readonly StepValue Missing = new(StepValueKind.Missing, 0, null);
    public static readonly StepValue DerivedValue = new(StepValueKind.Derived, 0, null);
    public static StepValue FromInteger(long v) => new(StepValueKind.Integer, v, null);
    public static StepValue FromReal(double v) => new(StepValueKind.Real, BitConverter.DoubleToInt64Bits(v), null);
    public static StepValue FromString(string s) => new(StepValueKind.String, 0, s);
    public static StepValue FromEnum(string s) => new(StepValueKind.Enum, 0, s);
    public static StepValue FromRef(long id) => new(StepValueKind.Ref, id, null);
    public static StepValue FromList(StepValue[] items) => new(StepValueKind.List, 0, items);
    public static StepValue FromTyped(StepTyped t) => new(StepValueKind.Typed, 0, t);
    public static StepValue FromBinary(string hex) => new(StepValueKind.Binary, 0, hex);

    /// <summary>True for $ and * (no value given).</summary>
    public bool IsMissing => Kind is StepValueKind.Missing or StepValueKind.Derived;
    public bool IsRef => Kind == StepValueKind.Ref;
    public bool IsList => Kind == StepValueKind.List;
    public bool IsNumber => Kind is StepValueKind.Integer or StepValueKind.Real || (Kind == StepValueKind.Typed && ((StepTyped)_obj!).Value.IsNumber);

    /// <summary>Referenced instance id (0 if not a reference).</summary>
    public long RefId => Kind == StepValueKind.Ref ? _bits : (Kind == StepValueKind.Typed ? ((StepTyped)_obj!).Value.RefId : 0);

    /// <summary>Numeric value; integers widen, typed parameters unwrap, anything else yields <paramref name="fallback"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public double AsDouble(double fallback = double.NaN) => Kind switch
    {
        StepValueKind.Real => BitConverter.Int64BitsToDouble(_bits),
        StepValueKind.Integer => _bits,
        StepValueKind.Typed => ((StepTyped)_obj!).Value.AsDouble(fallback),
        _ => fallback,
    };

    /// <summary>
    /// Integer value; reals are rounded, typed parameters unwrap, anything else gives <paramref name="fallback"/>.
    /// </summary>
    public long AsLong(long fallback = 0) => Kind switch
    {
        StepValueKind.Integer => _bits,
        StepValueKind.Real => (long)Math.Round(BitConverter.Int64BitsToDouble(_bits)),
        StepValueKind.Typed => ((StepTyped)_obj!).Value.AsLong(fallback),
        _ => fallback,
    };

    public int AsInt(int fallback = 0) => (int)AsLong(fallback);

    /// <summary>String value (typed parameters unwrap); null when not a string.</summary>
    public string? AsString() => Kind switch
    {
        StepValueKind.String => (string)_obj!,
        StepValueKind.Typed => ((StepTyped)_obj!).Value.AsString(),
        _ => null,
    };

    /// <summary>Enumeration text without the dots, e.g. "T", "MILLI"; null when not an enumeration.</summary>
    public string? AsEnum() => Kind switch
    {
        StepValueKind.Enum => (string)_obj!,
        StepValueKind.Typed => ((StepTyped)_obj!).Value.AsEnum(),
        _ => null,
    };

    /// <summary>Interprets a BOOLEAN/LOGICAL (.T./.F./.U.), returning <paramref name="fallback"/> for unknown.</summary>
    public bool AsBool(bool fallback = true)
    {
        var e = AsEnum();
        return e switch { "T" or "TRUE" => true, "F" or "FALSE" => false, _ => fallback };
    }

    /// <summary>Items of a list (typed parameters unwrap); an empty array for anything else.</summary>
    public StepValue[] AsList() => Kind switch
    {
        StepValueKind.List => (StepValue[])_obj!,
        StepValueKind.Typed => ((StepTyped)_obj!).Value.AsList(),
        _ => Array.Empty<StepValue>(),
    };

    public StepTyped? AsTyped() => Kind == StepValueKind.Typed ? (StepTyped)_obj! : null;

    public string? AsBinary() => Kind == StepValueKind.Binary ? (string)_obj! : null;

    public override string ToString() => Kind switch
    {
        StepValueKind.Missing => "$",
        StepValueKind.Derived => "*",
        StepValueKind.Integer => _bits.ToString(CultureInfo.InvariantCulture),
        StepValueKind.Real => AsDouble().ToString("R", CultureInfo.InvariantCulture),
        StepValueKind.String => "'" + (string)_obj! + "'",
        StepValueKind.Enum => "." + (string)_obj! + ".",
        StepValueKind.Ref => "#" + _bits.ToString(CultureInfo.InvariantCulture),
        StepValueKind.List => "(" + string.Join(",", ((StepValue[])_obj!).Select(v => v.ToString())) + ")",
        StepValueKind.Typed => ((StepTyped)_obj!).Name + "(" + string.Join(",", ((StepTyped)_obj!).Args.Select(v => v.ToString())) + ")",
        StepValueKind.Binary => "\"" + (string)_obj! + "\"",
        _ => "?",
    };
}

/// <summary>One partial entity value of a complex instance, or the single value of a simple instance.</summary>
internal sealed class StepPart
{
    public StepPart(string type, StepValue[] args) { Type = type; Args = args; }
    /// <summary>Upper-case entity type name (interned).</summary>
    public string Type { get; }
    public StepValue[] Args { get; }
}

/// <summary>A parsed entity instance <c>#id = TYPE(...)</c> or complex <c>#id = (A(...) B(...))</c>.</summary>
internal sealed class StepEntity
{
    private static readonly StepPart[] NoParts = Array.Empty<StepPart>();

    public StepEntity(long id, string type, StepValue[] args)
    {
        Id = id; Type = type; Args = args; Parts = NoParts;
    }

    public StepEntity(long id, StepPart[] parts)
    {
        Id = id; Parts = parts; Type = parts.Length > 0 ? parts[0].Type : ""; Args = Array.Empty<StepValue>();
        IsComplex = true;
    }

    public long Id { get; }
    /// <summary>Type name of a simple instance; the first partial type of a complex instance.</summary>
    public string Type { get; }
    /// <summary>Arguments of a simple instance (empty for complex instances).</summary>
    public StepValue[] Args { get; }
    /// <summary>Partial entity values of a complex instance (empty for simple instances).</summary>
    public StepPart[] Parts { get; }
    public bool IsComplex { get; }

    /// <summary>True if this instance is (or, for a complex instance, contains) the given type.</summary>
    public bool Is(string type)
    {
        if (!IsComplex) return string.Equals(Type, type, StringComparison.Ordinal);
        foreach (var p in Parts) if (string.Equals(p.Type, type, StringComparison.Ordinal)) return true;
        return false;
    }

    /// <summary>True if the instance has any of the given types.</summary>
    public bool IsAny(params string[] types)
    {
        foreach (var t in types) if (Is(t)) return true;
        return false;
    }

    /// <summary>Arguments of the named partial value of a complex instance (or of a simple instance of that type).</summary>
    public StepValue[]? PartArgs(string type)
    {
        if (!IsComplex) return string.Equals(Type, type, StringComparison.Ordinal) ? Args : null;
        foreach (var p in Parts) if (string.Equals(p.Type, type, StringComparison.Ordinal)) return p.Args;
        return null;
    }

    /// <summary>Simple-instance argument by index, or <see cref="StepValue.Missing"/> when absent.</summary>
    public StepValue Arg(int i) => i >= 0 && i < Args.Length ? Args[i] : StepValue.Missing;

    /// <summary>The <c>name</c> attribute (first argument) of a representation item, or "".</summary>
    public string Name
    {
        get
        {
            if (!IsComplex) return Args.Length > 0 ? Args[0].AsString() ?? "" : "";
            var ri = PartArgs("REPRESENTATION_ITEM");
            return ri is { Length: > 0 } ? ri[0].AsString() ?? "" : "";
        }
    }

    public override string ToString() => IsComplex
        ? $"#{Id}=(" + string.Join(" ", Parts.Select(p => p.Type + "(" + string.Join(",", p.Args.Select(a => a.ToString())) + ")")) + ")"
        : $"#{Id}={Type}(" + string.Join(",", Args.Select(a => a.ToString())) + ")";
}
