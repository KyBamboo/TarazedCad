using System.Globalization;
using System.Text;
using TarazedCad.Core.Eval;
using TarazedCad.Core.Expressions;
using TarazedCad.Core.Ops;
using TarazedCad.Core.Rna;
using TarazedCad.Core.Session;
using TarazedCad.Util;

namespace TarazedCad.Core.Scripting;

/// <summary>
/// Command console (Blender's Python console, scaled to what a zero-dependency app can embed). Every line
/// is either an operator call in the same syntax the journal records, a parameter assignment, an
/// expression, or a short built-in command:
/// <code>
/// ops.sketch.create(plane="XY")
/// ops.sketch.rectangle(x1=0, y1=0, x2=width, y2=40)
/// ops.sketch.finish()
/// ops.select.item(kind="Profile", key="Sketch1", index=0)
/// ops.feature.extrude(distance="height", operation="NewBody")
/// param width = 60 mm
/// = width * 2
/// help ops.feature.fillet
/// </code>
/// Numeric operator arguments may be parameter expressions ("width/2"), evaluated before the call.
/// Script files (*.apxs) are run line by line with "run path".
/// </summary>
public sealed class ConsoleInterpreter
{
    private readonly CadSession _session;
    public ConsoleInterpreter(CadSession session) { _session = session; }

    /// <summary>Executes one line and returns the console output (may be empty).</summary>
    public string Execute(string line)
    {
        line = line.Trim();
        if (line.Length == 0 || line.StartsWith('#')) return "";
        // Dispatch on the line's prefix; anything unrecognised is evaluated as an expression. Expected failures
        // come back as "Error: ..." text (ExecuteScript stops on that prefix) rather than as exceptions.
        try
        {
            if (line.StartsWith("ops.", StringComparison.Ordinal)) return CallOperator(line);
            if (line == "ops" || line == "help") return Help();
            if (line.StartsWith("help ", StringComparison.Ordinal)) return HelpFor(line[5..].Trim());
            if (line.StartsWith("param ", StringComparison.Ordinal)) return Param(line[6..]);
            if (line.StartsWith('=')) return EvaluateExpression(line[1..]);
            if (line.StartsWith("run ", StringComparison.Ordinal)) return RunFile(line[4..].Trim().Trim('"'));
            switch (line)
            {
                case "params": return ListParams();
                case "features":
                case "timeline": return ListFeatures();
                case "bodies": return ListBodies();
                case "undo": return _session.UndoStep() ? "Undone." : "Nothing to undo.";
                case "redo": return _session.RedoStep() ? "Redone." : "Nothing to redo.";
                case "history": return ListHistory();
                case "journal": return string.Join('\n', _session.Journal.Entries.TakeLast(30).Where(j => j.Operator != "report").Select(j => j.ToScript()));
                case "selection": return _session.Selection.IsEmpty ? "(nothing selected)" : string.Join('\n', _session.Selection.Items);
                case "kernel": return $"{_session.Kernel.Name}: {_session.Kernel.Capabilities}";
            }
            return EvaluateExpression(line);
        }
        catch (Exception e) when (e is ArgumentException or FormatException or ExpressionException or KeyNotFoundException or InvalidOperationException or IOException)
        {
            return "Error: " + e.Message;
        }
    }

    /// <summary>Runs many lines (a script). Stops at the first error unless <paramref name="continueOnError"/>.</summary>
    public string ExecuteScript(string text, bool continueOnError = false)
    {
        var sb = new StringBuilder();
        int n = 0;
        // (A script is a design's own making: see CadSession.Replaying. One line typed in the Console is not.)
        using var replay = _session.Replaying();
        foreach (var raw in text.Split('\n'))
        {
            n++;
            var outp = Execute(raw);
            if (outp.Length > 0) sb.AppendLine(outp);
            if (outp.StartsWith("Error", StringComparison.Ordinal) && !continueOnError) { sb.AppendLine($"Script stopped at line {n}."); break; }
        }
        return sb.ToString().TrimEnd();
    }

    private string RunFile(string path)
    {
        // Relative paths: the working directory, else the application folder (samples ship next to the executable).
        if (!File.Exists(path) && !Path.IsPathRooted(path) && File.Exists(Path.Combine(AppContext.BaseDirectory, path))) path = Path.Combine(AppContext.BaseDirectory, path);
        return File.Exists(path) ? ExecuteScriptFile(path) : $"Error: no such file {path}";
    }

