using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using TarazedCad.Mathematics;
using TarazedCad.Util;

namespace TarazedCad.Core.Expressions;

/// <summary>
/// A parametric value: expression text such as "width / 2 + 3 mm", optionally published as a
/// model parameter (<see cref="ParamName"/>, e.g. "d4") that other expressions can reference — the
/// Fusion 360 parameters model. <see cref="Value"/> caches the last evaluated result in base units.
/// </summary>
[JsonConverter(typeof(ExprJsonConverter))]
public sealed class Expr
{
    public Expr(string text, string? paramName = null) { Text = string.IsNullOrWhiteSpace(text) ? "0" : text.Trim(); ParamName = paramName; }
    /// <summary>The expression as typed (trimmed; empty text becomes "0"). Immutable: edits make a new Expr.</summary>
    public string Text { get; }
    /// <summary>
    /// Model parameter name ("d4") under which this value is published, or null; kept across text edits.
    /// </summary>
    public string? ParamName { get; set; }
    /// <summary>Last evaluated value in base units (mm / rad); NaN until evaluated.</summary>
    [JsonIgnore] public double Value { get; set; } = double.NaN;
    [JsonIgnore] public string? Error { get; set; }
    /// <summary>Lets feature defaults be written as text: <c>Expr Distance { get; set; } = "10 mm";</c></summary>
    public static implicit operator Expr(string s) => new(s);
    // Number to expression text with an explicit unit (Mm: millimetres, Deg: degrees, Num: unitless).
    public static Expr Mm(double v) => new(v.ToString("G10", CultureInfo.InvariantCulture) + " mm");
    public static Expr Deg(double v) => new(v.ToString("G10", CultureInfo.InvariantCulture) + " deg");
    public static Expr Num(double v) => new(v.ToString("G10", CultureInfo.InvariantCulture));
    public Expr WithText(string text) => new(text, ParamName);
    public override string ToString() => ParamName != null ? $"{ParamName} = {Text}" : Text;
}

/// <summary>
/// JSON form of <see cref="Expr"/>: a plain string when it has no parameter name, else
/// <c>{"n": "d4", "e": "10 mm"}</c>. Reading also accepts a bare JSON number (as unitless text) and skips unknown
/// object members.
/// </summary>
public sealed class ExprJsonConverter : JsonConverter<Expr>
{
    public override Expr Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String) return new Expr(reader.GetString() ?? "0");
        if (reader.TokenType == JsonTokenType.Number) return new Expr(reader.GetDouble().ToString("G17", CultureInfo.InvariantCulture));
        if (reader.TokenType != JsonTokenType.StartObject) throw new JsonException("Expected expression string or object.");
        string text = "0"; string? name = null;
        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            var prop = reader.GetString(); reader.Read();
            if (prop == "e") text = reader.GetString() ?? "0";
            else if (prop == "n") name = reader.GetString();
            else reader.Skip();
        }
        return new Expr(text, name);
    }

    public override void Write(Utf8JsonWriter writer, Expr value, JsonSerializerOptions options)
    {
        if (value.ParamName == null) { writer.WriteStringValue(value.Text); return; }
        writer.WriteStartObject();
        writer.WriteString("n", value.ParamName);
        writer.WriteString("e", value.Text);
        writer.WriteEndObject();
    }
}

/// <summary>Value with dimensions: length exponent, angle exponent, and whether it is a bare (unit-less) literal.</summary>
/// <remarks>
/// A tiny dimensional-analysis type. <see cref="Value"/> is in base units (mm^Length · rad^Angle), so "2 in" is
/// Value 50.8, Length 1. Multiplying adds exponents and dividing subtracts them; adding requires equal exponents.
/// <see cref="Bare"/> marks a number typed without a unit ("5"), which may still take on a unit from context
/// (5 + 2 mm = 7 mm); a derived unitless value such as pi or a ratio of two lengths is not bare.
/// </remarks>
public readonly record struct Quantity(double Value, int Length, int Angle, bool Bare)
{
    public bool Dimensionless => Length == 0 && Angle == 0;
    public static Quantity Number(double v) => new(v, 0, 0, true);
    public static Quantity OfKind(double baseValue, UnitKind kind) => kind switch
    {
        UnitKind.Length => new(baseValue, 1, 0, false),
        UnitKind.Area => new(baseValue, 2, 0, false),
        UnitKind.Volume => new(baseValue, 3, 0, false),
        UnitKind.Angle => new(baseValue, 0, 1, false),
        _ => new(baseValue, 0, 0, false),
    };
    // For error messages: "unitless", "length", "length^2", "length·angle^-1", ...
    public string DimensionText => Length == 0 && Angle == 0 ? "unitless" : string.Join("·", new[] { Length != 0 ? (Length == 1 ? "length" : $"length^{Length}") : null, Angle != 0 ? (Angle == 1 ? "angle" : $"angle^{Angle}") : null }.Where(x => x != null));
}

