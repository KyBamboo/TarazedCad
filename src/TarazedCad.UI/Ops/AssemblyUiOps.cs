using TarazedCad.Core.Ops;
using TarazedCad.Core.Rna;

namespace TarazedCad.UI.Ops;

[Operator("view3d.motion", "Motion", Description = "Play or scrub joint motion or the exploded view in the 3D view's player bar without changing the document (Set Pose stores it).", Icon = "motion", Flags = OpFlags.None)]
public sealed class ViewMotionOp : UiOperator
{
    [Prop("Source", Description = "\"explode\" or a joint name; empty = the selected joint, else the current or first source.")] public string Source { get; set; } = "";
    [Prop("Position", Min = -1, Max = 1, Description = "0–1 along the range (explode amount, joint limits); −1 = keep.")] public double Position { get; set; } = -1;
    [Prop("Value", Description = "Joint drive value to show, e.g. \"45 deg\".")] public string Value { get; set; } = "";
    [Prop("Play")] public bool Play { get; set; }
    [Prop("Stop", Description = "Close the preview and show the stored pose.")] public bool Stop { get; set; }

    public override OpStatus Execute(OpContext ctx)
    {
        var v = Wb!.View3D;
        if (v == null) return Fail(ctx, "No 3D view.");
        if (Stop) { v.StopMotion(); return OpStatus.Finished; }
        // null = not given: Position −1 shows the stored pose's position, Play false leaves the playing state as it is.
        var err = v.ShowMotion(Source, Position >= 0 ? Position : null, Value, Play ? true : null);
        return err == null ? OpStatus.Finished : Fail(ctx, err);
    }
}

[Operator("view3d.explode_tool", "Explode", Description = "Create explode steps interactively: pick parts, drag the arrow or type a distance, Add Step.", Icon = "explode", Flags = OpFlags.None)]
public sealed class ExplodeToolOp : UiOperator
{
    [Prop("Active", Description = "Open (true) or close (false) the tool.")] public bool Active { get; set; } = true;
    [Prop("Toggle")] public bool Toggle { get; set; } = true;

    // From a button or shortcut: open or close the tool. From a script: Toggle false sets the state given by Active.
    public override OpStatus Invoke(OpContext ctx, OpEvent? ev)
    {
        Wb!.View3D?.ToggleExplodeTool();
        return OpStatus.Finished;
    }

    public override OpStatus Execute(OpContext ctx)
    {
        Wb!.View3D?.ToggleExplodeTool(Toggle ? null : Active);
        return OpStatus.Finished;
    }
}