    /// <summary>Runs a script file; relative input files in it resolve against the script's folder as well.</summary>
    public string ExecuteScriptFile(string path, bool continueOnError = false)
    {
        var previous = _session.ScriptDirectory;
        _session.ScriptDirectory = Path.GetDirectoryName(Path.GetFullPath(path));
        try { return ExecuteScript(File.ReadAllText(path), continueOnError); }
        finally { _session.ScriptDirectory = previous; }
    }

    /// <summary>
    /// <c>ops.category.name(key=value, ...)</c> → <c>CadSession.Call</c> with invoke = false, so the operator runs
    /// non-interactively. Without parentheses, <c>ops.feature.box</c> prints its help and <c>ops.feature</c> lists
    /// the operators in that category. Returns Blender-style status (<c>{'FINISHED'}</c>, <c>{'CANCELLED'}</c>)
    /// followed by any warnings or errors the call reported (and, for a tool that only tells something, what it told).
    /// </summary>
    private string CallOperator(string line)
    {
        var open = line.IndexOf('(');
        var id = (open < 0 ? line : line[..open])["ops.".Length..].Trim();
        if (open < 0)
        {
            if (OperatorRegistry.Find(id) != null) return HelpFor("ops." + id);
            var matches = OperatorRegistry.All.Where(o => o.IdName.StartsWith(id + ".", StringComparison.OrdinalIgnoreCase)).Select(o => $"ops.{o.IdName}  — {o.Label}");
            return string.Join('\n', matches);
        }
        if (!line.EndsWith(')')) throw new FormatException("Missing ')'.");
        var args = ParseArgs(line[(open + 1)..^1]);
        var info = OperatorRegistry.Find(id) ?? throw new KeyNotFoundException($"Unknown operator 'ops.{id}'. Type 'ops' for a list.");
        var values = new Dictionary<string, object?>();
        foreach (var (k, v) in args) values[k] = Coerce(info, k, v);
        // Warnings and errors from the call are collected from the journal entries it added (Info reports are
        // not journaled, so they do not appear here).
        // An operator that only tells something (the Inspect tools, the flat pattern's report) has its answer in an
        // Info report: those lines are its result, so they are shown too, each line as it was said.
        var before = _session.Journal.Entries.Count;
        var told = new List<string>();
        void Hear(ReportLevel level, string message) { if (level == ReportLevel.Info) told.Add(message); }
        bool tells = id.StartsWith("inspect.", StringComparison.Ordinal) || id == "sheet.flat_report";
        if (tells) _session.Reported += Hear;
        OpStatus st;
        try { st = _session.Call(id, values); }
        finally { if (tells) _session.Reported -= Hear; }
        var reports = _session.Journal.Entries.Skip(before).Where(j => j.Operator == "report").Select(j => $"{j.Label}: {j.Message}");
        var head = st == OpStatus.Finished ? $"{{'FINISHED'}}" : $"{{'{st.ToString().ToUpperInvariant()}'}}";
        return string.Join('\n', new[] { head }.Concat(told).Concat(reports));
    }

    /// <summary>Evaluates bare identifiers / expressions for number-typed operator arguments.</summary>
    private object? Coerce(OperatorInfo info, string key, object? value)
    {
        if (value is not RawToken raw) return value;
        // Unquoted text for a number argument (x2=width, depth=height/2) is evaluated now against the design's
        // parameters, to a plain number in base units. Unitless number properties are evaluated as lengths, so a
        // bare number stays as typed and "5 mm" is accepted. Other properties get the text itself (expression-typed
        // ones then stay parametric). Generated feature operators have no [Prop]s of their own, so the lookup finds
        // nothing for them and every unquoted token is passed on as text.
        var prop = info.Rna.Find(key);
        if (prop != null && (prop.IsNumber))
        {
            var table = _session.Result?.Parameters ?? ParameterTable.Build(_session.Doc);
            var kind = prop.UnitKind == UnitKind.None ? UnitKind.Length : prop.UnitKind;
            return table.Evaluate(raw.Text, kind);
        }
        return raw.Text;
    }

    // An unquoted argument that is not a number, bool or None: a parameter name or expression, resolved by Coerce.
    private sealed record RawToken(string Text);

    /// <summary>Parses key=value pairs: strings, numbers, True/False/None, [lists], or raw expressions.</summary>
    private static List<(string Key, object? Value)> ParseArgs(string s)
    {
        // Hand-written scanner over the text between the outer parentheses: skip separators, read an identifier,
        // expect '=', then read one value (ParseValue advances i past it).
        var result = new List<(string, object?)>();
        int i = 0;
        while (i < s.Length)
        {
            while (i < s.Length && (char.IsWhiteSpace(s[i]) || s[i] == ',')) i++;
            if (i >= s.Length) break;
            int k0 = i;
            while (i < s.Length && (char.IsLetterOrDigit(s[i]) || s[i] == '_')) i++;
            var key = s[k0..i];
            while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
            if (i >= s.Length || s[i] != '=') throw new FormatException($"Expected name=value near '{s[k0..]}'.");
            i++;
            while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
            result.Add((key, ParseValue(s, ref i)));
        }
        return result;
    }

