using TarazedCad.Core.Rna;

namespace TarazedCad.Core.Ops;

/// <summary>
/// The unit the design's lengths are shown and typed in (Document Settings > Units), for scripts: geometry stays in
/// millimetres, so this changes only how lengths are written; a drawing that follows the design's unit redraws in it.
/// </summary>
[Operator("document.units", "Design Units", Description = "The unit lengths are shown and typed in: mm, cm, m, in or ft (the geometry stays in millimetres).", Icon = "gear")]
public sealed class DocumentUnitsOp : Operator
{
    /// <summary>The units offered, as the Document Settings list has them.</summary>
    public static readonly IReadOnlyList<string> Units = new[] { "mm", "cm", "m", "in", "ft" };

    [Prop("Unit", Description = "mm, cm, m, in or ft.")] public string Unit { get; set; } = "mm";

    public override OpStatus Execute(OpContext ctx)
    {
        var u = Unit.Trim().ToLowerInvariant();
        if (!Units.Contains(u)) return Fail(ctx, $"Unknown unit '{Unit}': mm, cm, m, in or ft.");
        ctx.Doc.DisplayLengthUnit = u;
        return OpStatus.Finished;
    }
}
