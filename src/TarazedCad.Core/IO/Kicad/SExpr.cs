using System.Globalization;
using System.Text;

namespace TarazedCad.Core.IO.Kicad;

/// <summary>Malformed S-expression text (unbalanced parentheses, unterminated string).</summary>
public sealed class SExprFormatException : Exception
{
    public SExprFormatException(string message) : base(message) { }
}

/// <summary>
/// One node of a KiCad S-expression: an atom (symbol, number or quoted string) or a list whose first item is usually
/// its keyword ("(at 10 20 90)" → list with head "at"). KiCad files are UTF-8, numbers are invariant culture.
/// </summary>
public sealed class SExpr
{
    private SExpr(string atom, bool quoted) { Value = atom; Quoted = quoted; }
    private SExpr(List<SExpr> items) { Items = items; }

    /// <summary>Atom text (null for lists).</summary>
    public string? Value { get; }
    /// <summary>The atom was written as a quoted string.</summary>
    public bool Quoted { get; }
    /// <summary>List items (null for atoms).</summary>
    public List<SExpr>? Items { get; }
    public bool IsList => Items != null;
    /// <summary>Keyword of a list: its first atom ("" for atoms and empty lists).</summary>
    public string Head => Items is { Count: > 0 } l && l[0].Value is { } v ? v : "";
    public int Count => Items?.Count ?? 0;

    /// <summary>First child list with this keyword.</summary>
    public SExpr? this[string head] => Items?.FirstOrDefault(c => c.Items is { Count: > 0 } && c.Head == head);

    /// <summary>Child lists with this keyword.</summary>
    public IEnumerable<SExpr> All(string head) => Items == null ? Enumerable.Empty<SExpr>() : Items.Where(c => c.Items is { Count: > 0 } && c.Head == head);

    /// <summary>Child lists (any keyword).</summary>
    public IEnumerable<SExpr> Lists => Items == null ? Enumerable.Empty<SExpr>() : Items.Where(c => c.IsList);

    /// <summary>Atom at position <paramref name="i"/> of a list (0 = the keyword), or null.</summary>
    public string? Atom(int i) => Items != null && i >= 0 && i < Items.Count && !Items[i].IsList ? Items[i].Value : null;

    /// <summary>Number at position <paramref name="i"/>, or <paramref name="fallback"/> when absent or not a number.</summary>
    public double Num(int i, double fallback = 0) =>
        double.TryParse(Atom(i), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : fallback;

    /// <summary>True when the list contains this bare atom (flags like "hide", "locked").</summary>
    public bool HasAtom(string atom) => Items != null && Items.Skip(1).Any(c => !c.IsList && c.Value == atom && !c.Quoted);

    /// <summary>Value of a "(key value)" child, e.g. Str("layer") for (layer "Edge.Cuts").</summary>
    public string? Str(string head) => this[head]?.Atom(1);

    /// <summary>"(key yes)" / "(key)" flags of KiCad 7+ files.</summary>
    public bool Flag(string head)
    {
        var c = this[head];
        if (c == null) return HasAtom(head);
        var v = c.Atom(1);
        return v == null || v is "yes" or "true";
    }

    public override string ToString()
    {
        if (!IsList) return Quoted ? "\"" + Value + "\"" : Value ?? "";
        var sb = new StringBuilder("(");
        for (int i = 0; i < Items!.Count; i++) { if (i > 0) sb.Append(' '); sb.Append(Items[i]); if (sb.Length > 200) { sb.Append(" …"); break; } }
        return sb.Append(')').ToString();
    }

    /// <summary>Parses one top-level expression (the whole file). Iterative, so deeply nested files cannot overflow the stack.</summary>
    public static SExpr Parse(string text)
    {
        // Single-pass tokenizer and builder: `current` is the list being filled, `stack` the enclosing lists still
        // open. '(' pushes, ')' closes the current list into its parent (or makes it the result at top level); a quoted
        // string honours \n, \t, \r and \x → x escapes; anything else up to whitespace, a parenthesis or a quote is a
        // bare atom.
        var stack = new Stack<List<SExpr>>();
        List<SExpr>? current = null;
        SExpr? result = null;
        int i = 0, n = text.Length, line = 1;
        var sb = new StringBuilder();
        while (i < n)
        {
            char c = text[i];
            if (c == '\n') { line++; i++; continue; }
            if (char.IsWhiteSpace(c)) { i++; continue; }
            if (c == '(')
            {
                if (result != null) break; // trailing data after the root expression is ignored
                if (current != null) stack.Push(current);
                current = new List<SExpr>();
                i++;
                continue;
            }
            if (c == ')')
            {
                if (current == null) throw new SExprFormatException($"Unexpected ')' on line {line}.");
                var node = new SExpr(current);
                if (stack.Count == 0) { result = node; current = null; }
                else { current = stack.Pop(); current.Add(node); }
                i++;
                continue;
            }
            if (current == null)
            {
                if (result != null) break;
                throw new SExprFormatException($"Expected '(' on line {line}.");
            }
            if (c == '"')
            {
                sb.Clear();
                i++;
                bool closed = false;
                while (i < n)
                {
                    char ch = text[i++];
                    if (ch == '"') { closed = true; break; }
                    if (ch == '\\' && i < n)
                    {
                        char e = text[i++];
                        sb.Append(e switch { 'n' => '\n', 't' => '\t', 'r' => '\r', _ => e });
                        continue;
                    }
                    if (ch == '\n') line++;
                    sb.Append(ch);
                }
                if (!closed) throw new SExprFormatException($"Unterminated string starting before line {line}.");
                current.Add(new SExpr(sb.ToString(), true));
                continue;
            }
            int start = i;
            while (i < n && !char.IsWhiteSpace(text[i]) && text[i] != '(' && text[i] != ')' && text[i] != '"') i++;
            current.Add(new SExpr(text.Substring(start, i - start), false));
        }
        if (current != null || stack.Count > 0) throw new SExprFormatException("Unexpected end of file: unbalanced parentheses.");
        return result ?? throw new SExprFormatException("The file is empty.");
    }
}
