namespace TarazedCad.Flow;

/// <summary>What the edge of the grid does on one side, cell by cell.</summary>
public enum FaceKind : byte
{
    /// <summary>A wall the fluid sticks to (no slip): what a pipe's end is, apart from its opening.</summary>
    Wall,
    /// <summary>A wall the fluid slides along without friction: a wind tunnel's sides, and a symmetry plane.</summary>
    Slip,
    /// <summary>Fluid comes in here at a set speed.</summary>
    Inlet,
    /// <summary>Fluid leaves here; the pressure here is the zero the other pressures are measured from.</summary>
    Outlet,
    /// <summary>What leaves on this side comes back in on the opposite side (both sides of an axis; tests only).</summary>
    Periodic,
}

/// <summary>The six sides of the grid, in this order everywhere: -X, +X, -Y, +Y, -Z, +Z.</summary>
public enum GridSide { MinusX, PlusX, MinusY, PlusY, MinusZ, PlusZ }

/// <summary>
/// The grid the fluid is worked out on: a box of equal cubic cells, which cells are solid, and what each side
/// of the box does. Sizes in millimetres; cell (0,0,0) has its lower corner at the origin.
/// </summary>
public sealed class FlowGrid
{
    public FlowGrid(int nx, int ny, int nz, double originX, double originY, double originZ, double dx)
    {
        if (nx < 3 || ny < 1 || nz < 1) throw new ArgumentException("The grid is too small.");
        Nx = nx; Ny = ny; Nz = nz;
        OriginX = originX; OriginY = originY; OriginZ = originZ; Dx = dx;
        Solid = new byte[(long)nx * ny * nz <= int.MaxValue ? nx * ny * nz : throw new ArgumentException("The grid is too big.")];
        Faces = new FaceKind[6][];
        for (int s = 0; s < 6; s++) Faces[s] = new FaceKind[FaceCells(s)];
    }

    public int Nx { get; }
    public int Ny { get; }
    public int Nz { get; }
    public int N => Nx * Ny * Nz;
    public double OriginX { get; }
    public double OriginY { get; }
    public double OriginZ { get; }
    /// <summary>The size of a cell (mm).</summary>
    public double Dx { get; }

    /// <summary>1 where the cell is solid (or shut off from the fluid), 0 where fluid can be.</summary>
    public byte[] Solid { get; }

    /// <summary>Per side, what each cell of that side does (see <see cref="FaceIndex"/> for the order).</summary>
    public FaceKind[][] Faces { get; }

    /// <summary>
    /// Where a solid wall crosses the link between a fluid cell and a solid neighbour, as the fraction of the way from
    /// the fluid cell's centre to the neighbour's centre (0..1). Key: cell index * 19 + q, for the population q that
    /// arrives at the fluid cell from the solid side (so the wall lies along -c_q). Missing: halfway.
    /// </summary>
    public Dictionary<long, float> WallHit { get; } = new();

    public int Index(int x, int y, int z) => x + Nx * (y + Ny * z);

    public (int X, int Y, int Z) Cell(int i) => (i % Nx, i / Nx % Ny, i / (Nx * Ny));

    /// <summary>The centre of a cell (mm).</summary>
    public (double X, double Y, double Z) Centre(int x, int y, int z) =>
        (OriginX + (x + 0.5) * Dx, OriginY + (y + 0.5) * Dx, OriginZ + (z + 0.5) * Dx);

    public int FaceCells(int side) => side switch { 0 or 1 => Ny * Nz, 2 or 3 => Nx * Nz, _ => Nx * Ny };

    /// <summary>The place of a cell in its side's list: X sides by (y, z), Y sides by (x, z), Z sides by (x, y).</summary>
    public int FaceIndex(int side, int x, int y, int z) => side switch { 0 or 1 => y + Ny * z, 2 or 3 => x + Nx * z, _ => x + Nx * y };

    /// <summary>Sets a whole side.</summary>
    public void SetSide(GridSide side, FaceKind kind) => Array.Fill(Faces[(int)side], kind);

    public bool IsSolid(int x, int y, int z) => Solid[Index(x, y, z)] != 0;

    public int SolidCount() { int n = 0; foreach (var b in Solid) n += b; return n; }
}
