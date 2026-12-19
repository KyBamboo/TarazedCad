using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using TarazedCad.Core.Data;
using TarazedCad.Core.Eval;
using TarazedCad.Core.Expressions;
using TarazedCad.Core.Features;
using TarazedCad.Core.Ops;
using TarazedCad.Core.Rna;
using TarazedCad.Core.Session;
using TarazedCad.Flow;
using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace FlowLab;

/// <summary>Which fluid a study puts round or through the design.</summary>
public enum FlowFluid { Air, Water, Custom }

/// <summary>What the section plane, the streamlines and the surface are coloured by.</summary>
public enum FlowColour { Speed, Pressure }

/// <summary>Which way the section plane faces: across X, Y or Z; Auto picks the one that shows the flow best.</summary>
public enum SectionAxis { Auto, X, Y, Z }

/// <summary>A wind tunnel's flow direction.</summary>
public enum TunnelDirection { PlusX, MinusX, PlusY, MinusY, PlusZ, MinusZ }

/// <summary>A design that is the same on both sides of its middle across an axis: only one half is worked out.</summary>
public enum TunnelMirror { None, X, Y, Z }

/// <summary>How much of a wind tunnel its section and streamlines show: round the design, or the whole tunnel.</summary>
public enum PictureExtent { AroundDesign, WholeTunnel }

/// <summary>Where a wind tunnel's streamlines start: in a row up the section plane, or in a rake across the design's front.</summary>
public enum StreamlineStart { OnSection, AcrossFront }

/// <summary>Which side of the design's box an opening is on (Auto: from the face or rim picked).</summary>
public enum OpeningSide { Auto, PlusX, MinusX, PlusY, MinusY, PlusZ, MinusZ }

/// <summary>What is given at a pipe's inlet.</summary>
public enum PipeGiven { Speed, FlowRate }

/// <summary>Where a study's result stands against the design as it is now.</summary>
public enum StudyResultState { NotRun, UpToDate, OutOfDate }

/// <summary>
/// A flow study: a fluid round the design (Wind Tunnel) or through it (Pipe Flow). The study itself only sets the
/// problem up and draws the answer: working it out takes from seconds to many minutes, so it is never done when the
/// design recomputes. <c>flow.run</c> runs it in the background (FlowJobs) and keeps the result in the design file;
/// the study then draws it (a section plane coloured by speed or pressure, streamlines, the pressure on the surface).
/// The result is stored with a key of everything it was worked out from (the study's settings and the shape of the
/// bodies, as triangles). When the design or a setting changes, the key no longer matches: the old result stays drawn
/// and the study carries a mark ("out of date — Run again"), with no pop-up.
/// </summary>
public abstract class FlowStudyFeature : Feature, IFeatureMark, IFeatureCommands, IDialogNote
{
    [Prop("Fluid", Order = -90)] public FlowFluid Fluid { get; set; } = FlowFluid.Air;
    [Prop("Density (kg/m³)", Order = -89, ShowIf = "Fluid=Custom", Min = 0.01, Description = "The fluid's density.")] public double Density { get; set; } = 1000;
    [Prop("Viscosity (mm²/s)", Order = -88, ShowIf = "Fluid=Custom", Min = 1e-4,
        Description = "The fluid's kinematic viscosity, in mm²/s (water at 20 °C: 1.0; air: 15.2; light oil: about 50).")]
    public double Viscosity { get; set; } = 1.0;
    [Prop("Resolution", Order = 40, Description = "How many cells the fluid is worked out on: Quick about 60 thousand (a first look; the browser version's speed), Coarse 250 thousand, Medium 1 million, Fine 2.5 million. Finer is closer to the truth and slower.")]
    // (In the browser version the solver has one thread, so a new study starts at Quick there; see REFERENCE.md.)
    public FlowResolution Resolution { get; set; } = SlicedWork.Required ? FlowResolution.Quick : FlowResolution.Coarse;
    [Prop("Cell Budget", Order = 41, Min = 0, Subtype = PropSubtype.Count, Description = "A number of cells of its own instead of the resolution's (0 = the resolution's). Pipe flow counts the fluid cells only.")]
    public int CellBudget { get; set; }
    [Prop("Bodies", Subtype = PropSubtype.BodySelection, Order = 45, Description = "The bodies the fluid meets; none picked = every visible solid body.")]
    public List<string> Bodies { get; set; } = new();

