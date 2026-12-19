using System.Globalization;

namespace TarazedCad.Util;

public enum UnitKind { None, Length, Angle, Area, Volume, Mass, Count }

/// <summary>
/// Unit table. Internal storage is millimetres for length and radians for angles; every unit here
/// converts to those base values via <see cref="ToBase"/>.
/// </summary>
public static class Units
{
    /// <summary>
    /// One unit: multiply a value in this unit by <c>ToBase</c> to get mm (length) or radians (angle).
    /// </summary>
    public sealed record UnitDef(string Symbol, UnitKind Kind, double ToBase, string[] Aliases);

    private static readonly UnitDef[] Table =
    {
        new("mm", UnitKind.Length, 1.0, new[] { "millimeter", "millimeters", "millimetre" }),
        new("cm", UnitKind.Length, 10.0, new[] { "centimeter", "centimeters" }),
        new("m", UnitKind.Length, 1000.0, new[] { "meter", "meters", "metre" }),
        new("um", UnitKind.Length, 0.001, new[] { "µm", "micron", "microns" }),
        new("in", UnitKind.Length, 25.4, new[] { "inch", "inches", "\"" }),
        new("ft", UnitKind.Length, 304.8, new[] { "foot", "feet", "'" }),
        new("mil", UnitKind.Length, 0.0254, new[] { "thou" }),
        new("deg", UnitKind.Angle, Math.PI / 180.0, new[] { "°", "degree", "degrees" }),
        new("rad", UnitKind.Angle, 1.0, new[] { "radian", "radians" }),
    };

    // Symbols and aliases are matched case-sensitively (Ordinal), so "MM" or "In" are not recognised.
    private static readonly Dictionary<string, UnitDef> Lookup = BuildLookup();

    private static Dictionary<string, UnitDef> BuildLookup()
    {
        var d = new Dictionary<string, UnitDef>(StringComparer.Ordinal);
        foreach (var u in Table) { d[u.Symbol] = u; foreach (var a in u.Aliases) d[a] = u; }
        return d;
    }

    public static bool TryGet(string symbol, out UnitDef def) => Lookup.TryGetValue(symbol, out def!);
    public static IEnumerable<UnitDef> All => Table;

    public static UnitDef Get(string symbol) => TryGet(symbol, out var d) ? d : throw new ArgumentException($"Unknown unit '{symbol}'.");

    /// <summary>Formats a base-unit value in the given display unit, e.g. 25.4 → "1 in".</summary>
    public static string Format(double baseValue, string displayUnit, int decimals = 3)
    {
        var u = Get(displayUnit);
        var v = baseValue / u.ToBase;
        var s = Math.Round(v, decimals).ToString("0." + new string('#', Math.Max(decimals, 1)), CultureInfo.InvariantCulture);
        return u.Kind == UnitKind.Angle && u.Symbol == "deg" ? s + " deg" : $"{s} {u.Symbol}";
    }

    public static string DefaultUnit(UnitKind kind) => kind switch
    {
        UnitKind.Length => "mm",
        UnitKind.Angle => "deg",
        _ => "",
    };
}

/// <summary>Short, human-friendly unique IDs for datablocks and features.</summary>
public static class IdGen
{
    // Seeded from the clock so IDs from separate sessions rarely collide. Each ID is the next counter value
    // (low 44 bits, hex) followed by 4 random hex digits; Interlocked keeps it unique across threads.
    private static long _counter = DateTime.UtcNow.Ticks;
    public static string New(string prefix = "") => prefix + Convert.ToString(Interlocked.Increment(ref _counter) & 0xFFFFFFFFFFFL, 16) + Random.Shared.Next(0x1000, 0xFFFF).ToString("x");
}
