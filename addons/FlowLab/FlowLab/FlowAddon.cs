using System.Globalization;
using TarazedCad.Core.Charts;
using TarazedCad.Core.Data;
using TarazedCad.Core.Expressions;
using TarazedCad.Core.Features;
using TarazedCad.Core.Ops;
using TarazedCad.Core.Registry;
using TarazedCad.Core.Rna;
using TarazedCad.Core.Session;
using TarazedCad.Flow;
using TarazedCad.Imaging;
using TarazedCad.Mathematics;

namespace FlowLab;

/// <summary>
/// FlowLab add-on: the Flow workspace (in the workspace switcher, beside Design, Render and Drawing). Its toolbar,
/// left to right in the order the work is done:
///   STUDY    a Wind Tunnel (the design in moving air or water) or Pipe Flow (fluid through a passage of the design)
///   RUN      Run works the selected study out in the background, with its progress on its timeline entry; Stop
///   VIEW     the section plane, streamlines, surface pressure, and colour by speed or pressure
/// Under the view, the Flow panel: the study's state and numbers, the colour scale, and its notes. The studies
/// live in the workspace's own timeline; the design they look at is modelled in Design.
/// </summary>
public sealed class FlowAddon : IAddon
{
    // (The name is what a user sees: the add-on's row in Settings > Features, and the feature set "Flow Simulation".)
    public string Name => "Flow Simulation";
    public string Description => "Water and airflow (FlowLab): a wind tunnel round the design, or fluid through a passage of it; drag, lift, pressure drop and flow.";

    public const string Workspace = "Flow", Lane = "flow";

    public void Register(AddonContext context)
    {
        context.AddWorkspace(Workspace, "Flow", "flow_tunnel", Lane);
        void Group(string name, int shown, params string[] ops)
        {
            foreach (var op in ops) context.AddToolbarButton(Workspace, name, op);
            context.ShowButtons(Workspace, name, shown);
        }
        Group("STUDY", 2, "feature.flow_wind_tunnel", "feature.flow_pipe");
        Group("RUN", 2, "flow.run", "flow.stop");
        Group("VIEW", 4, "flow.toggle_section", "flow.toggle_streamlines", "flow.toggle_surface", "flow.toggle_colour");
        context.AddPanel(new PanelDef { Workspace = Workspace, Key = "flow", Title = "Flow", Icon = "flow_results", Dock = "bottom", Sheet = FlowPanel.Sheet });
        context.AddViewMarkers(Workspace, FlowPanel.Markers);
        context.AddViewLegends(Workspace, FlowPanel.Legends);
    }
}

/// <summary>The study commands work on: the one named, else the selected one, else the last study of the Flow timeline.</summary>
static class Studies
{
    public static FlowStudyFeature? Find(CadSession s, string name)
    {
        var doc = s.Doc;
        var all = doc.Features.OfType<FlowStudyFeature>().ToList();
        if (!string.IsNullOrWhiteSpace(name))
            return all.FirstOrDefault(f => f.Id == name.Trim() || string.Equals(f.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));
        if (Picked(s) is { } picked) return picked;
        int active = doc.ActiveCount;
        return all.Where(f => doc.IndexOf(f.Id) < active && !f.Suppressed).LastOrDefault() ?? all.LastOrDefault();
    }

    /// <summary>The study that is selected: itself, or a body it draws (its section, streamlines or surface); else null.</summary>
    public static FlowStudyFeature? Picked(CadSession s)
    {
        var doc = s.Doc;
        var picked = s.Selection.Items.Where(i => i.Kind == SelKind.Feature).Select(i => doc.FindFeature(i.Key)).OfType<FlowStudyFeature>().FirstOrDefault();
        if (picked != null) return picked;
        foreach (var i in s.Selection.Items.Where(i => i.Kind == SelKind.Body))
            if (s.State.Bodies.FirstOrDefault(b => b.Key == i.Key) is { } b && doc.FindFeature(b.CreatedBy) is FlowStudyFeature by) return by;
        return null;
    }
}

[Operator("flow.run", "Run", Description = "Work the study out (in the background: its progress shows on its timeline entry; Stop ends it early). Wait (scripts): run to the end before going on.", Icon = "flow_run", Flags = OpFlags.Register)]
public sealed class FlowRunOp : Operator
{
    [Prop("Study", Description = "The study by name; empty = the selected one, or the last.")] public string Study { get; set; } = "";
    [Prop("Wait", Description = "Run to the end before going on (scripts and tests).")] public bool Wait { get; set; }