    [Prop("Section", Group = "Display", Order = 100, Description = "A plane through the fluid, coloured by speed or pressure.")] public bool ShowSection { get; set; } = true;
    [Prop("Section Across", Group = "Display", Order = 101, ShowIf = "ShowSection")] public SectionAxis SectionAxis { get; set; } = SectionAxis.Auto;
    [Prop("Section Offset", Group = "Display", Order = 102, Subtype = PropSubtype.Distance, ShowIf = "ShowSection",
        Description = "How far the plane is from the middle of the design (drag its handle in the view, or type).")]
    public Expr SectionOffset { get; set; } = "0 mm";
    [Prop("Colour By", Group = "Display", Order = 103)] public FlowColour ColourBy { get; set; } = FlowColour.Speed;
    [Prop("Streamlines", Group = "Display", Order = 104, Description = "Paths the fluid takes, from a rake of starting points.")] public bool ShowStreamlines { get; set; } = true;
    [Prop("Streamline Count", Group = "Display", Order = 105, ShowIf = "ShowStreamlines", Min = 1, Max = 400, Subtype = PropSubtype.Count)] public int StreamlineCount { get; set; } = 30;
    [Prop("Surface Pressure", Group = "Display", Order = 106, Description = "The pressure on the design's surface, coloured.")] public bool ShowSurface { get; set; }
    [Prop("See Through", Group = "Display", Order = 107, Description = "In the Flow workspace the bodies studied are drawn see-through, so the flow inside and behind them shows. On for Pipe Flow (the flow is inside); off for Wind Tunnel (the flow goes round the design, which is drawn solid).")]
    public bool SeeThroughBodies { get; set; } = true;

    /// <summary>
    /// Changed each time a result is stored, so the study is drawn again (the result itself is in the design's
    /// attachments, which recomputing does not look at).
    /// </summary>
    [Prop("Result Stamp", Hidden = true)] public string ResultStamp { get; set; } = "";

    // ---- found when the study is worked out (not saved) ----

    /// <summary>The study made ready to run, from the design as it is now (null when it could not be set up).</summary>
    [JsonIgnore] public object? Setup { get; internal set; }
    /// <summary>The key of the design as it is now (settings and shape).</summary>
    [JsonIgnore] public string? CurrentKey { get; internal set; }
    [JsonIgnore] public StudyResultState ResultState { get; internal set; }
    /// <summary>The result drawn (the stored one), or null.</summary>
    [JsonIgnore] public FlowResult? Result { get; internal set; }
    /// <summary>The colour scale of what is drawn: what is coloured, from, to, unit.</summary>
    [JsonIgnore] public (string What, double Low, double High, string Unit)? Scale { get; internal set; }
    /// <summary>Where the section plane is (its centre, mm) and across which axis (0, 1, 2): for its handle in the view.</summary>
    [JsonIgnore] public (Vec3d Centre, int Axis)? SectionAt { get; internal set; }
    /// <summary>How far a run in the background is (0..1), set by the window while it runs.</summary>
    [JsonIgnore] public double? Running { get; set; }
    /// <summary>What the run in the background says of itself (steps, time).</summary>
    [JsonIgnore] public string? RunningNote { get; set; }

    // The design last worked out with, and the bodies studied (their keys): see-through in the Flow workspace only.
    private Document? _doc;
    private List<string> _studied = new();

    /// <summary>The bodies studied, drawn see-through while the Flow workspace is open (never in Design).</summary>
    [JsonIgnore]
    /// <summary>Fainter than the usual see-through, so the section and streamlines inside read at full strength.</summary>
    public override float SeeThroughOpacity => 0.1f;
    public override IEnumerable<string> SeeThrough =>
        SeeThroughBodies && Result != null && _doc?.ShownLane == FlowAddon.Lane ? _studied : Array.Empty<string>();

    /// <summary>The attachment the result is kept in.</summary>
    public string AttachmentId => "flow-" + Id;

