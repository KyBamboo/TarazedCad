namespace TarazedCad.Flow;

public enum StudyKind { WindTunnel, PipeFlow }

/// <summary>
/// A study made ready to run: the grid with its solids and sides, the solver's numbers, and how lattice units turn
/// into real ones. Lattice: a cell is 1 long, a step is 1 long, the fluid's density is 1. Real: the cell is
/// <see cref="FlowGrid.Dx"/> mm, a step lasts <see cref="StepSeconds"/>, the fluid is the setup's.
/// </summary>
public sealed class FlowCase
{
    internal FlowCase(StudyKind kind, FlowGrid grid, SolverSettings solver, Fluid fluid, double speed, double latticeSpeed)
    {
        Kind = kind; Grid = grid; Solver = solver; Fluid = fluid; Speed = speed; LatticeSpeed = latticeSpeed;
    }

    public StudyKind Kind { get; }
    public FlowGrid Grid { get; }
    /// <summary>How the solver keeps the cells: the whole box, or only the fluid ones (a passage in a mostly solid box).</summary>
    public GridLayout Layout { get; set; } = GridLayout.Box;
    public SolverSettings Solver { get; }
    public Fluid Fluid { get; }
    /// <summary>The speed everything is scaled on (m/s): the oncoming flow, or the mean speed in at the inlet.</summary>
    public double Speed { get; }
    /// <summary>That speed in lattice units.</summary>
    public double LatticeSpeed { get; }

    public double CellMetres => Grid.Dx / 1000;
    /// <summary>m/s per lattice unit of speed.</summary>
    public double VelocityScale => Speed / LatticeSpeed;
    /// <summary>How long one step is (s).</summary>
    public double StepSeconds => CellMetres / VelocityScale;
    /// <summary>Pa per lattice unit of density above 1 (p = (rho - 1) / 3 in lattice units).</summary>
    public double PressureScale => Fluid.Density * VelocityScale * VelocityScale / 3;
    /// <summary>N per lattice unit of force.</summary>
    public double ForceScale => Fluid.Density * CellMetres * CellMetres * VelocityScale * VelocityScale;

    public double Reynolds { get; internal set; }
    /// <summary>The size the Reynolds number is on (mm) and what it is.</summary>
    public double ReferenceLength { get; internal set; }
    public string ReferenceName { get; internal set; } = "";

    // Wind tunnel.
    public int FlowAxis { get; internal set; }
    public int FlowSign { get; internal set; } = 1;
    public int UpAxis { get; internal set; } = 2;
    public int UpSign { get; internal set; } = 1;
    /// <summary>The design's area seen from ahead (m², whole design when it is a half model).</summary>
    public double FrontalArea { get; internal set; }
    /// <summary>What each force component is multiplied by for the mirror planes (2 per plane along it, 0 across).</summary>
    public double[] ForceFactor { get; internal set; } = { 1, 1, 1 };
    /// <summary>Share of the design's volume in parts thinner than a cell, left out of the grid.</summary>
    public double LostShare { get; internal set; }
    /// <summary>Share of the tunnel's cross-section the design takes.</summary>
    public double Blockage { get; internal set; }

    // Pipe flow.
    public int[] InletCells { get; internal set; } = Array.Empty<int>();
    public int[] OutletCells { get; internal set; } = Array.Empty<int>();
    public GridSide InletSide { get; internal set; }
    public GridSide OutletSide { get; internal set; }
    /// <summary>The inlet's area (m²) and the diameter of a circle that size (mm).</summary>
    public double InletArea { get; internal set; }
    public double EquivalentDiameter { get; internal set; }
    /// <summary>The narrowest part of the passage (mm across, roughly) and where it is (mm).</summary>
    public double NarrowestWidth { get; internal set; }
    public (double X, double Y, double Z) NarrowestAt { get; internal set; }

    /// <summary>Steps: at least this many before the result may be called settled; the stretch compared; the most.</summary>
    public long MinSteps { get; internal set; }
    public long WindowSteps { get; internal set; }
    public long MaxSteps { get; internal set; }
    /// <summary>Steps over which a pipe's inlet speed is brought up from 0 (a gentle start).</summary>
    public long RampSteps { get; internal set; }
    /// <summary>A guess at how many steps the run will take (for progress).</summary>
    public long ExpectedSteps { get; internal set; }

    /// <summary>What to know about this study before reading its numbers (plain sentences).</summary>
    public List<string> Notes { get; } = new();
}