    public override OpStatus Execute(OpContext ctx)
    {
        var study = Studies.Find(ctx.Session, Study);
        if (study == null) return Fail(ctx, string.IsNullOrWhiteSpace(Study) ? "There is no flow study: add a Wind Tunnel or a Pipe Flow first." : $"There is no flow study '{Study}'.");
        if (study.Suppressed) return Fail(ctx, $"{study.Name} is suppressed.");
        if (FlowJobs.Start(ctx, study, Wait) is { } why) return Fail(ctx, $"{study.Name}: {why}");
        if (!Wait && ctx.Ui != null) ctx.Report(ReportLevel.Info, $"{study.Name}: running in the background (its progress is on its timeline entry; Stop ends it early).");
        return OpStatus.Finished;
    }
}

[Operator("flow.stop", "Stop", Description = "Stop the study running in the background; it keeps what it has worked out so far.", Icon = "flow_stop", Flags = OpFlags.Register)]
public sealed class FlowStopOp : Operator
{
    [Prop("Study", Description = "The study by name; empty = the selected one, or the one running.")] public string Study { get; set; } = "";

    public override OpStatus Execute(OpContext ctx)
    {
        var study = Studies.Find(ctx.Session, Study);
        if (study == null || FlowJobs.Of(ctx.Session, study.Id) == null)
            study = string.IsNullOrWhiteSpace(Study) ? ctx.Doc.Features.OfType<FlowStudyFeature>().FirstOrDefault(f => FlowJobs.Of(ctx.Session, f.Id) != null) : null;
        if (study == null || !FlowJobs.Stop(ctx.Session, study.Id)) return Fail(ctx, "No flow study is running.");
        ctx.Report(ReportLevel.Info, $"{study.Name}: stopping; it keeps what it has so far.");
        return OpStatus.Finished;
    }
}

/// <summary>A display switch of the study (an undo step, as any change of a setting).</summary>
public abstract class FlowToggleOp : Operator
{
    [Prop("Study", Description = "The study by name; empty = the selected one, or the last.")] public string Study { get; set; } = "";
    protected abstract string Change(FlowStudyFeature f);

    public override OpStatus Execute(OpContext ctx)
    {
        var study = Studies.Find(ctx.Session, Study);
        if (study == null) return Fail(ctx, "There is no flow study.");
        var said = Change(study);
        ctx.Session.Recompute();
        ctx.Report(ReportLevel.Info, $"{study.Name}: {said}.");
        return OpStatus.Finished;
    }
}

[Operator("flow.toggle_section", "Section Plane", Description = "Show or hide the study's section plane, coloured by speed or pressure.", Icon = "flow_section")]
public sealed class FlowToggleSectionOp : FlowToggleOp
{
    protected override string Change(FlowStudyFeature f) { f.ShowSection = !f.ShowSection; return f.ShowSection ? "section shown" : "section hidden"; }
}

[Operator("flow.toggle_streamlines", "Streamlines", Description = "Show or hide the paths the fluid takes.", Icon = "flow_streamlines")]
public sealed class FlowToggleStreamlinesOp : FlowToggleOp
{
    protected override string Change(FlowStudyFeature f) { f.ShowStreamlines = !f.ShowStreamlines; return f.ShowStreamlines ? "streamlines shown" : "streamlines hidden"; }
}

[Operator("flow.toggle_surface", "Surface Pressure", Description = "Show or hide the pressure (or speed) on the design's surface.", Icon = "flow_surface")]
public sealed class FlowToggleSurfaceOp : FlowToggleOp
{
    protected override string Change(FlowStudyFeature f) { f.ShowSurface = !f.ShowSurface; return f.ShowSurface ? "surface shown" : "surface hidden"; }
}

[Operator("flow.toggle_colour", "Speed / Pressure", Description = "Colour the pictures by speed or by pressure.", Icon = "flow_colour")]
public sealed class FlowToggleColourOp : FlowToggleOp
{
    protected override string Change(FlowStudyFeature f) { f.ColourBy = f.ColourBy == FlowColour.Speed ? FlowColour.Pressure : FlowColour.Speed; return $"coloured by {f.ColourBy.ToString().ToLowerInvariant()}"; }
}