    // ---- IFeatureMark ----
    [JsonIgnore] public string? MarkIcon => Running != null ? null : ResultState switch
    {
        StudyResultState.OutOfDate => "flow_stale",
        StudyResultState.NotRun => "flow_stale",
        _ => null,
    };
    [JsonIgnore] public string? MarkTip => Running is { } r ? $"Running: {r:P0}{(RunningNote != null ? " — " + RunningNote : "")}" : ResultState switch
    {
        StudyResultState.OutOfDate => "out of date — Run again",
        StudyResultState.NotRun => "not run yet — Run works it out",
        _ => null,
    };
    [JsonIgnore] public double? Busy => Running;

    [JsonIgnore]
    public IEnumerable<(string Label, string Operator, string Icon)> Commands => Running != null
        ? new[] { ("Stop", "flow.stop", "flow_stop") }
        : new[] { ("Run", "flow.run", "flow_run") };

    [JsonIgnore]
    public string? DialogNote
    {
        get
        {
            var parts = new List<string>();
            if (Running is { } r) parts.Add($"Running: {r:P0}{(RunningNote != null ? " (" + RunningNote + ")" : "")}.");
            else if (ResultState == StudyResultState.NotRun) parts.Add("Not run yet: Run (on the toolbar, or this study's menu) works it out in the background.");
            else if (ResultState == StudyResultState.OutOfDate) parts.Add("The result shown is out of date (the design or a setting changed): Run again.");
            if (Result is { } res)
            {
                parts.Add(FlowSummary.Numbers(res));
                parts.AddRange(res.Notes);
            }
            return string.Join("\n", parts);
        }
    }

    /// <summary>The fluid as the solver takes it.</summary>
    public Fluid TheFluid() => Fluid switch
    {
        FlowFluid.Air => TarazedCad.Flow.Fluid.Air,
        FlowFluid.Water => TarazedCad.Flow.Fluid.Water,
        _ => new Fluid("the fluid given", Density, Viscosity * 1e-6, 0),
    };

    /// <summary>Sets the study up from the design (meshes in mm, world placement) — the setup object and a text of its settings for the key.</summary>
    protected abstract (object Setup, string Settings) Prepare(EvalContext ctx, List<FlowMesh> meshes);

    public override string? MissingInput() => null;

    public override void Evaluate(EvalContext ctx)
    {
        Setup = null; CurrentKey = null; Result = null; Scale = null; SectionAt = null;
        _doc = ctx.Doc;
        var meshes = Meshes(ctx, out var names);
        if (meshes.Count == 0) throw new FeatureException(Bodies.Count > 0 ? "The bodies picked are gone." : "There is no visible solid body for the fluid to meet.");
        var (setup, settings) = Prepare(ctx, meshes);
        Setup = setup;
        CurrentKey = Key(settings, meshes);

        // The stored result (with the key it was worked out for): drawn whether or not it still matches.
        var stored = FlowStore.Load(ctx.Doc, AttachmentId);
        if (stored == null) { ResultState = StudyResultState.NotRun; return; }
        Result = stored.Value.Result;
        ResultState = stored.Value.Key == CurrentKey ? StudyResultState.UpToDate : StudyResultState.OutOfDate;
        FlowPicture.Draw(ctx, this, stored.Value.Result, meshes);
    }

    // The bodies the study is about, as triangle meshes in the world's millimetres.
    private List<FlowMesh> Meshes(EvalContext ctx, out List<string> names)
    {
        names = new List<string>();
        _studied = new List<string>();
        var picked = Bodies.Count > 0 ? new HashSet<string>(Bodies) : null;
        var list = new List<FlowMesh>();
        foreach (var b in ctx.SolidBodies.OrderBy(b => b.Key, StringComparer.Ordinal))
        {
            if (picked != null ? !picked.Contains(b.Key) : !ExportOp.BodyIsVisible(ctx.Doc, b)) continue;
            var mesh = ctx.MeshOf(b);
            if (mesh.IsEmpty) continue;
            var world = ctx.ComponentToWorld(b.ComponentId);
            var pos = new double[mesh.Positions.Count * 3];
            for (int i = 0; i < mesh.Positions.Count; i++)
            {
                var p = world.IsIdentity ? mesh.Positions[i] : world.TransformPoint(mesh.Positions[i]);
                pos[3 * i] = p.X; pos[3 * i + 1] = p.Y; pos[3 * i + 2] = p.Z;
            }
            var name = ctx.BodyName(b);
            names.Add(name);
            _studied.Add(b.Key);
            list.Add(new FlowMesh(name, pos, mesh.Indices.ToArray()));
        }
        return list;
    }

