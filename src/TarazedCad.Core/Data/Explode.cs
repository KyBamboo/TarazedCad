using TarazedCad.Core.Rna;
using TarazedCad.Mathematics;

namespace TarazedCad.Core.Data;

/// <summary>
/// Exploded view of the assembly (Fusion's Animation workspace storyboard, reduced to what product renders need): an
/// ordered list of explode steps and how far they are played. It is a presentation state: the model, the joints and
/// the component placements are never changed by it, only what the viewport and the renderer show.
/// </summary>
public sealed class ExplodeData
{
    public List<ExplodeStep> Steps { get; set; } = new();
    /// <summary>How far the steps are played (0 = assembled, 1 = every step done); steps play one after another.</summary>
    [Prop("Explode", Subtype = PropSubtype.Factor, Min = 0, Max = 1, Description = "0 = assembled, 1 = every explode step done; the steps play one after another.")]
    public double Amount { get; set; }
    [Prop("Trail Lines", Description = "Dashed lines from the assembled to the exploded position of each part.")] public bool ShowTrails { get; set; } = true;
    [Prop("Render Trail Lines", Description = "Renders the trail lines as thin dark dashes.")] public bool RenderTrails { get; set; }
    // Diameter of the rendered trail dashes in mm.
    [Prop("Trail Thickness", Subtype = PropSubtype.Distance, Min = 0.01, Max = 20, ShowIf = "RenderTrails")] public double TrailDiameter { get; set; } = 0.35;
    /// <summary>Counter for default step names.</summary>
    public int NextStep { get; set; } = 1;

    /// <summary>
    /// Deep copy: the steps and their component lists are copied, so editing the clone leaves this one alone.
    /// </summary>
    public ExplodeData Clone() => new()
    {
        Steps = Steps.Select(s => s.Clone()).ToList(), Amount = Amount, ShowTrails = ShowTrails, RenderTrails = RenderTrails,
        TrailDiameter = TrailDiameter, NextStep = NextStep,
    };
}

/// <summary>
/// One explode step: components moved together along a world direction (and optionally turned about an axis through
/// their centre). Moving a component moves its sub-components with it.
/// </summary>
public sealed class ExplodeStep
{
    public string Id { get; set; } = "";
    [Prop("Name", Subtype = PropSubtype.Name)] public string Name { get; set; } = "";
    /// <summary>Component ids moved by this step.</summary>
    public List<string> Components { get; set; } = new();
    /// <summary>World direction of the move (unit vector).</summary>
    public Vec3d Direction { get; set; } = Vec3d.UnitZ;
    // Distance in mm along Direction; Angle in radians about Axis.
    [Prop("Distance", Subtype = PropSubtype.Distance, Min = -1e6, Max = 1e6)] public double Distance { get; set; }
    [Prop("Rotation", Subtype = PropSubtype.Angle, Min = -1e3, Max = 1e3, Description = "Turn about the axis through each component's centre.")] public double Angle { get; set; }
    /// <summary>World axis of the optional rotation.</summary>
    public Vec3d Axis { get; set; } = Vec3d.UnitZ;

    public ExplodeStep Clone() => new() { Id = Id, Name = Name, Components = Components.ToList(), Direction = Direction, Distance = Distance, Angle = Angle, Axis = Axis };
}
