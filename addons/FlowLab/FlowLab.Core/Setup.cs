namespace TarazedCad.Flow;

/// <summary>A fluid: density (kg/m³), kinematic viscosity (m²/s) and speed of sound (m/s).</summary>
public sealed record Fluid(string Name, double Density, double KinematicViscosity, double SpeedOfSound)
{
    public static readonly Fluid Air = new("Air at 20 °C", 1.204, 1.516e-5, 343.2);
    public static readonly Fluid Water = new("Water at 20 °C", 998.2, 1.004e-6, 1482);
    /// <summary>Dynamic viscosity (Pa·s).</summary>
    public double DynamicViscosity => Density * KinematicViscosity;
}

/// <summary>How many cells the fluid is worked out on: more is finer and slower.</summary>
/// <summary>
/// How many cells a study is worked out on. Quick is for a first look, and for the browser version, where the solver
/// has one thread: it is coarser than Coarse, and its notes say what that costs.
/// </summary>
public enum FlowResolution { Quick, Coarse, Medium, Fine }

/// <summary>Which way the fluid moves (wind tunnel) or which side of the design's box a side is.</summary>
public enum FlowAxis { PlusX, MinusX, PlusY, MinusY, PlusZ, MinusZ }

public static class FlowAxes
{
    /// <summary>
    /// Cell budget of a resolution: about 250 thousand, 1 million, 2.5 million cells. A wind tunnel counts the whole
    /// box (nearly all of it is fluid); pipe flow counts the fluid cells only.
    /// </summary>
    public static int Cells(FlowResolution r) => r switch { FlowResolution.Quick => 60_000, FlowResolution.Coarse => 250_000, FlowResolution.Medium => 1_000_000, _ => 2_500_000 };
    public static int Index(this FlowAxis a) => (int)a / 2;
    public static int Sign(this FlowAxis a) => (int)a % 2 == 0 ? 1 : -1;
    public static string Name(this FlowAxis a) => (a.Sign() > 0 ? "+" : "-") + "XYZ"[a.Index()];
    /// <summary>The grid side on that side of the box (+X is the high-x side).</summary>
    public static GridSide Side(this FlowAxis a) => (GridSide)(2 * a.Index() + (a.Sign() > 0 ? 1 : 0));
}

/// <summary>
/// A virtual wind tunnel: the design held still in a box of moving fluid. The box is sized from the design (room
/// ahead, more behind, room at the sides) and its sides let the fluid slide. Speeds in m/s, sizes in mm.
/// </summary>
public sealed class WindTunnelSetup
{
    public List<FlowMesh> Meshes { get; } = new();
    /// <summary>Which way the fluid moves past the design.</summary>
    public FlowAxis Direction { get; set; } = FlowAxis.PlusX;
    /// <summary>Which way is up, for lift (must be across the flow).</summary>
    public FlowAxis Up { get; set; } = FlowAxis.PlusZ;
    public double Speed { get; set; } = 10;
    public Fluid Fluid { get; set; } = Fluid.Air;
    public FlowResolution Resolution { get; set; } = FlowResolution.Coarse;
    /// <summary>A cell budget of its own instead of the resolution's (tests).</summary>
    public int? CellBudget { get; set; }
    /// <summary>The size the Reynolds number and nothing else is taken on (mm); default: the design's size across the flow.</summary>
    public double? ReferenceLength { get; set; }
    /// <summary>Room ahead of, behind and beside the design, in sizes of the design (its size across the flow, or half its length if more).</summary>
    /// <remarks>
    /// Measured on the test sphere at Reynolds 100 (about 10 cells across): 1.5 ahead and beside put the drag 11 %
    /// high, 2 put it 7 % high, 3 put it 3 % high — the tunnel's walls and inlet crowd the flow. 2.5 is the default.
    /// </remarks>
    public double Ahead { get; set; } = 2.5;
    public double Behind { get; set; } = 5;
    public double Beside { get; set; } = 2.5;
    /// <summary>
    /// Sides where the design is cut in half by a mirror plane through the middle of its box (a half model): the
    /// tunnel stops there with a slip wall, and forces and area are doubled for each.
    /// </summary>
    public List<FlowAxis> Symmetry { get; } = new();
    /// <summary>The fluid's speed in lattice units (cells per step): lower is closer to incompressible but slower.</summary>
    public double LatticeSpeed { get; set; } = 0.06;
    /// <summary>How many times the fluid may cross the tunnel before the run stops anyway.</summary>
    public double MaxFlowThroughs { get; set; } = 10;
}

/// <summary>
/// Flow through a passage of the design: in at one opening, out at another. Both openings must be on the outside of
/// the design's box (where a pipe's ends are). The fluid fills only the space joined to the inlet.
/// </summary>
public sealed class PipeFlowSetup
{
    public List<FlowMesh> Meshes { get; } = new();
    public FlowOpening Inlet { get; set; } = new(FlowAxis.MinusX);
    public FlowOpening Outlet { get; set; } = new(FlowAxis.PlusX);
    /// <summary>Mean speed in at the inlet (m/s); or give <see cref="FlowRate"/> instead.</summary>
    public double? Speed { get; set; }
    /// <summary>Volume per second in (m³/s).</summary>
    public double? FlowRate { get; set; }
    public Fluid Fluid { get; set; } = Fluid.Water;
    public FlowResolution Resolution { get; set; } = FlowResolution.Coarse;
    /// <summary>A budget of its own instead of the resolution's: how many fluid cells (tests).</summary>
    public int? CellBudget { get; set; }
    /// <summary>A cell size of its own (mm), instead of one chosen from the budget (tests).</summary>
    public double? CellSize { get; set; }
    /// <summary>Which way the solver keeps the cells (default: only the fluid ones when under half the box is fluid).</summary>
    public GridLayout? Layout { get; set; }
    /// <summary>The fluid's mean inlet speed in lattice units (lowered by itself where the passage narrows).</summary>
    public double LatticeSpeed { get; set; } = 0.05;
    public double MaxFlowThroughs { get; set; } = 12;
}

/// <summary>
/// An opening on one side of the design's box. Without a point: every opening on that side that is closed round
/// (not touching the side's edge), as a pipe's bore is. With a point (mm): the one opening nearest it.
/// </summary>
public sealed record FlowOpening(FlowAxis Side, double? NearX = null, double? NearY = null, double? NearZ = null);

/// <summary>A study that cannot be run as set up; the message says why in plain words.</summary>
public sealed class FlowRefusal : Exception
{
    public FlowRefusal(string message) : base(message) { }
}