public sealed class ExpressionException : Exception
{
    public ExpressionException(string message) : base(message) { }
}

/// <summary>
/// Unit-aware expression evaluator (Fusion parameter syntax):
/// numbers with units ("10 mm", "2.5in", "30 deg", "1 m"), parameter names, + - * / ^ %,
/// parentheses, functions sin cos tan asin acos atan atan2 sqrt abs min max floor ceil round
/// log ln exp if, constants PI E. Bare numbers adopt the units they are combined with; a bare final
/// result is interpreted in the expected unit (mm for lengths, degrees for angles).
/// </summary>
/// <remarks>
/// A recursive-descent parser that evaluates while it parses (no syntax tree is built). Each Parse* method handles one
/// precedence level and calls the next tighter one, lowest first:
/// comparison (== != &lt; &gt; &lt;= &gt;=) → additive (+ -) → multiplicative (* / %) → unary (- + !) →
/// power (^, right-associative, so -2^2 = -4) → primary (number with optional unit, parameter, function call,
/// parenthesised expression). Comparisons give 1 or 0; == and != use an absolute tolerance of 1e-9 in base units.
/// Not thread-safe: one instance holds the text and position of the expression being parsed.
/// </remarks>
public sealed class ExpressionEvaluator
{
    // Resolves a parameter name to its value; null = unknown name.
    private readonly Func<string, Quantity?> _lookup;
    private string _src = "";
    private int _pos;

    public ExpressionEvaluator(Func<string, Quantity?> lookup) { _lookup = lookup; }

    /// <summary>Evaluates text in a context with no parameters.</summary>
    public static double EvaluateConstant(string text, UnitKind expected) => new ExpressionEvaluator(_ => null).Evaluate(text, expected);

    /// <summary>Evaluates to a base-unit double for the expected kind; throws <see cref="ExpressionException"/>.</summary>
    public double Evaluate(string text, UnitKind expected) => Coerce(EvaluateQuantity(text), expected);

    /// <summary>
    /// Evaluates text to a value with its dimensions (no conversion to an expected kind); throws on any error.
    /// </summary>
    public Quantity EvaluateQuantity(string text)
    {
        _src = text ?? ""; _pos = 0;
        if (string.IsNullOrWhiteSpace(_src)) throw new ExpressionException("Empty expression.");
        var q = ParseComparison();
        SkipWs();
        if (_pos < _src.Length) throw new ExpressionException($"Unexpected '{_src[_pos]}' at position {_pos + 1}.");
        if (double.IsNaN(q.Value) || double.IsInfinity(q.Value)) throw new ExpressionException("Result is not a finite number.");
        return q;
    }

