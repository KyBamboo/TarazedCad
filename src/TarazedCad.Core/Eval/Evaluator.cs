using System.Diagnostics;
using TarazedCad.Core.Data;
using TarazedCad.Core.Features;
using TarazedCad.Kernel;

namespace TarazedCad.Core.Eval;

/// <summary>Per-feature evaluation outcome.</summary>
public sealed record FeatureStatus(string FeatureId, FeatureHealth Health, string? Message, double Milliseconds, bool FromCache);

/// <summary>Result of a timeline evaluation.</summary>
public sealed class EvalResult
{
    public required EvalState State { get; init; }
    public required ParameterTable Parameters { get; init; }
    /// <summary>One entry per feature in timeline order, including rolled-back and suppressed ones.</summary>
    public required IReadOnlyList<FeatureStatus> Statuses { get; init; }
    /// <summary>
    /// For every feature that was run: the state it started from, i.e. the design as it stood just before that
    /// feature. A feature's inputs (the edges of a fillet, the faces a shell removes) are found in this state, not in
    /// the state after it — after a fillet its picked edge no longer exists. Feature dialogs pick from it
    /// (<see cref="Session.CadSession.InputState"/>). The states share their bodies, so the table costs next to nothing.
    /// </summary>
    public IReadOnlyDictionary<string, EvalState> Before { get; init; } = new Dictionary<string, EvalState>();
    public double TotalMilliseconds { get; init; }
    /// <summary>Features that were actually run (cache misses); 0 when the whole result came from the cache.</summary>
    public int Recomputed { get; init; }
    public bool HasErrors => Statuses.Any(s => s.Health == FeatureHealth.Error);
}

/// <summary>
/// The dependency graph evaluator (Blender's depsgraph, Fusion's compute). Features are evaluated in
/// timeline order; the state after each feature is cached under a hash chain of (previous hash,
/// feature content, evaluated parameter values). Editing a feature therefore recomputes only it and
/// what follows; undo, redo, rollback and history restore hit the cache and are instant.
/// </summary>
public sealed class Evaluator
{
    // Chain hash after a feature → the state after it, its status, and a use stamp for least-recently-used trimming.
    // The states share their (immutable) shapes, so many cached states cost little more than one.
    // (Settled: what the feature settled while it was built, for features that show it afterwards: IBuildState.)
    private readonly Dictionary<string, (EvalState State, FeatureStatus Status, long Stamp, object? Settled)> _cache = new();
    // Monotonic counter: a larger stamp means more recently stored or hit.
    private long _stamp;

    public Evaluator(IGeometryKernel kernel) { Kernel = kernel; }

    public IGeometryKernel Kernel { get; }
    public TessellationOptions Tessellation { get; set; } = TessellationOptions.Default;
    /// <summary>Maximum cached states (LRU).</summary>
    public int CacheCapacity { get; set; } = 400;
    public int CacheSize => _cache.Count;
    public void ClearCache() => _cache.Clear();

