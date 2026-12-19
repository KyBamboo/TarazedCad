namespace TarazedCad.Flow;

/// <summary>How a solver keeps its cells.</summary>
public enum GridLayout
{
    /// <summary>Every cell of the box, solid ones too (fast where most of the box is fluid: a wind tunnel).</summary>
    Box,
    /// <summary>Only the fluid cells, each with a list of where its neighbours are (a pipe inside a block).</summary>
    Sparse,
}

/// <summary>
/// What a lattice Boltzmann solver offers, whichever way it keeps its cells (<see cref="LbmSolver"/>: the whole box;
/// <see cref="SparseLbmSolver"/>: the fluid cells only). Cell lists are box indices (x + Nx (y + Ny z)); fields are
/// per fluid cell, in the order of <see cref="Cells"/>. All in lattice units.
/// </summary>
public interface IFlowSolver
{
    FlowGrid Grid { get; }
    SolverSettings Settings { get; }
    GridLayout Layout { get; }
    /// <summary>The fluid cells, numbered in the box's order.</summary>
    CellIndex Cells { get; }
    long Steps { get; }
    int FluidCells { get; }
    /// <summary>Scales the inlet speed (a gentle start for pipes: 0 to 1 over the first steps).</summary>
    double InletScale { get; set; }
    /// <summary>Force the fluid put on the solids in the last step.</summary>
    (double X, double Y, double Z) Force { get; }
    void Initialise(double ux, double uy, double uz);
    void Step(int count = 1);
    /// <summary>Density and speed of one cell; a solid cell reads as at rest.</summary>
    (double Rho, double Ux, double Uy, double Uz) At(int x, int y, int z);
    /// <summary>Density and speed of every fluid cell, in the order of <see cref="Cells"/>.</summary>
    void FluidFields(float[] rho, float[] ux, float[] uy, float[] uz);
    /// <summary>Adds every fluid cell's density less one and speed to the sums (time averages: <see cref="FlowRun"/>).</summary>
    void AddFluidFields(float[] drho, float[] ux, float[] uy, float[] uz);
    double MeanDensity(IReadOnlyList<int> cells);
    double SumVelocity(IReadOnlyList<int> cells, int axis);
    /// <summary>The fastest speed anywhere; NaN if the run has broken down.</summary>
    double MaxSpeed();
    /// <summary>The modelled (eddy) viscosity beside the walls as a share of the fluid's own (see <see cref="LbmSolver.WallEddyShare"/>).</summary>
    double WallEddyShare();
}
