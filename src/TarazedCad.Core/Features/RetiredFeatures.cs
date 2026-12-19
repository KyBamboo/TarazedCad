using System.Text.Json;
using System.Text.Json.Serialization;
using TarazedCad.Core.Eval;

namespace TarazedCad.Core.Features;

/// <summary>
/// Stand-in for a feature type TarazedCad no longer has, so designs saved with it still open. It keeps its place, name and
/// suppression in the timeline, makes no geometry and fails with <see cref="Reason"/>; later features that used its
/// bodies or sketches report their missing inputs as usual. The inputs it was saved with are kept as they were and
/// written back on save, so saving the design loses nothing.
/// </summary>
/// <remarks>
/// Files name each feature's type by its id (the "$type" tag) and the JSON layer maps a tag to exactly one class, so every
/// retired id gets a small sealed subclass marked <see cref="FeatureAttribute.Retired"/>.
/// </remarks>
public abstract class RetiredFeature : Feature
{
    protected RetiredFeature(string reason) { Reason = reason; }

    /// <summary>Why the feature does nothing (its error on the timeline).</summary>
    [JsonIgnore] public string Reason { get; }

    /// <summary>The feature's own inputs as saved (everything but the common feature fields), unread.</summary>
    [JsonExtensionData] public Dictionary<string, JsonElement>? Saved { get; set; }

    public override void Evaluate(EvalContext ctx) => throw new FeatureException(Reason);
    public override string Summary() => "Saved by an older TarazedCad; kept in the timeline with its inputs.";
}

/// <summary>
/// Sheet Cut, the one sheet metal feature of older designs that did not come back as a tool: an ordinary Extrude cut
/// does its work (and the flat pattern reads the cut from the solid). Every other sheet metal id is a real feature
/// again (SheetFeatures.cs, SheetFormFeatures.cs).
/// </summary>
[Feature("sheet_cut", "Sheet Cut (removed)", Icon = "error", Retired = true)]
public sealed class RemovedSheetCutFeature : RetiredFeature
{
    public const string Why = "Sheet Cut is no longer a tool of its own: an ordinary Extrude cut does it.";
    public RemovedSheetCutFeature() : base(Why) { }
}