    /// <summary>Evaluates the document's active features (up to the marker, or <paramref name="stopBefore"/>).</summary>
    public EvalResult Evaluate(Document doc, int? stopBefore = null, CancellationToken ct = default)
    {
        var total = Stopwatch.StartNew();
        // Parameters first: expressions never depend on geometry, so every feature sees final values.
        var parameters = ParameterTable.Build(doc);
        var state = new EvalState();
        var statuses = new List<FeatureStatus>();
        // Feature id → the state that feature started from (EvalResult.Before).
        var before = new Dictionary<string, EvalState>();
        // Seed of the hash chain: everything outside the features that changes their results (the kernel in use, the
        // tessellation settings that topology references are resolved against, and the component tree with its
        // placements). Changing any of these misses the whole cache.
        var chain = Serialization.Json.HashText($"kernel:{Kernel.Name}|tess:{Tessellation}|components:{Serialization.Json.Hash(doc.Components)}");
        // The sheet metal rules too, with their worked-out values: every sheet feature reads its thickness, bend radius
        // and K-factor from a rule, so a changed rule must compute them again. (Only where the design has rules, so
        // that nothing changes for a design without sheet metal.)
        if (doc.SheetMetalRules.Count > 0) chain = Serialization.Json.HashText(chain + "|sheet rules:" + Sheet.SheetRules.KeyText(doc, parameters));
        int active = Math.Min(stopBefore ?? doc.ActiveCount, doc.ActiveCount);
        int recomputed = 0;

        for (int i = 0; i < doc.Features.Count; i++)
        {
            var f = doc.Features[i];
            // Features after the timeline marker (rolled back, or past stopBefore for a preview) are listed but not
            // run.
            if (i >= active)
            {
                f.Health = FeatureHealth.RolledBack; f.HealthMessage = null;
                statuses.Add(new FeatureStatus(f.Id, FeatureHealth.RolledBack, null, 0, false));
                continue;
            }
            ct.ThrowIfCancellationRequested();
            before[f.Id] = state;
            // The key covers this feature and, through the chain, every feature before it: a hit means the whole
            // timeline up to here is unchanged, so the cached state can be used as is.
            var key = Serialization.Json.HashText(chain + "|" + FeatureKey(f));
            f.EvalKey = key;
            if (_cache.TryGetValue(key, out var hit))
            {
                state = hit.State;
                _cache[key] = (hit.State, hit.Status, ++_stamp, hit.Settled);
                f.Health = hit.Status.Health; f.HealthMessage = hit.Status.Message;
                if (f is Features.IBuildState kept) kept.BuildState = hit.Settled;
                statuses.Add(hit.Status with { FromCache = true });
                chain = key;
                continue;
            }

            var sw = Stopwatch.StartNew();
            FeatureStatus status;
            if (f.Suppressed)
            {
                status = new FeatureStatus(f.Id, FeatureHealth.Suppressed, null, 0, false);
            }
            else
            {
                // The feature writes into a copy: on failure the copy is dropped and the previous state carries on, and
                // the cached states of earlier features are never modified.
                var next = state.Clone();
                var ctx = new EvalContext(Kernel, doc, next, f, parameters, Tessellation);
                if (f is Features.IBuildState fresh) fresh.BuildState = null; // (a failed build settles nothing)
                Kernel.TakeNotes(); // notes of earlier calls are not this feature's
                try
                {
                    var missing = f.MissingInput();
                    if (missing != null) throw new FeatureException(missing);
                    f.Evaluate(ctx);
                    // Kernel notes (e.g. a sweep built by its approximate fallback) become warnings on this feature.
                    foreach (var note in Kernel.TakeNotes()) if (!ctx.Warnings.Contains(note)) ctx.Warning(note);
                    state = next;
                    status = ctx.Warnings.Count > 0
                        ? new FeatureStatus(f.Id, FeatureHealth.Warning, string.Join(" ", ctx.Warnings), sw.Elapsed.TotalMilliseconds, false)
                        : new FeatureStatus(f.Id, FeatureHealth.Ok, null, sw.Elapsed.TotalMilliseconds, false);
                }
                catch (Exception e) when (e is FeatureException or KernelException or Expressions.ExpressionException or InvalidOperationException or ArgumentException)
                {
                    // Fusion keeps computing the rest of the timeline when a feature fails; the failed
                    // feature contributes nothing.
                    status = new FeatureStatus(f.Id, FeatureHealth.Error, e.Message, sw.Elapsed.TotalMilliseconds, false);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception e) when (e is not OutOfMemoryException)
                {
                    // A bug in a kernel or an add-on must not take the whole design down: report it on the feature.
                    var msg = e is NotImplementedException or NotSupportedException
                        ? $"Not supported by the {Kernel.Name}."
                        : $"Internal error ({e.GetType().Name}): {e.Message}";
                    status = new FeatureStatus(f.Id, FeatureHealth.Error, msg, sw.Elapsed.TotalMilliseconds, false);
                }
                recomputed++;
            }
            f.Health = status.Health; f.HealthMessage = status.Message; f.LastEvalMs = status.Milliseconds;
            statuses.Add(status);
            // Failed and suppressed features are cached too (with the unchanged state), so they are not retried until
            // something upstream or in the feature itself changes.
            if (status.Health == FeatureHealth.Error && f is Features.IBuildState failed) failed.BuildState = null;
            _cache[key] = (state, status, ++_stamp, (f as Features.IBuildState)?.BuildState);
            chain = key;
        }
        Trim();
        return new EvalResult { State = state, Parameters = parameters, Statuses = statuses, Before = before, TotalMilliseconds = total.Elapsed.TotalMilliseconds, Recomputed = recomputed };
    }

    /// <summary>Content key of a feature: its JSON plus the evaluated values of its expressions.</summary>
    /// <remarks>
    /// The values are needed because an expression such as "W / 2" has the same text when the user parameter W
    /// changes. "R" formatting round-trips the double exactly, so any change in value changes the key.
    /// </remarks>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, string[]> ViewOnlyNames = new();

    private static string FeatureKey(Feature f)
    {
        var json = Serialization.Json.Serialize<Feature>(f, compact: true);
        // Settings that only change how the result is drawn (Rna's ViewOnly, such as Wall Infill's Show Inside) are
        // taken out of the key: ticking one must not run the feature again, nor those after it.
        var viewOnly = ViewOnlyNames.GetOrAdd(f.GetType(), t => Rna.RnaStruct.For(t).Properties.Where(p => p.Meta.ViewOnly).Select(p => p.Name).ToArray());
        if (viewOnly.Length > 0 && System.Text.Json.Nodes.JsonNode.Parse(json) is System.Text.Json.Nodes.JsonObject o)
        {
            foreach (var name in viewOnly) o.Remove(name);
            json = o.ToJsonString();
        }
        var values = string.Join(",", f.ExpressionProps().Select(x => x.Expr.Error ?? x.Expr.Value.ToString("R")));
        return json + "#" + values;
    }

    /// <summary>Drops the least recently used entries until the cache is back at <see cref="CacheCapacity"/>.</summary>
    private void Trim()
    {
        if (_cache.Count <= CacheCapacity) return;
        foreach (var k in _cache.OrderBy(kv => kv.Value.Stamp).Take(_cache.Count - CacheCapacity).Select(kv => kv.Key).ToList())
            _cache.Remove(k);
    }
}