    // Everything the result depends on: the settings, and the triangles (to a ten-thousandth of a millimetre).
    private static string Key(string settings, List<FlowMesh> meshes)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        sha.AppendData(Encoding.UTF8.GetBytes(settings));
        var buf = new byte[8];
        foreach (var m in meshes)
        {
            foreach (var v in m.Positions) { BitConverter.TryWriteBytes(buf, (long)Math.Round(v * 1e4)); sha.AppendData(buf); }
            foreach (var t in m.Triangles) { BitConverter.TryWriteBytes(buf, (long)t); sha.AppendData(buf); }
            sha.AppendData(Encoding.UTF8.GetBytes("|"));
        }
        return Convert.ToHexString(sha.GetHashAndReset())[..24];
    }

    protected static string Num(double v) => v.ToString("R", CultureInfo.InvariantCulture);

    protected string FluidText() => Fluid == FlowFluid.Custom ? $"custom {Num(Density)} {Num(Viscosity)}" : Fluid.ToString();
}

/// <summary>
/// Wind Tunnel: the design held still in moving fluid (air or water), in a box sized from the design with room
/// ahead, more behind and room beside. Gives the drag and lift (N), their coefficients and the flow round it.
/// </summary>
[Feature("flow_wind_tunnel", "Wind Tunnel", Category = "Flow", Lane = FlowAddon.Lane, Icon = "flow_tunnel", Order = 10,
    Description = "The design in moving air or water: drag, lift and the flow round it (run it with Run).")]
public sealed class WindTunnelFeature : FlowStudyFeature
{
    [Prop("Speed (m/s)", Order = -80, Min = 1e-6, Description = "How fast the fluid comes at the design.")] public double Speed { get; set; } = 10;
    [Prop("Flow Direction", Order = -79, Description = "Which way the fluid moves past the design.")] public TunnelDirection Direction { get; set; } = TunnelDirection.PlusX;
    [Prop("Mirror", Order = -78, Description = "For a design the same on both sides of its middle across an axis: only one half is worked out, so the same cells are finer.")]
    public TunnelMirror Mirror { get; set; } = TunnelMirror.None;
    [Prop("Picture Size", Group = "Display", Order = 102,
        Description = "How much of the tunnel the section and streamlines show. Around the Design: a length of the design ahead of it, three behind (its wake), and its own size (or half its length, if more) above, below and beside. Whole Tunnel: all of it.")]
    public PictureExtent PictureSize { get; set; } = PictureExtent.AroundDesign;
    [Prop("Streamlines Start", Group = "Display", Order = 104,
        Description = "On the Section: a row ahead of the design, up the section plane (just off it, on the side worked out), so the lines run over and under the design against the section. Across the Front: a rake across the design's whole front.")]
    public StreamlineStart StreamlinesStart { get; set; } = StreamlineStart.OnSection;

    // The flow goes round the design, so the design is drawn solid (the section and streamlines are beside and behind it).
    public WindTunnelFeature() { SeeThroughBodies = false; }

    public override string Summary() => $"Wind tunnel, {Fluid} at {Speed:0.###} m/s along {DirectionName(Direction)}";

    internal static string DirectionName(TunnelDirection d) => d.ToString().Replace("Plus", "+").Replace("Minus", "-");

    internal FlowAxis Axis => (FlowAxis)(int)Direction;