[Operator("flow.section_move", "Move Section", Description = "Put the section plane through a point (its handle dragged in the view, or tx, ty, tz in mm).", Icon = "flow_section", Flags = OpFlags.Register | OpFlags.Undo | OpFlags.Internal)]
public sealed class FlowSectionMoveOp : Operator
{
    [Prop("Study")] public string Study { get; set; } = "";
    [Prop("TX")] public double Tx { get; set; }
    [Prop("TY")] public double Ty { get; set; }
    [Prop("TZ")] public double Tz { get; set; }

    public override OpStatus Execute(OpContext ctx)
    {
        var study = Studies.Find(ctx.Session, Study);
        if (study?.SectionAt is not { } at) return Fail(ctx, "The study has no section plane.");
        int a = at.Axis;
        double target = a == 0 ? Tx : a == 1 ? Ty : Tz;
        double centre = a == 0 ? at.Centre.X : a == 1 ? at.Centre.Y : at.Centre.Z;
        // The offset is from the design's middle: the handle's place now is (middle + offset), so add the move.
        var offset = study.SectionOffset;
        double now = offset.Value;
        study.SectionOffset = $"{(now + (target - centre)).ToString("0.###", CultureInfo.InvariantCulture)} mm";
        ctx.Session.Recompute();
        return OpStatus.Finished;
    }
}

/// <summary>The Flow panel (under the view) and the section plane's handle in the view.</summary>
public static class FlowPanel
{
    public static Sheet Sheet(CadSession s)
    {
        var sheet = new Sheet { Empty = "No flow study yet: add a Wind Tunnel (the design in moving air or water) or a Pipe Flow (fluid through a passage of it) from STUDY, then Run." };
        sheet.Columns.Add(new Sheet.Column("", 190));
        sheet.Columns.Add(new Sheet.Column("", 0));
        sheet.Buttons.Add(new Sheet.Button("Run", "flow_run", "flow.run", "Work the study out in the background."));
        sheet.Buttons.Add(new Sheet.Button("Stop", "flow_stop", "flow.stop", "Stop it; it keeps what it has."));
        var study = Studies.Find(s, "");
        if (study == null) return sheet;
        void Row(string key, string label, string value, ColorRgba? swatch = null) => sheet.Rows.Add(new Sheet.Row(key, new[] { label, value }, Swatch: swatch));
        sheet.Sections.Add(new Sheet.Section(0, study.Name, study.Summary()));
        string state = study.Running is { } r ? $"running {r:P0} — {study.RunningNote}"
            : study.ResultState switch
            {
                StudyResultState.NotRun => "not run yet — Run works it out",
                StudyResultState.OutOfDate => "out of date — Run again (the result shown is for the design as it was)",
                _ => study.Result != null ? FlowSummary.State(study.Result) : "",
            };
        if (study.Health == FeatureHealth.Error) state = study.HealthMessage ?? "cannot be set up";
        Row("state", "State", state);
        if (study.Result is { } res)
        {
            if (res.Kind == StudyKind.WindTunnel)
            {
                Row("drag", "Drag", FlowSummary.Force(res.Number(FlowNumbers.Drag)));
                Row("lift", "Lift", FlowSummary.Force(res.Number(FlowNumbers.Lift)));
                Row("side", "Side force", FlowSummary.Force(res.Number(FlowNumbers.SideForce)));
                Row("cd", "Drag coefficient (Cd)", FlowSummary.Coefficient(res.Number(FlowNumbers.DragCoefficient)));
                Row("cl", "Lift coefficient (Cl)", FlowSummary.Coefficient(res.Number(FlowNumbers.LiftCoefficient)));
                Row("area", "Frontal area", $"{FlowText.Sig(res.Number(FlowNumbers.FrontalArea) * 1e4)} cm²");
            }
            else
            {
                Row("dp", "Pressure drop", FlowSummary.Pressure(res.Number(FlowNumbers.PressureDrop)));
                Row("q", "Flow rate", FlowSummary.Rate(res.Number(FlowNumbers.FlowRate)));
                Row("mean", "Mean speed in", FlowSummary.Speed(res.Number(FlowNumbers.MeanSpeed)));
            }
            Row("max", "Fastest", FlowSummary.Speed(res.Number(FlowNumbers.MaxSpeed)));
            Row("re", "Reynolds number", FlowText.Count(res.Number(FlowNumbers.Reynolds)));
            Row("grid", "Cells", $"{res.Count:N0} fluid cells of {FlowText.Sig(res.Number(FlowNumbers.CellSize))} mm; {res.Number(FlowNumbers.Steps):N0} steps");
            var legend = FlowPicture.Legend(study);
            if (legend.Count > 0)
            {
                sheet.Sections.Add(new Sheet.Section(sheet.Rows.Count, $"Colour: {study.Scale!.Value.What}", "high to low"));
                for (int k = 0; k < legend.Count; k++) Row("legend" + k, "", legend[k].Text, legend[k].Color);
            }
            sheet.Sections.Add(new Sheet.Section(sheet.Rows.Count, "Notes", "in full in the study's dialog"));
            for (int k = 0; k < res.Notes.Count; k++) Row("note" + k, "", res.Notes[k]);
        }
        return sheet;
    }

