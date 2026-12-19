namespace TarazedCad.Core.Features;

/// <summary>
/// A feature that carries a mark in the timeline and on its rows in the Browser: a linked model whose source was
/// saved again (or is gone), a flow study whose result no longer matches the design. No pop-up: the mark and its
/// tooltip are all that is said. A feature that works in the background shows how far along it is.
/// </summary>
public interface IFeatureMark
{
    /// <summary>The icon of the mark ("link_update", "warning", "flow_stale" …), or null for none.</summary>
    string? MarkIcon { get; }
    /// <summary>One line on why the mark is there, for tooltips; null when there is nothing to say.</summary>
    string? MarkTip { get; }
    /// <summary>How far along background work on the feature is (0..1), or null when none is going on.</summary>
    double? Busy => null;
    /// <summary>A note on one of the bodies the feature made (shown as a mark on the body's row), or null.</summary>
    string? BodyNote(string bodyKey) => null;
}