    protected override (object Setup, string Settings) Prepare(EvalContext ctx, List<FlowMesh> meshes)
    {
        var setup = new WindTunnelSetup { Speed = Speed, Fluid = TheFluid(), Resolution = Resolution, Direction = Axis, CellBudget = CellBudget > 0 ? CellBudget : null };
        // Up: +Z, or +Y when the flow is along Z.
        setup.Up = Axis.Index() == 2 ? FlowAxis.PlusY : FlowAxis.PlusZ;
        if (Mirror != TunnelMirror.None)
        {
            var side = Mirror switch { TunnelMirror.X => FlowAxis.PlusX, TunnelMirror.Y => FlowAxis.PlusY, _ => FlowAxis.PlusZ };
            if (side.Index() == Axis.Index()) throw new FeatureException("The mirror cannot be across the flow: pick the axis the design is the same on both sides of, not the flow's.");
            setup.Symmetry.Add(side);
        }
        setup.Meshes.AddRange(meshes);
        return (setup, $"tunnel|{FluidText()}|{Num(Speed)}|{Direction}|{Mirror}|{Resolution}|{CellBudget}");
    }
}

/// <summary>
/// Pipe Flow: fluid through a passage of the design, in at one opening and out at another. Gives the pressure drop
/// (Pa), the flow rate and the speeds along the way. Each opening is picked in the view (its rim, or the face it is
/// in) and must be on the outside of the design's box, facing along X, Y or Z, as a pipe's ends are.
/// </summary>
[Feature("flow_pipe", "Pipe Flow", Category = "Flow", Lane = FlowAddon.Lane, Icon = "flow_pipe", Order = 20,
    Description = "Fluid through a passage, in at one opening and out at another: pressure drop and flow (run it with Run).")]
public sealed class PipeFlowFeature : FlowStudyFeature
{
    public PipeFlowFeature() { Fluid = FlowFluid.Water; }

    [Prop("Inlet", Subtype = PropSubtype.TopoSelection, Order = -80, Description = "Where the fluid comes in: the rim of the opening, or the face the opening is in.")]
    public List<BodyTopoRef> Inlet { get; set; } = new();
    [Prop("Outlet", Subtype = PropSubtype.TopoSelection, Order = -79, Description = "Where it goes out: the rim of the opening, or the face it is in.")]
    public List<BodyTopoRef> Outlet { get; set; } = new();
    [Prop("Inlet Side", Order = -78, Description = "Instead of a pick (scripts): the side of the design's box the inlet is on.")] public OpeningSide InletSide { get; set; } = OpeningSide.Auto;
    [Prop("Outlet Side", Order = -77, Description = "Instead of a pick (scripts): the side of the design's box the outlet is on.")] public OpeningSide OutletSide { get; set; } = OpeningSide.Auto;
    [Prop("Given", Order = -70)] public PipeGiven Given { get; set; } = PipeGiven.Speed;
    [Prop("Speed In (m/s)", Order = -69, ShowIf = "Given=Speed", Min = 1e-6, Description = "The mean speed in at the inlet.")] public double Speed { get; set; } = 0.5;
    [Prop("Flow Rate (L/min)", Order = -68, ShowIf = "Given=FlowRate", Min = 1e-6, Description = "How much comes in, in litres a minute.")] public double FlowRate { get; set; } = 1;

    /// <summary>The openings as found (side and a point near each), for the panel and the rake.</summary>
    [JsonIgnore] public (FlowOpening In, FlowOpening Out)? Openings { get; private set; }