    /// <summary>
    /// The colour scale of the study the panel shows, in the 3D view's corner while any of its pictures is drawn:
    /// "Speed (m/s)" or "Pressure (Pa)", with round values along the bar.
    /// </summary>
    public static IEnumerable<ViewLegend> Legends(CadSession s)
    {
        var study = Studies.Find(s, "");
        if (study?.Scale is not { } scale || study.Result == null || study.Suppressed) yield break;
        if (!study.ShowSection && !study.ShowStreamlines && !study.ShowSurface) yield break;
        var colors = new List<ColorRgba>();
        for (int i = 0; i < 48; i++) { var (r, g, b) = FlowColors.Turbo((i + 0.5) / 48); colors.Add(ColorRgba.FromSrgb8(r, g, b)); }
        double lo = scale.Low, hi = scale.High, span = hi - lo;
        var ticks = new List<(double, string)>();
        if (span > 0)
        {
            // Round steps: 1, 2 or 5 times a power of ten, about five of them along the bar.
            double raw = span / 5, pow = Math.Pow(10, Math.Floor(Math.Log10(raw)));
            double step = raw / pow < 1.5 ? pow : raw / pow < 3.5 ? 2 * pow : raw / pow < 7.5 ? 5 * pow : 10 * pow;
            int decimals = Math.Max(0, -(int)Math.Floor(Math.Log10(step) + 1e-9));
            for (double v = Math.Ceiling(lo / step - 1e-9) * step; v <= hi + 1e-9 * step; v += step)
            {
                double shown = Math.Abs(v) < step * 1e-6 ? 0 : v;
                ticks.Add(((v - lo) / span, shown.ToString("F" + decimals, CultureInfo.InvariantCulture)));
            }
        }
        string title = scale.Unit == "Pa" ? "Pressure (Pa)" : "Speed (m/s)";
        if (study.Result.State == RunState.Running) title += " — running";
        yield return new ViewLegend(title, colors, ticks);
    }

    /// <summary>
    /// The section plane's handle: a ball at its middle. A click selects its study; while the study (or one of its
    /// pictures) is selected the ball carries the X/Y/Z handles, dragged to move the plane. Otherwise it stays a small
    /// ball, so it does not stand over the flow it is showing.
    /// </summary>
    public static IEnumerable<ViewMarker> Markers(CadSession s)
    {
        var selected = Studies.Picked(s);
        foreach (var f in s.Doc.Features.OfType<FlowStudyFeature>())
        {
            if (f.SectionAt is not { } at || !f.ShowSection || f.Suppressed) continue;
            // Three cells, but never more than 1.5 % of the grid's longest side: on a coarse tunnel three cells are a
            // ball the size of a car's bonnet, standing over the flow it is there to move.
            double size = f.Result is { } r ? Math.Max(1, Math.Min(r.Dx * 3, 0.015 * r.Dx * Math.Max(r.Nx, Math.Max(r.Ny, r.Nz)))) : 5;
            bool active = ReferenceEquals(selected, f);
            yield return new ViewMarker(at.Centre, size, ColorRgba.FromSrgb8(6, 150, 215), active ? "Section" : null, Strong: active,
                ClickOp: active ? null : "select.item",
                ClickArgs: active ? new Dictionary<string, object?> { ["study"] = f.Id } : new Dictionary<string, object?> { ["kind"] = "Feature", ["key"] = f.Id },
                MoveOp: "flow.section_move");
        }
    }
}