    private static object? ParseValue(string s, ref int i)
    {
        // Quoted string, either quote character; \n and \t are escapes, a backslash before anything else keeps
        // that character (\" and \\). An unterminated string runs to the end of the line.
        if (s[i] == '"' || s[i] == '\'')
        {
            var q = s[i++]; var sb = new StringBuilder();
            while (i < s.Length && s[i] != q)
            {
                if (s[i] == '\\' && i + 1 < s.Length)
                {
                    i++;
                    sb.Append(s[i] switch { 'n' => '\n', 't' => '\t', _ => s[i] });
                    i++;
                    continue;
                }
                sb.Append(s[i++]);
            }
            i++;
            return sb.ToString();
        }
        // List or object: returned as raw JSON text, found by bracket counting ([ and { together; brackets inside
        // quoted strings are not special-cased). RnaProperty.Set deserialises it into the property's type.
        if (s[i] == '[' || s[i] == '{')
        {
            int depth = 0, start = i;
            do { if (s[i] == '[' || s[i] == '{') depth++; else if (s[i] == ']' || s[i] == '}') depth--; i++; } while (i < s.Length && depth > 0);
            return s[start..i];
        }
        // Bare token up to the next top-level comma; commas inside parentheses belong to it (max(a, b)).
        int st = i, paren = 0;
        while (i < s.Length && (paren > 0 || s[i] != ',')) { if (s[i] == '(') paren++; else if (s[i] == ')') paren--; i++; }
        var tok = s[st..i].Trim();
        if (tok is "True" or "true") return true;
        if (tok is "False" or "false") return false;
        if (tok is "None" or "null") return null;
        if (double.TryParse(tok, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) return d;
        return new RawToken(tok);
    }

    private string Param(string text)
    {
        var eq = text.IndexOf('=');
        if (eq < 0) throw new FormatException("Use: param name = expression");
        var name = text[..eq].Trim(); var expr = text[(eq + 1)..].Trim();
        var exists = ParameterTable.Build(_session.Doc).Find(name) != null;
        var kind = GuessKind(expr);
        var st = exists
            ? _session.Call("param.set", new Dictionary<string, object?> { ["name"] = name, ["expression"] = expr })
            : _session.Call("param.add", new Dictionary<string, object?> { ["name"] = name, ["expression"] = expr, ["unit"] = kind.ToString() });
        if (st != OpStatus.Finished) return "Error: parameter not changed.";
        var e = _session.Result!.Parameters.Find(name);
        return e?.Error != null ? $"{name}: {e.Error}" : $"{name} = {Display(e!)}";
    }

    // Unit of a new parameter from its expression: an angle if it evaluates to an angle, a length for a length or a
    // bare number (Fusion's default), otherwise unitless. Unparsable text defaults to length; param.add reports it.
    private UnitKind GuessKind(string expr)
    {
        try
        {
            var q = ParameterTable.Build(_session.Doc).EvaluateQuantity(expr);
            return q.Angle == 1 && q.Length == 0 ? UnitKind.Angle : q.Length == 1 && q.Angle == 0 ? UnitKind.Length : q.Bare ? UnitKind.Length : UnitKind.None;
        }
        catch (ExpressionException) { return UnitKind.Length; }
    }

    private string EvaluateExpression(string text)
    {
        var table = ParameterTable.Build(_session.Doc);
        var q = table.EvaluateQuantity(text);
        // Lengths print in the document's display unit, angles in degrees; areas and volumes always in mm² / mm³.
        if (q.Length == 1 && q.Angle == 0) return Units.Format(q.Value, _session.Doc.DisplayLengthUnit, 6);
        if (q.Angle == 1 && q.Length == 0) return Units.Format(q.Value, "deg", 6);
        if (q.Length == 2) return $"{q.Value.ToString("G10", CultureInfo.InvariantCulture)} mm²";
        if (q.Length == 3) return $"{q.Value.ToString("G10", CultureInfo.InvariantCulture)} mm³";
        return q.Value.ToString("G10", CultureInfo.InvariantCulture);
    }

