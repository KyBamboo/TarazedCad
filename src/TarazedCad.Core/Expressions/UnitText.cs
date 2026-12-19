using System.Globalization;
using System.Text.RegularExpressions;
using TarazedCad.Util;

namespace TarazedCad.Core.Expressions;

/// <summary>
/// How lengths meet the design's display unit (Document Settings → Units) in the places people read and type them.
/// </summary>
/// <remarks>
/// Stored expressions keep their own units: "20 mm" stays exactly 20 mm when the design is switched to inches, so
/// changing the display unit never moves geometry. Two things follow the display unit instead:
/// <list type="bullet">
/// <item>what is shown: a plain value such as "20 mm" is shown as "0.7874 in" in an inch design
/// (<see cref="LengthForDisplay"/>), without a separate "= ..." conversion next to it;</item>
/// <item>what a bare number typed into a length box means: in an inch design "2" is 2 in, and is stored as "2 in"
/// so it keeps that meaning (<see cref="LengthFromInput"/>). Scripts are not affected: a bare number in a script is
/// still millimetres.</item>
/// </list>
/// Formulas ("d1 * 2", "10 in + 3 mm") are left exactly as typed.
/// </remarks>
public static class UnitText
{
    /// <summary>A plain value: a number with an optional unit word ("20", "20 mm", "0.5in", "1e-3 m").</summary>
    private static readonly Regex Literal = new(@"^\s*([-+]?(?:\d+\.?\d*|\.\d+)(?:[eE][-+]?\d+)?)\s*([A-Za-z°""']*)\s*$", RegexOptions.Compiled);

    /// <summary>Decimals shown for a unit: 3 for millimetres, 4 for the larger units (0.0001 in ≈ 2.5 µm).</summary>
    public static int Decimals(string unit) => unit == "mm" ? 3 : 4;

    /// <summary>A length in millimetres written in <paramref name="unit"/>, e.g. 25.4 → "1 in".</summary>
    public static string FormatLength(double mm, string unit) => Units.Format(mm, unit, Decimals(unit));

    /// <summary>
    /// A length written so that what is read is what it is: at the usual number of decimals where that says all of
    /// it, and to six where it does not (a radius of 50.49934 mm reads "50.49934 mm", not "50.499 mm").
    /// </summary>
    public static string FormatExact(double mm, string unit)
    {
        double shown = mm / Units.Get(unit).ToBase;
        return Math.Abs(shown - Math.Round(shown, Decimals(unit))) <= 1e-9 * Math.Max(1, Math.Abs(shown)) ? FormatLength(mm, unit) : Units.Format(mm, unit, 6);
    }

    /// <summary>True when the text is a plain value (a number with an optional unit), not a formula.</summary>
    public static bool IsPlainValue(string text) => Literal.IsMatch(text);

    /// <summary>
    /// The text to show for a stored length expression: a plain value is converted to the display unit ("20 mm" →
    /// "0.7874 in"; a bare stored number has always meant millimetres); anything else is returned unchanged.
    /// </summary>
    public static string LengthForDisplay(string text, string unit)
    {
        var m = Literal.Match(text ?? "");
        if (!m.Success || !Units.TryGet(unit, out var display) || display.Kind != UnitKind.Length) return text ?? "";
        var u = m.Groups[2].Value;
        if (string.Equals(u, unit, StringComparison.Ordinal)) return text!.Trim();
        var v = double.Parse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture);
        double mm;
        if (u.Length == 0) mm = v;
        else if (Units.TryGet(u, out var def) && def.Kind == UnitKind.Length) mm = v * def.ToBase;
        else return text!;
        return FormatLength(mm, unit);
    }

    /// <summary>
    /// What typed text for a length should be stored as: in a design shown in units other than millimetres, a bare
    /// number gets the display unit ("2" → "2 in"), and unit-free arithmetic is evaluated and stored as a value in
    /// the display unit ("2 + 3" → "5 in"). Text with units or parameter names is stored as typed.
    /// </summary>
    /// <param name="evaluate">Evaluates an expression against the design's parameters (optional).</param>
    public static string LengthFromInput(string text, string unit, Func<string, Quantity>? evaluate = null)
    {
        if (string.IsNullOrWhiteSpace(text) || unit == "mm" || !Units.TryGet(unit, out var display) || display.Kind != UnitKind.Length)
            return text;
        var m = Literal.Match(text);
        if (m.Success) return m.Groups[2].Value.Length == 0 ? $"{m.Groups[1].Value} {unit}" : text;
        if (evaluate == null) return text;
        try
        {
            var q = evaluate(text);
            if (q.Dimensionless && q.Bare) return Units.Format(q.Value * display.ToBase, unit, 6);
        }
        catch (ExpressionException) { }
        return text;
    }
}