    /// <summary>Converts a quantity to the expected kind using Fusion's defaults for bare numbers.</summary>
    public static double Coerce(Quantity q, UnitKind expected)
    {
        switch (expected)
        {
            case UnitKind.Length:
                if (q.Length == 1 && q.Angle == 0) return q.Value;
                if (q.Dimensionless) return q.Value; // bare → mm
                throw new ExpressionException($"Expected a length but got {q.DimensionText}.");
            case UnitKind.Area:
                if (q.Length == 2 && q.Angle == 0) return q.Value;
                if (q.Dimensionless) return q.Value;
                throw new ExpressionException($"Expected an area but got {q.DimensionText}.");
            case UnitKind.Volume:
                if (q.Length == 3 && q.Angle == 0) return q.Value;
                if (q.Dimensionless) return q.Value;
                throw new ExpressionException($"Expected a volume but got {q.DimensionText}.");
            case UnitKind.Angle:
                if (q.Angle == 1 && q.Length == 0) return q.Value;
                if (q.Dimensionless) return q.Bare ? MathX.Rad(q.Value) : q.Value; // bare → degrees, derived (pi/4) → radians
                throw new ExpressionException($"Expected an angle but got {q.DimensionText}.");
            default:
                if (q.Dimensionless) return q.Value;
                throw new ExpressionException($"Expected a plain number but got {q.DimensionText}.");
        }
    }