    private static string Display(ParameterEntry e) => e.Unit switch
    {
        UnitKind.Length => Units.Format(e.BaseValue, "mm", 6),
        UnitKind.Angle => Units.Format(e.BaseValue, "deg", 6),
        _ => e.BaseValue.ToString("G10", CultureInfo.InvariantCulture),
    };

    private string ListParams()
    {
        var t = _session.Result?.Parameters ?? ParameterTable.Build(_session.Doc);
        var sb = new StringBuilder();
        foreach (var e in t.Entries.OrderBy(e => e.Source).ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase))
            sb.AppendLine($"{(e.Source == ParameterSource.User ? "user " : "model")} {e.Name,-12} = {e.Expression,-20} → {(e.Error ?? Display(e))}{(e.FeatureName != null ? $"   ({e.FeatureName}: {e.PropertyLabel})" : "")}");
        return sb.Length == 0 ? "(no parameters)" : sb.ToString().TrimEnd();
    }

    private string ListFeatures()
    {
        var sb = new StringBuilder();
        var doc = _session.Doc;
        for (int i = 0; i < doc.Features.Count; i++)
        {
            if (i == doc.ActiveCount) sb.AppendLine("  ── marker ──");
            var f = doc.Features[i];
            sb.AppendLine($"{i,3} {f.Name,-18} {f.Info.DisplayName,-18} {f.Health}{(f.HealthMessage != null ? ": " + f.HealthMessage : "")}  [{f.Id}]");
        }
        return sb.Length == 0 ? "(empty timeline)" : sb.ToString().TrimEnd();
    }

    private string ListBodies()
    {
        var s = _session;
        var sb = new StringBuilder();
        // An evaluation context is needed only for BodyName; the RemoveFeature is a throwaway "current feature".
        var ctx = new EvalContext(s.Kernel, s.Doc, s.State, new Features.RemoveFeature(), s.Result!.Parameters, s.Evaluator.Tessellation);
        foreach (var b in s.State.Bodies)
        {
            var vol = b.Shape != null ? s.Kernel.MassProperties(b.Shape).Volume : double.NaN;
            sb.AppendLine($"{ctx.BodyName(b),-16} key={b.Key,-22} volume={vol:F3} mm³ {(b.IsReference ? "(reference mesh)" : "")}");
        }
        return sb.Length == 0 ? "(no bodies)" : sb.ToString().TrimEnd();
    }

    private string ListHistory()
    {
        var sb = new StringBuilder();
        foreach (var e in _session.History.Entries.TakeLast(40))
            sb.AppendLine($"{(e.Id == _session.History.HeadId ? "→" : " ")} #{e.Id,-4} {e.Time:HH:mm:ss} {e.Label}{(e.Version != null ? $"  [{e.Version}]" : "")}");
        return sb.ToString().TrimEnd();
    }

    private static string Help()
    {
        var sb = new StringBuilder("Operators (call as ops.<id>(arg=value, ...)):\n");
        foreach (var g in OperatorRegistry.All.Where(o => (o.Flags & OpFlags.Internal) == 0).GroupBy(o => o.Category))
            sb.AppendLine($"  {g.Key}: {string.Join(", ", g.Select(o => o.IdName[(o.IdName.IndexOf('.') + 1)..]))}");
        sb.Append("Commands: params, param name = expr, = expr, features, bodies, selection, history, journal, undo, redo, kernel, run <file>, help ops.<id>");
        return sb.ToString();
    }

    private static string HelpFor(string what)
    {
        var id = what.StartsWith("ops.", StringComparison.Ordinal) ? what[4..] : what;
        var info = OperatorRegistry.Find(id);
        if (info == null) return $"Unknown operator '{what}'.";
        var sb = new StringBuilder($"ops.{info.IdName} — {info.Label}");
        if (info.Description.Length > 0) sb.Append($"\n  {info.Description}");
        if (info.Shortcut != null) sb.Append($"\n  Shortcut: {info.Shortcut}");
        // Generated feature operators take the feature's properties as arguments, so list those instead of the
        // (property-less) operator's.
        var rna = info.Type == typeof(FeatureCommandOperator) && Features.FeatureRegistry.Find(id["feature.".Length..]) is { } fi ? RnaStruct.For(fi.Type) : info.Rna;
        foreach (var p in rna.Properties.Where(p => !p.Meta.Hidden))
            sb.Append($"\n  {p.Identifier,-22} {FriendlyType(p),-12} {p.Description}");
        return sb.ToString();
    }

    private static string FriendlyType(RnaProperty p) =>
        p.IsEnum ? string.Join("|", p.EnumNames) : p.IsExpr ? "expression" : p.IsList ? "list" : p.Type.Name.ToLowerInvariant();
}
