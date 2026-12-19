using TarazedCad.Core.Data;
using TarazedCad.Core.Expressions;
using TarazedCad.Core.Features;
using TarazedCad.Util;

namespace TarazedCad.Core.Eval;

public enum ParameterSource { User, Model }

/// <summary>A user or model parameter after evaluation.</summary>
public sealed class ParameterEntry
{
    public required string Name { get; init; }
    public required string Expression { get; init; }
    public required UnitKind Unit { get; init; }
    public required ParameterSource Source { get; init; }
    /// <summary>Owning feature for model parameters.</summary>
    public string? FeatureId { get; init; }
    public string? FeatureName { get; init; }
    /// <summary>Property label for model parameters ("Distance", "Radius").</summary>
    public string? PropertyLabel { get; init; }
    public string Comment { get; init; } = "";
    public Quantity? Value { get; internal set; }
    public string? Error { get; internal set; }
    /// <summary>The value as a plain number in base units of <see cref="Unit"/> (mm, radians); NaN when not
    /// evaluated.</summary>
    public double BaseValue => Value is { } q ? ExpressionEvaluator.Coerce(q, Unit) : double.NaN;
}

/// <summary>
/// All user and model parameters of a document, evaluated in dependency order with cycle detection.
/// Expressions never depend on geometry, so the whole table is evaluated before the timeline.
/// </summary>
public sealed class ParameterTable
{
    // Parameter names compare case-insensitively.
    private readonly Dictionary<string, ParameterEntry> _entries = new(StringComparer.OrdinalIgnoreCase);
    // Names whose evaluation is in progress: meeting one of them again while resolving references means a cycle.
    private readonly HashSet<string> _evaluating = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyCollection<ParameterEntry> Entries => _entries.Values;
    public ParameterEntry? Find(string name) => _entries.TryGetValue(name, out var e) ? e : null;

    public static ParameterTable Build(Document doc)
    {
        var t = new ParameterTable();
        foreach (var p in doc.Parameters)
        {
            if (string.IsNullOrWhiteSpace(p.Name)) continue;
            t._entries[p.Name] = new ParameterEntry { Name = p.Name, Expression = p.Expression, Unit = p.Unit, Source = ParameterSource.User, Comment = p.Comment };
        }
        // Model parameters: every named expression property of every feature ("d1" = an extrude's distance). A user
        // parameter, or an earlier feature, already holding the name wins.
        foreach (var f in doc.Features)
            foreach (var (label, expr, kind) in f.ExpressionProps())
            {
                if (expr.ParamName == null || t._entries.ContainsKey(expr.ParamName)) continue;
                t._entries[expr.ParamName] = new ParameterEntry
                {
                    Name = expr.ParamName, Expression = expr.Text, Unit = kind, Source = ParameterSource.Model,
                    FeatureId = f.Id, FeatureName = f.Name, PropertyLabel = label,
                };
            }
        // Evaluation order does not matter: each entry evaluates the entries it references first (depth first,
        // memoised).
        foreach (var e in t._entries.Values) t.EvaluateEntry(e);
        // Write results back for display.
        // Unnamed feature expressions ("10 mm", "W/2") are evaluated here too; their Value/Error on the Expr is what
        // EvalContext.Length/Angle read during the timeline.
        foreach (var p in doc.Parameters)
            if (t.Find(p.Name) is { } e) { p.Value = e.BaseValue; p.Error = e.Error; }
        foreach (var f in doc.Features)
            foreach (var (_, expr, kind) in f.ExpressionProps())
            {
                if (expr.ParamName != null && t.Find(expr.ParamName) is { } e) { expr.Value = e.BaseValue; expr.Error = e.Error; }
                else
                {
                    try { expr.Value = t.Evaluate(expr.Text, kind); expr.Error = null; }
                    catch (ExpressionException ex) { expr.Value = double.NaN; expr.Error = ex.Message; }
                }
            }
        return t;
    }

    // Evaluates one entry once (later calls return at once). References to other names go through Lookup, which
    // recurses back here; the _evaluating set turns an infinite recursion into a "circular reference" error.
    private void EvaluateEntry(ParameterEntry e)
    {
        if (e.Value != null || e.Error != null) return;
        if (!_evaluating.Add(e.Name)) { e.Error = $"Circular reference involving '{e.Name}'."; return; }
        try
        {
            var q = new ExpressionEvaluator(Lookup).EvaluateQuantity(e.Expression);
            ExpressionEvaluator.Coerce(q, e.Unit); // validates dimension
            // Normalise bare numbers to the parameter's unit so references keep units.
            if (q.Dimensionless && e.Unit is UnitKind.Length or UnitKind.Angle)
                q = Quantity.OfKind(ExpressionEvaluator.Coerce(q, e.Unit), e.Unit);
            e.Value = q;
        }
        catch (ExpressionException ex) { e.Error = ex.Message; }
        finally { _evaluating.Remove(e.Name); }
    }

    // Name resolver handed to the expression evaluator. Null = no such parameter (reported as "Unknown parameter"); an
    // error in the referenced parameter propagates, with cycles reported under their own message.
    private Quantity? Lookup(string name)
    {
        if (!_entries.TryGetValue(name, out var e)) return null;
        EvaluateEntry(e);
        if (e.Error != null) throw new ExpressionException(e.Error.StartsWith("Circular") ? e.Error : $"Parameter '{name}' has an error: {e.Error}");
        return e.Value;
    }

    /// <summary>Evaluates arbitrary text against the table.</summary>
    public double Evaluate(string text, UnitKind kind) => new ExpressionEvaluator(Lookup).Evaluate(text, kind);
    public Quantity EvaluateQuantity(string text) => new ExpressionEvaluator(Lookup).EvaluateQuantity(text);

    /// <summary>True if setting <paramref name="name"/> to <paramref name="expression"/> would create a cycle.</summary>
    public bool WouldCycle(string name, string expression)
    {
        // Depth-first walk over the names the new expression references, through their own references; reaching `name`
        // again closes a loop.
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var stack = new Stack<string>(ExpressionEvaluator.References(expression));
        while (stack.Count > 0)
        {
            var n = stack.Pop();
            if (string.Equals(n, name, StringComparison.OrdinalIgnoreCase)) return true;
            if (!visited.Add(n) || !_entries.TryGetValue(n, out var e)) continue;
            foreach (var r in ExpressionEvaluator.References(e.Expression)) stack.Push(r);
        }
        return false;
    }

    /// <summary>Names of parameters that reference <paramref name="name"/> (directly).</summary>
    public IEnumerable<ParameterEntry> Dependents(string name) =>
        _entries.Values.Where(e => ExpressionEvaluator.References(e.Expression).Contains(name, StringComparer.OrdinalIgnoreCase));
}