    /// <summary>Parameter names referenced by an expression (for dependency ordering and cycle checks).</summary>
    public static IReadOnlyList<string> References(string text)
    {
        // A lexical scan, not a parse: every identifier is a reference unless it is followed by '(' (a function),
        // is a unit right after a number ("10 mm"), or is a built-in constant. Each name is listed once.
        var refs = new List<string>();
        int i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            if (char.IsLetter(c) || c == '_')
            {
                int s = i;
                while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] == '_')) i++;
                var id = text[s..i];
                int j = i; while (j < text.Length && char.IsWhiteSpace(text[j])) j++;
                bool isCall = j < text.Length && text[j] == '(';
                bool precededByNumber = s > 0 && IsUnitPosition(text, s);
                if (!isCall && !precededByNumber && !IsConstant(id) && !refs.Contains(id)) refs.Add(id);
            }
            else i++;
        }
        return refs;
    }

    // True when the identifier at identStart follows a digit or '.' (spaces allowed between) and names a known unit.
    private static bool IsUnitPosition(string text, int identStart)
    {
        int k = identStart - 1;
        while (k >= 0 && text[k] == ' ') k--;
        return k >= 0 && (char.IsDigit(text[k]) || text[k] == '.') && Units.TryGet(ReadIdent(text, identStart), out _);
    }

    private static string ReadIdent(string text, int s)
    {
        int i = s;
        while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] == '_')) i++;
        return text[s..i];
    }

    private static bool IsConstant(string id) => id.Equals("pi", StringComparison.OrdinalIgnoreCase) || id.Equals("e", StringComparison.Ordinal) || id == "E" || id.Equals("true", StringComparison.OrdinalIgnoreCase) || id.Equals("false", StringComparison.OrdinalIgnoreCase);

    // ---------------- parser ----------------

    private void SkipWs() { while (_pos < _src.Length && char.IsWhiteSpace(_src[_pos])) _pos++; }
    // Consumes s if the text continues with it (after whitespace). Callers test longer operators first ("<=" before
    // "<") so a two-character operator is not split.
    private bool Match(string s)
    {
        SkipWs();
        if (string.CompareOrdinal(_src, _pos, s, 0, s.Length) == 0) { _pos += s.Length; return true; }
        return false;
    }

    private Quantity ParseComparison()
    {
        var a = ParseAdditive();
        while (true)
        {
            string? op = null;
            foreach (var o in new[] { "==", "!=", "<=", ">=", "<", ">" }) if (Match(o)) { op = o; break; }
            if (op == null) return a;
            var b = ParseAdditive();
            (a, b) = Unify(a, b);
            // Equality within 1e-9 (base units: mm or rad); <= and >= allow 1e-12 of rounding error.
            bool r = op switch { "==" => Math.Abs(a.Value - b.Value) < 1e-9, "!=" => Math.Abs(a.Value - b.Value) >= 1e-9, "<" => a.Value < b.Value, ">" => a.Value > b.Value, "<=" => a.Value <= b.Value + 1e-12, _ => a.Value >= b.Value - 1e-12 };
            a = Quantity.Number(r ? 1 : 0);
        }
    }

    private Quantity ParseAdditive()
    {
        var a = ParseMultiplicative();
        while (true)
        {
            if (Match("+")) { var b = ParseMultiplicative(); (a, b) = Unify(a, b); a = a with { Value = a.Value + b.Value, Bare = a.Bare && b.Bare }; }
            else if (Match("-")) { var b = ParseMultiplicative(); (a, b) = Unify(a, b); a = a with { Value = a.Value - b.Value, Bare = a.Bare && b.Bare }; }
            else return a;
        }
    }

    /// <summary>
    /// Makes two operands addable: a bare number adopts the other's dimension in default units
    /// (mm for lengths, degrees for angles).
    /// </summary>
    private static (Quantity, Quantity) Unify(Quantity a, Quantity b)
    {
        if (a.Length == b.Length && a.Angle == b.Angle) return (a, b);
        if (a.Bare && a.Dimensionless) return (Adopt(a, b), b);
        if (b.Bare && b.Dimensionless) return (a, Adopt(b, a));
        throw new ExpressionException($"Cannot add {a.DimensionText} and {b.DimensionText}.");
    }

    // A bare number taking on another operand's dimension. Lengths need no conversion (the number is already mm);
    // angles are read as degrees and converted to radians. Other dimensions (areas, length·angle) take the number
    // as already in base units.
    private static Quantity Adopt(Quantity bare, Quantity like)
    {
        var v = bare.Value;
        if (like.Angle == 1 && like.Length == 0) v = MathX.Rad(v); // degrees by default
        return new Quantity(v, like.Length, like.Angle, false);
    }

    private Quantity ParseMultiplicative()
    {
        var a = ParseUnary();
        while (true)
        {
            // * and / combine dimensions (exponents add or subtract), so 2 mm * 3 mm is an area; % needs matching
            // dimensions like + and -.
            if (Match("*")) { var b = ParseUnary(); a = new Quantity(a.Value * b.Value, a.Length + b.Length, a.Angle + b.Angle, a.Bare && b.Bare); }
            else if (Match("/")) { var b = ParseUnary(); if (b.Value == 0) throw new ExpressionException("Division by zero."); a = new Quantity(a.Value / b.Value, a.Length - b.Length, a.Angle - b.Angle, a.Bare && b.Bare); }
            else if (Match("%")) { var b = ParseUnary(); (a, b) = Unify(a, b); a = a with { Value = a.Value % b.Value }; }
            else return a;
        }
    }

    private Quantity ParseUnary()
    {
        if (Match("-")) { var q = ParseUnary(); return q with { Value = -q.Value }; }
        if (Match("+")) return ParseUnary();
        if (Match("!")) { var q = ParseUnary(); return Quantity.Number(q.Value == 0 ? 1 : 0); }
        return ParsePower();
    }

    private Quantity ParsePower()
    {
        var a = ParsePrimary();
        if (Match("^"))
        {
            var b = ParseUnary();
            if (!b.Dimensionless) throw new ExpressionException("Exponent must be unitless.");
            // Unit exponents scale with the power: (mm²)^0.5 = mm is fine, mm^0.5 is not representable.
            var l = a.Length * b.Value; var an = a.Angle * b.Value;
            if (Math.Abs(l - Math.Round(l)) > 1e-9 || Math.Abs(an - Math.Round(an)) > 1e-9) throw new ExpressionException("Exponent produces fractional units.");
            return new Quantity(Math.Pow(a.Value, b.Value), (int)Math.Round(l), (int)Math.Round(an), a.Bare);
        }
        return a;
    }

    private Quantity ParsePrimary()
    {
        SkipWs();
        if (_pos >= _src.Length) throw new ExpressionException("Unexpected end of expression.");
        var c = _src[_pos];
        if (c == '(')
        {
            _pos++;
            var q = ParseComparison();
            if (!Match(")")) throw new ExpressionException("Missing ')'.");
            return ParseOptionalUnit(q);
        }
        if (char.IsDigit(c) || c == '.')
        {
            int s = _pos;
            while (_pos < _src.Length && (char.IsDigit(_src[_pos]) || _src[_pos] == '.')) _pos++;
            // Scientific notation: 'e'/'E' counts as an exponent only when a digit (or a sign and a digit) follows
            // ("2e3" = 2000, "1.5e-2"); otherwise the letters are left for unit parsing.
            if (_pos < _src.Length && (_src[_pos] == 'e' || _src[_pos] == 'E') && _pos + 1 < _src.Length && (char.IsDigit(_src[_pos + 1]) || ((_src[_pos + 1] == '-' || _src[_pos + 1] == '+') && _pos + 2 < _src.Length && char.IsDigit(_src[_pos + 2]))))
            {
                _pos += 2;
                while (_pos < _src.Length && char.IsDigit(_src[_pos])) _pos++;
            }
            if (!double.TryParse(_src.AsSpan(s, _pos - s), NumberStyles.Float, CultureInfo.InvariantCulture, out var v))
                throw new ExpressionException($"Bad number '{_src[s.._pos]}'.");
            return ParseOptionalUnit(Quantity.Number(v));
        }
        if (char.IsLetter(c) || c == '_' || c == '°')
        {
            int s = _pos;
            while (_pos < _src.Length && (char.IsLetterOrDigit(_src[_pos]) || _src[_pos] == '_')) _pos++;
            var id = _src[s.._pos];
            SkipWs();
            if (_pos < _src.Length && _src[_pos] == '(')
            {
                _pos++;
                var args = new List<Quantity>();
                if (!Match(")"))
                {
                    do args.Add(ParseComparison()); while (Match(","));
                    if (!Match(")")) throw new ExpressionException($"Missing ')' after arguments of {id}.");
                }
                return CallFunction(id, args);
            }
            // Constants are checked before parameters, so a parameter cannot be named pi, e, true or false usefully.
            // pi and e are not bare: pi/4 in an angle field means π/4 radians, not π/4 degrees.
            if (id.Equals("pi", StringComparison.OrdinalIgnoreCase)) return new Quantity(Math.PI, 0, 0, false);
            if (id == "E" || id == "e") return new Quantity(Math.E, 0, 0, false);
            if (id.Equals("true", StringComparison.OrdinalIgnoreCase)) return Quantity.Number(1);
            if (id.Equals("false", StringComparison.OrdinalIgnoreCase)) return Quantity.Number(0);
            var p = _lookup(id);
            if (p is { } pv) return pv;
            throw new ExpressionException($"Unknown parameter '{id}'.");
        }
        throw new ExpressionException($"Unexpected '{c}' at position {_pos + 1}.");
    }

    // After a number or a parenthesised group: an optional unit symbol. One-character symbols are " (inch),
    // ' (foot) and ° (degree); otherwise a run of letters that names a known unit. If nothing matches, the position
    // is restored and the value stays bare.
    private Quantity ParseOptionalUnit(Quantity q)
    {
        int save = _pos;
        SkipWs();
        if (_pos < _src.Length && (_src[_pos] == '"' || _src[_pos] == '\'' || _src[_pos] == '°'))
        {
            var sym = _src[_pos].ToString(); _pos++;
            return ApplyUnit(q, Units.Get(sym));
        }
        int s = _pos;
        while (_pos < _src.Length && (char.IsLetter(_src[_pos]) || _src[_pos] == 'µ')) _pos++;
        if (_pos > s)
        {
            var sym = _src[s.._pos];
            // Letters are read only (no digits), so "2mm3" stops at "mm". A unit is applied only when the word is a
            // known unit symbol or alias and not followed by '('.
            // Don't swallow a following identifier that is a function call or a parameter (e.g. "2 width").
            int k = _pos; while (k < _src.Length && char.IsWhiteSpace(_src[k])) k++;
            bool isCall = k < _src.Length && _src[k] == '(';
            if (!isCall && Units.TryGet(sym, out var def)) return ApplyUnit(q, def);
        }
        _pos = save;
        return q;
    }

    // Scales by the unit's factor to base units (in → ×25.4 mm, deg → ×π/180 rad) and sets the dimension.
    private static Quantity ApplyUnit(Quantity q, Units.UnitDef u)
    {
        if (!q.Dimensionless) throw new ExpressionException($"Unit '{u.Symbol}' applied to a value that already has units.");
        return u.Kind switch
        {
            UnitKind.Length => new Quantity(q.Value * u.ToBase, 1, 0, false),
            UnitKind.Angle => new Quantity(q.Value * u.ToBase, 0, 1, false),
            _ => q with { Bare = false },
        };
    }

    private static Quantity CallFunction(string name, List<Quantity> a)
    {
        void Need(int n) { if (a.Count != n) throw new ExpressionException($"{name}() takes {n} argument(s)."); }
        // Trigonometric arguments: an angle, or a bare number read as degrees (sin(30) = 0.5); a derived unitless
        // number (pi/6) is taken as radians.
        double AngleArg(Quantity q)
        {
            if (q.Angle == 1 && q.Length == 0) return q.Value;
            if (q.Dimensionless) return q.Bare ? MathX.Rad(q.Value) : q.Value;
            throw new ExpressionException($"{name}() expects an angle.");
        }
        Quantity Angle(double rad) => new(rad, 0, 1, false);
        Quantity Same(Quantity like, double v) => like with { Value = v };
        switch (name.ToLowerInvariant())
        {
            case "sin": Need(1); return new Quantity(Math.Sin(AngleArg(a[0])), 0, 0, false);
            case "cos": Need(1); return new Quantity(Math.Cos(AngleArg(a[0])), 0, 0, false);
            case "tan": Need(1); return new Quantity(Math.Tan(AngleArg(a[0])), 0, 0, false);
            // Inverse functions return angles (radians internally); asin and acos clamp their argument to [-1, 1] so
            // rounding just past 1 does not give NaN.
            case "asin": Need(1); return Angle(Math.Asin(MathX.Clamp(a[0].Value, -1, 1)));
            case "acos": Need(1); return Angle(Math.Acos(MathX.Clamp(a[0].Value, -1, 1)));
            case "atan": Need(1); return Angle(Math.Atan(a[0].Value));
            case "atan2":
                Need(2);
                var (y, x) = Unify(a[0], a[1]);
                return Angle(Math.Atan2(y.Value, x.Value));
            case "sqrt":
                Need(1);
                if (a[0].Length % 2 != 0 || a[0].Angle % 2 != 0) throw new ExpressionException("sqrt() of a value with odd units.");
                if (a[0].Value < 0) throw new ExpressionException("sqrt() of a negative number.");
                return new Quantity(Math.Sqrt(a[0].Value), a[0].Length / 2, a[0].Angle / 2, a[0].Bare);
            case "abs": Need(1); return Same(a[0], Math.Abs(a[0].Value));
            case "floor": Need(1); return Same(a[0], Math.Floor(a[0].Value));
            case "ceil": Need(1); return Same(a[0], Math.Ceiling(a[0].Value));
            // abs/floor/ceil/round keep the argument's dimension and act on the base-unit value, so floor(2.7 in)
            // floors 68.58 mm to 68 mm, not 2 in. round uses school rounding (2.5 → 3).
            case "round": Need(1); return Same(a[0], Math.Round(a[0].Value, MidpointRounding.AwayFromZero));
            case "min":
            case "max":
                {
                    if (a.Count == 0) throw new ExpressionException($"{name}() needs arguments.");
                    var r = a[0];
                    for (int i = 1; i < a.Count; i++)
                    {
                        var (p, q) = Unify(r, a[i]);
                        r = name.Equals("min", StringComparison.OrdinalIgnoreCase) ? (q.Value < p.Value ? q : p) : (q.Value > p.Value ? q : p);
                    }
                    return r;
                }
            // log is base 10, ln is natural; units of the argument are not checked.
            case "log": Need(1); return new Quantity(Math.Log10(a[0].Value), 0, 0, false);
            case "ln": Need(1); return new Quantity(Math.Log(a[0].Value), 0, 0, false);
            case "exp": Need(1); return new Quantity(Math.Exp(a[0].Value), 0, 0, false);
            case "if":
                {
                    // if(condition, then, else): both branches are evaluated (no short-circuit) and must have the
                    // same dimension; any non-zero condition counts as true.
                    Need(3);
                    var (t, f) = Unify(a[1], a[2]);
                    return a[0].Value != 0 ? t : f;
                }
            default: throw new ExpressionException($"Unknown function '{name}'.");
        }
    }
}
