using TarazedCad.Core.Data;

namespace TarazedCad.Core.Eval;

/// <summary>
/// Named sketches and construction geometry that a feature publishes besides its own result (an imported KiCad board's
/// outline sketches, mounting-hole and connector axes). They live in <see cref="EvalState.Sketches"/> and
/// <see cref="EvalState.Construction"/> under keys "&lt;feature id&gt;:&lt;name&gt;", so later features reference them like
/// any sketch or construction feature, and the references survive re-evaluation as long as the name does.
/// </summary>
public static class DerivedReferences
{
    public const char Separator = ':';

    public static string Key(string featureId, string name) => featureId + Separator + name;

    /// <summary>Splits a derived key into the owning feature id and the reference name.</summary>
    public static bool TryParse(string key, out string featureId, out string name)
    {
        int i = key.IndexOf(Separator);
        featureId = i > 0 ? key[..i] : "";
        name = i > 0 ? key[(i + 1)..] : "";
        return i > 0 && i < key.Length - 1;
    }

    /// <summary>Display name of a derived key ("J1"), or null when the key is not one.</summary>
    public static string? DisplayName(Document doc, string key) =>
        TryParse(key, out var fid, out var name) && doc.FindFeature(fid) != null ? name : null;

    /// <summary>Every derived sketch and construction key published by a feature, in name order.</summary>
    public static IEnumerable<(string Key, string Name, string Kind)> Of(EvalState state, string featureId)
    {
        var prefix = featureId + Separator;
        foreach (var (k, c) in state.Construction.Where(kv => kv.Key.StartsWith(prefix, StringComparison.Ordinal)).OrderBy(kv => kv.Key, StringComparer.Ordinal))
            yield return (k, k[prefix.Length..], c.Kind.ToString());
        foreach (var k in state.Sketches.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).OrderBy(k => k, StringComparer.Ordinal))
            yield return (k, k[prefix.Length..], "Sketch");
    }

    /// <summary>
    /// Resolves a reference typed by a user or script — a full key, "J1", or "&lt;feature name&gt;:J1" when several features
    /// publish the same name — to a key present in <paramref name="state"/>; null when nothing matches.
    /// Real features keep priority: a feature id or name is never treated as a derived reference.
    /// </summary>
    public static string? Resolve(EvalState state, Document doc, string text)
    {
        var t = text.Trim();
        // Tried in turn: an exact key; "<feature id or name>:<name>"; then a bare name, first case-sensitively, then
        // ignoring case, each time taking the earliest publishing feature in the timeline.
        if (t.Length == 0 || doc.FindFeature(t) != null || doc.Features.Any(f => string.Equals(f.Name, t, StringComparison.OrdinalIgnoreCase))) return null;
        bool Exists(string k) => state.Sketches.ContainsKey(k) || state.Construction.ContainsKey(k);
        if (Exists(t)) return t;
        if (TryParse(t, out var owner, out var name))
        {
            var f = doc.FindFeature(owner) ?? doc.Features.FirstOrDefault(x => string.Equals(x.Name, owner, StringComparison.OrdinalIgnoreCase));
            if (f != null)
            {
                var k = Key(f.Id, name);
                if (Exists(k)) return k;
                var ci = state.Sketches.Keys.Concat(state.Construction.Keys).FirstOrDefault(x => string.Equals(x, k, StringComparison.OrdinalIgnoreCase));
                if (ci != null) return ci;
            }
        }
        // By name alone: the first publishing feature in timeline order.
        foreach (var f in doc.Features)
        {
            var k = Key(f.Id, t);
            if (Exists(k)) return k;
        }
        foreach (var f in doc.Features)
        {
            var prefix = f.Id + Separator;
            var ci = state.Sketches.Keys.Concat(state.Construction.Keys)
                .FirstOrDefault(x => x.StartsWith(prefix, StringComparison.Ordinal) && string.Equals(x[prefix.Length..], t, StringComparison.OrdinalIgnoreCase));
            if (ci != null) return ci;
        }
        return null;
    }
}