    public override string Summary() => $"Pipe flow, {Fluid}, {(Given == PipeGiven.Speed ? $"{Speed:0.###} m/s in" : $"{FlowRate:0.###} L/min")}";

    public override string? MissingInput() =>
        Inlet.Count == 0 && InletSide == OpeningSide.Auto ? "Pick the inlet: the rim of the opening, or the face it is in." :
        Outlet.Count == 0 && OutletSide == OpeningSide.Auto ? "Pick the outlet: the rim of the opening, or the face it is in." : null;

    protected override (object Setup, string Settings) Prepare(EvalContext ctx, List<FlowMesh> meshes)
    {
        var (lo, hi) = FlowMesh.Bounds(meshes);
        var inlet = Opening(ctx, Inlet, InletSide, lo, hi, "inlet");
        var outlet = Opening(ctx, Outlet, OutletSide, lo, hi, "outlet");
        Openings = (inlet, outlet);
        var setup = new PipeFlowSetup { Fluid = TheFluid(), Resolution = Resolution, Inlet = inlet, Outlet = outlet, CellBudget = CellBudget > 0 ? CellBudget : null };
        if (Given == PipeGiven.Speed) setup.Speed = Speed; else setup.FlowRate = FlowRate / 60000;
        setup.Meshes.AddRange(meshes);
        string O(FlowOpening o) => $"{o.Side}:{Num(o.NearX ?? double.NaN)},{Num(o.NearY ?? double.NaN)},{Num(o.NearZ ?? double.NaN)}";
        return (setup, $"pipe|{FluidText()}|{Given}|{Num(Given == PipeGiven.Speed ? Speed : FlowRate)}|{O(inlet)}|{O(outlet)}|{Resolution}|{CellBudget}");
    }

    // An opening from what was picked: a planar face (the opening is the hole in it) or an edge of the rim (the
    // opening is the one nearest the rim's middle). Either must lie on a side of the design's box.
    private static FlowOpening Opening(EvalContext ctx, List<BodyTopoRef> picks, OpeningSide side, double[] lo, double[] hi, string what)
    {
        if (picks.Count == 0)
        {
            if (side == OpeningSide.Auto) throw new FeatureException($"Pick the {what}: the rim of the opening, or the face it is in.");
            return new FlowOpening((FlowAxis)((int)side - 1));
        }
        var pick = picks[0];
        var (body, mesh, idx) = ctx.ResolveTopo(pick.BodyKey, pick.Topo);
        var world = ctx.ComponentToWorld(body.ComponentId);
        var points = new List<Vec3d>();
        Vec3d? centre = null;
        if (pick.Topo.Kind == TopoKind.Face)
        {
            var face = mesh.Faces[idx];
            if (face.Kind != SurfaceKind.Plane) throw new FeatureException($"The {what} face is not flat: pick a flat face with the opening in it, or the opening's rim.");
            for (int t = 0; t < mesh.TriangleFace.Count; t++)
                if (mesh.TriangleFace[t] == idx)
                    for (int k = 0; k < 3; k++) points.Add(mesh.Positions[mesh.Indices[3 * t + k]]);
        }
        else if (pick.Topo.Kind == TopoKind.Edge)
        {
            var edge = mesh.Edges[idx];
            points.AddRange(edge.Points);
            if (edge.Kind == CurveKind.Circle) centre = edge.Origin;
        }
        else throw new FeatureException($"Pick a face or an edge for the {what}.");
        if (points.Count == 0) throw new FeatureException($"The {what} picked has no shape to go by.");
        for (int i = 0; i < points.Count; i++) points[i] = world.IsIdentity ? points[i] : world.TransformPoint(points[i]);
        if (centre is { } c0 && !world.IsIdentity) centre = world.TransformPoint(c0);
        // Which side of the box: every point on one side's plane (within a hair of the design's size).
        double size = Math.Max(hi[0] - lo[0], Math.Max(hi[1] - lo[1], hi[2] - lo[2]));
        double tol = Math.Max(1e-3, 1e-4 * size);
        int found = -1;
        for (int a = 0; a < 3 && found < 0; a++)
        {
            if (points.All(p => Math.Abs(Get(p, a) - lo[a]) <= tol)) found = 2 * a + 1;       // minus side
            else if (points.All(p => Math.Abs(Get(p, a) - hi[a]) <= tol)) found = 2 * a;      // plus side
        }
        if (found < 0) throw new FeatureException($"The {what} must be on the outside of the design's box, facing along X, Y or Z (where a pipe's end is): the one picked is not.");
        var axis = (FlowAxis)found;
        Vec3d mid = centre ?? new Vec3d(points.Average(p => p.X), points.Average(p => p.Y), points.Average(p => p.Z));
        // The opening nearest the middle of what was picked (a rim's centre; for a face, the middle of the face).
        return new FlowOpening(axis, mid.X, mid.Y, mid.Z);
    }

    private static double Get(Vec3d p, int a) => a == 0 ? p.X : a == 1 ? p.Y : p.Z;
}
