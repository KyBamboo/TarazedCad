using TarazedCad.Core.Threads;

namespace TarazedCad.Core.Ops;

/// <summary>Lists every thread (designation, length, side, cosmetic/modelled) on the design.</summary>
[Operator("inspect.threads", "Threads", Description = "List the threads of the design: designation, length, internal/external, cosmetic or modelled.", Icon = "thread", Flags = OpFlags.Register)]
public sealed class InspectThreadsOp : Operator
{
    public override OpStatus Execute(OpContext ctx)
    {
        foreach (var line in ThreadService.Describe(ctx.Session).Split('\n'))
            ctx.Report(ReportLevel.Info, line.TrimEnd());
        return OpStatus.Finished;
    }
}
