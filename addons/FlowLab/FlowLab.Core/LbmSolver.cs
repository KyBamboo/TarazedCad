using System.Numerics;
using System.Runtime.CompilerServices;

namespace TarazedCad.Flow;

/// <summary>How the cells relax toward the balanced state after each move.</summary>
public enum Collision
{
    /// <summary>
    /// Two relaxation times (TRT): the even and odd parts of the populations relax at different rates tied by the
    /// "magic" 3/16, which puts a bounce-back wall exactly halfway between cells whatever the viscosity. Default.
    /// </summary>
    Trt,
    /// <summary>One relaxation time (BGK): kept to show (in a test) why TRT is used; its walls move with the viscosity.</summary>
    Bgk,
    /// <summary>
    /// Regularized BGK (Latt and Chopard): before relaxing, the populations are rebuilt from density, speed and
    /// shear alone, which throws away the higher, non-physical parts. Stays stable where the viscosity is almost
    /// nothing (fast or large flows), where TRT and plain BGK break down. Its walls drift as BGK's do, which near
    /// that viscosity is slight.
    /// </summary>
    Regularized,
}

/// <summary>How the viscosity added for motion finer than the grid (the eddy viscosity) is worked out.</summary>
public enum EddyModel
{
    /// <summary>Smagorinsky: from the shear the populations carry. Simple and local, but it also acts in smooth shear and at walls.</summary>
    Smagorinsky,
    /// <summary>
    /// Vreman (2004): from the speed's gradients (the neighbours' speeds of the step before). It is nothing in pure
    /// shear and next to walls, where Smagorinsky over-damps smooth flow.
    /// </summary>
    Vreman,
}

/// <summary>Numbers of the solver itself, all in lattice units (cell size 1, step 1).</summary>
public sealed class SolverSettings
{
    /// <summary>Relaxation time of the fluid's own viscosity: viscosity = (Tau0 - 0.5) / 3. Must be above 0.5.</summary>
    public double Tau0 { get; set; } = 0.8;
    /// <summary>Smagorinsky constant of the eddy viscosity for flow the grid cannot follow (0 = none).</summary>
    public double Smagorinsky { get; set; } = 0.12;
    public EddyModel Eddy { get; set; } = EddyModel.Smagorinsky;
    /// <summary>Vreman's constant (2.5 times the square of a Smagorinsky constant of 0.17).</summary>
    public double VremanConstant { get; set; } = 0.07;
    public Collision Collision { get; set; } = Collision.Trt;
    /// <summary>TRT's magic number (3/16: halfway walls stay halfway).</summary>
    public double Magic { get; set; } = 3.0 / 16.0;
    /// <summary>
    /// The longest the odd parts may take to relax (TRT). The magic number ties it to the even parts' time, and as the
    /// viscosity goes to nothing it grows without end; past this it is held (the walls drift a little off halfway).
    /// </summary>
    public double OddTauCap { get; set; } = 1e9;
    /// <summary>Walls placed where the surface really crosses each link (Bouzidi), not halfway.</summary>
    public bool InterpolatedWalls { get; set; } = true;
    /// <summary>Speed of the fluid coming in at <see cref="FaceKind.Inlet"/> cells (lattice units, per axis).</summary>
    public double InletX { get; set; }
    public double InletY { get; set; }
    public double InletZ { get; set; }
    /// <summary>Density held at <see cref="FaceKind.Outlet"/> cells (1 = the reference; pressures are from here).</summary>
    public double OutletDensity { get; set; } = 1.0;
    /// <summary>
    /// Thickened layers (sponges): extra relaxation time by cell coordinate along each axis; a cell takes the most of
    /// its three. Used before the outlet so eddies die before they reach it, and along the inlet and the sides so
    /// pressure waves are worn down (thickening fluid that moves evenly does not change how it moves). Null: none.
    /// </summary>
    public float[]? SpongeX { get; set; }
    public float[]? SpongeY { get; set; }
    public float[]? SpongeZ { get; set; }
    /// <summary>
    /// Absorbing layers: after each step a cell's pressure is drawn this share of the way back to the reference (per
    /// coordinate along each axis; a cell takes the most of its three), its speed left alone. Far out ahead of and
    /// beside the design the pressure is the oncoming stream's anyway, so this changes little there, but it swallows
    /// the pressure waves the start sends out, which the walls and the inlet would otherwise send back and forth.
    /// </summary>
    public float[]? AbsorbX { get; set; }
    public float[]? AbsorbY { get; set; }
    public float[]? AbsorbZ { get; set; }
}

/// <summary>
/// The lattice Boltzmann solver (D3Q19), in its incompressible form (He and Luo, 1997: the speed is the momentum,
/// so mass is kept as volume even where the pressure differs a lot, as along a long pipe). Each step moves every population one cell along its direction and relaxes
/// it toward balance; walls send populations back where they came from. Populations are kept as their difference from
/// fluid at rest (f - w), so small pressure differences survive single precision. Two copies of the populations are
/// kept (read one, write the other). Most cells are "plain" (no wall, no side, no sponge next to them) and take the
/// short path; the rest take the careful path one population at a time.
/// </summary>
public sealed unsafe class LbmSolver : IFlowSolver
{
    private readonly FlowGrid _grid;
    private readonly SolverSettings _s;
    private float[] _a, _b;
    private readonly byte[] _kind;      // 0 plain fluid, 1 careful fluid, 2 solid
    private readonly int[] _slow;       // the careful cells
    private readonly float[] _hit;      // 19 per careful cell: where the wall crosses that link (NaN: none or halfway)
    private readonly float[] _spX, _spY, _spZ; // extra relaxation time per coordinate (sponges)
    private float[]? _vx, _vy, _vz, _wx, _wy, _wz;   // speeds of the last step (read) and this one (written), for Vreman
    private readonly float[] _abX, _abY, _abZ; // pressure drawn back per step, per coordinate (absorbing layers)
    private readonly int _nx, _ny, _nz, _n;
    private readonly int[] _base = new int[19];
    private readonly bool[] _periodic = new bool[3];

    public LbmSolver(FlowGrid grid, SolverSettings settings)
    {
        _grid = grid; _s = settings;
        _nx = grid.Nx; _ny = grid.Ny; _nz = grid.Nz; _n = grid.N;
        if (settings.Tau0 <= 0.5) throw new ArgumentException("The relaxation time must be above 0.5.");
        if ((long)_n * 19 > int.MaxValue) throw new ArgumentException("The grid is too big.");
        _a = new float[_n * 19];
        _b = new float[_n * 19];
        for (int q = 0; q < 19; q++) _base[q] = q * _n - (D3Q19.Cx[q] + _nx * (D3Q19.Cy[q] + _ny * D3Q19.Cz[q]));
        for (int ax = 0; ax < 3; ax++)
            _periodic[ax] = grid.Faces[2 * ax].Length > 0 && grid.Faces[2 * ax][0] == FaceKind.Periodic;

        _spX = settings.SpongeX is { } spx && spx.Length == _nx ? spx : new float[_nx];
        _spY = settings.SpongeY is { } spy && spy.Length == _ny ? spy : new float[_ny];
        _spZ = settings.SpongeZ is { } spz && spz.Length == _nz ? spz : new float[_nz];
        _abX = settings.AbsorbX is { } abx && abx.Length == _nx ? abx : new float[_nx];
        _abY = settings.AbsorbY is { } aby && aby.Length == _ny ? aby : new float[_ny];
        _abZ = settings.AbsorbZ is { } abz && abz.Length == _nz ? abz : new float[_nz];
        if (settings.Eddy == EddyModel.Vreman)
        { _vx = new float[_n]; _vy = new float[_n]; _vz = new float[_n]; _wx = new float[_n]; _wy = new float[_n]; _wz = new float[_n]; }

        _kind = new byte[_n];
        var slow = new List<int>();
        for (int z = 0; z < _nz; z++)
            for (int y = 0; y < _ny; y++)
                for (int x = 0; x < _nx; x++)
                {
                    int i = grid.Index(x, y, z);
                    if (grid.Solid[i] != 0) { _kind[i] = 2; continue; }
                    bool careful = x == 0 || y == 0 || z == 0 || x == _nx - 1 || y == _ny - 1 || z == _nz - 1;
                    for (int q = 1; q < 19 && !careful; q++)
                    {
                        int sx = x - D3Q19.Cx[q], sy = y - D3Q19.Cy[q], sz = z - D3Q19.Cz[q];
                        if (sx < 0 || sy < 0 || sz < 0 || sx >= _nx || sy >= _ny || sz >= _nz) { careful = true; break; }
                        if (grid.Solid[grid.Index(sx, sy, sz)] != 0) careful = true;
                    }
                    if (careful) { _kind[i] = 1; slow.Add(i); }
                }
        _slow = slow.ToArray();
        _hit = new float[_slow.Length * 19];
        Array.Fill(_hit, float.NaN);
        for (int s = 0; s < _slow.Length; s++)
            for (int q = 1; q < 19; q++)
                if (grid.WallHit.TryGetValue((long)_slow[s] * 19 + q, out var h)) _hit[s * 19 + q] = h;
        FluidCells = _n - grid.SolidCount();
        Initialise(0, 0, 0);
    }

    /// <summary>Test hook: false makes every plain cell take the one-at-a-time path (the vector path must agree).</summary>
    internal static bool AllowVectors { get; set; } = true;

    public FlowGrid Grid => _grid;
    public SolverSettings Settings => _s;
    public GridLayout Layout => GridLayout.Box;
    private CellIndex? _cells;
    public CellIndex Cells => _cells ??= CellIndex.FromMask(_grid.Solid, _nx, _ny, _nz);
    public long Steps { get; private set; }
    public int FluidCells { get; }
    public int CarefulCells => _slow.Length;

    /// <summary>Scales the inlet speed (a gentle start for pipes: 0 to 1 over the first steps).</summary>
    public double InletScale { get; set; } = 1.0;

    /// <summary>Force the fluid put on the solids in the last step (lattice units).</summary>
    public (double X, double Y, double Z) Force { get; private set; }

    private int AxisLength(int axis) => axis == 0 ? _nx : axis == 1 ? _ny : _nz;

    /// <summary>Every fluid cell at the balanced state of density 1 moving at the given speed (lattice units).</summary>
    public void Initialise(double ux, double uy, double uz)
    {
        float usq = (float)(1.5 * (ux * ux + uy * uy + uz * uz));
        for (int i = 0; i < _n; i++)
            for (int q = 0; q < 19; q++)
            {
                float cu = (float)(D3Q19.Cx[q] * ux + D3Q19.Cy[q] * uy + D3Q19.Cz[q] * uz);
                float v = _kind[i] == 2 ? 0 : D3Q19.W[q] * (3 * cu + 4.5f * cu * cu - usq);
                _a[q * _n + i] = v; _b[q * _n + i] = v;
            }
        if (_vx != null)
            for (int i = 0; i < _n; i++)
            {
                bool solid = _kind[i] == 2;
                _vx[i] = _wx![i] = solid ? 0 : (float)ux; _vy![i] = _wy![i] = solid ? 0 : (float)uy; _vz![i] = _wz![i] = solid ? 0 : (float)uz;
            }
        Steps = 0;
    }

    /// <summary>Moves the fluid on by the given number of steps.</summary>
    public void Step(int count = 1)
    {
        for (int k = 0; k < count; k++) StepOnce();
    }

    private void StepOnce()
    {
        float tau0 = (float)_s.Tau0;
        float smag18 = _vx != null ? 0 : (float)(18 * _s.Smagorinsky * _s.Smagorinsky);
        float magic = (float)_s.Magic;
        float minOdd = (float)(1 / _s.OddTauCap);
        int mode = (int)_s.Collision;
        Parallel.For(0, _nz, z => PlainSlice(z, tau0, smag18, magic, minOdd, mode));

        double fx = 0, fy = 0, fz = 0;
        object gate = new();
        int chunks = Math.Max(1, Math.Min(Environment.ProcessorCount * 4, _slow.Length / 256 + 1));
        Parallel.For(0, chunks, () => (0.0, 0.0, 0.0), (c, _, acc) =>
        {
            int from = (int)((long)_slow.Length * c / chunks), to = (int)((long)_slow.Length * (c + 1) / chunks);
            double ax = acc.Item1, ay = acc.Item2, az = acc.Item3;
            for (int s = from; s < to; s++) CarefulCell(s, tau0, smag18, magic, minOdd, mode, ref ax, ref ay, ref az);
            return (ax, ay, az);
        }, acc => { lock (gate) { fx += acc.Item1; fy += acc.Item2; fz += acc.Item3; } });
        Force = (fx, fy, fz);
        (_a, _b) = (_b, _a);
        if (_vx != null) { (_vx, _wx) = (_wx, _vx); (_vy, _wy) = (_wy, _vy); (_vz, _wz) = (_wz, _vz); }
        Steps++;
    }

    // Vreman's eddy viscosity from the speed's gradients (central differences of last step's speeds; a solid
    // neighbour counts as still, a side of the grid as the same as here). Nothing in pure shear or at a wall.
    private float VremanNu(int x, int y, int z)
    {
        float* g = stackalloc float[9];          // g[d * 3 + c] = d u_c / d x_d
        int i = x + _nx * (y + _ny * z);
        for (int d = 0; d < 3; d++)
        {
            int dx = d == 0 ? 1 : 0, dy = d == 1 ? 1 : 0, dz = d == 2 ? 1 : 0;
            Speed(x + dx, y + dy, z + dz, i, out var px, out var py, out var pz);
            Speed(x - dx, y - dy, z - dz, i, out var mx, out var my, out var mz);
            g[d * 3] = 0.5f * (px - mx); g[d * 3 + 1] = 0.5f * (py - my); g[d * 3 + 2] = 0.5f * (pz - mz);
        }
        return Vreman(g, (float)_s.VremanConstant);
    }

    private void Speed(int x, int y, int z, int here, out float ux, out float uy, out float uz)
    {
        int j = x < 0 || y < 0 || z < 0 || x >= _nx || y >= _ny || z >= _nz ? here : x + _nx * (y + _ny * z);
        if (_kind[j] == 2) { ux = uy = uz = 0; return; }
        ux = _vx![j]; uy = _vy![j]; uz = _vz![j];
    }

    internal static float Vreman(float* g, float c)
    {
        float aa = 0;
        for (int k = 0; k < 9; k++) aa += g[k] * g[k];
        if (aa < 1e-20f) return 0;
        float B(int p, int q) => g[p] * g[q] + g[3 + p] * g[3 + q] + g[6 + p] * g[6 + q];
        float b00 = B(0, 0), b11 = B(1, 1), b22 = B(2, 2), b01 = B(0, 1), b02 = B(0, 2), b12 = B(1, 2);
        float bb = b00 * b11 - b01 * b01 + b00 * b22 - b02 * b02 + b11 * b22 - b12 * b12;
        return bb <= 0 ? 0 : c * MathF.Sqrt(bb / aa);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector<float> VremanWide(float* vx, float* vy, float* vz, int i, int sy, int sz, float c)
    {
        var half = new Vector<float>(0.5f);
        Vector<float> D(float* v, int step) => half * (Unsafe.ReadUnaligned<Vector<float>>(v + i + step) - Unsafe.ReadUnaligned<Vector<float>>(v + i - step));
        var g00 = D(vx, 1); var g01 = D(vy, 1); var g02 = D(vz, 1);
        var g10 = D(vx, sy); var g11 = D(vy, sy); var g12 = D(vz, sy);
        var g20 = D(vx, sz); var g21 = D(vy, sz); var g22 = D(vz, sz);
        var aa = g00 * g00 + g01 * g01 + g02 * g02 + g10 * g10 + g11 * g11 + g12 * g12 + g20 * g20 + g21 * g21 + g22 * g22;
        var b00 = g00 * g00 + g10 * g10 + g20 * g20; var b11 = g01 * g01 + g11 * g11 + g21 * g21; var b22 = g02 * g02 + g12 * g12 + g22 * g22;
        var b01 = g00 * g01 + g10 * g11 + g20 * g21; var b02 = g00 * g02 + g10 * g12 + g20 * g22; var b12 = g01 * g02 + g11 * g12 + g21 * g22;
        var bb = Vector.Max(Vector<float>.Zero, b00 * b11 - b01 * b01 + b00 * b22 - b02 * b02 + b11 * b22 - b12 * b12);
        var ok = Vector.GreaterThan(aa, new Vector<float>(1e-20f));
        var nu = new Vector<float>(c) * Vector.SquareRoot(bb / Vector.Max(aa, new Vector<float>(1e-20f)));
        return Vector.ConditionalSelect(ok, nu, Vector<float>.Zero);
    }

    private void PlainSlice(int z, float tau0, float smag18, float magic, float minOdd, int mode)
    {
        float* f = stackalloc float[19];
        int* bs = stackalloc int[19];
        Vector<float>* fv = stackalloc Vector<float>[19];
        for (int q = 0; q < 19; q++) bs[q] = _base[q];
        int n = _n, width = Vector<float>.Count;
        bool wide = AllowVectors && Vector.IsHardwareAccelerated && width >= 4;
        fixed (float* a = _a, b = _b)
        fixed (byte* kind = _kind)
        {
            for (int y = 0; y < _ny; y++)
            {
                int row = _nx * (y + _ny * z);
                float rowSponge = MathF.Max(_spY[y], _spZ[z]);
                float rowPull = MathF.Max(_abY[y], _abZ[z]);
                int x = 0;
                while (x < _nx)
                {
                    if (kind[row + x] != 0) { x++; continue; }
                    int end = x + 1;
                    while (end < _nx && kind[row + end] == 0) end++;
                    // A run of plain cells side by side: their populations lie side by side too, so several cells
                    // go at once in one vector each.
                    if (wide)
                        fixed (float* spx = _spX, abx = _abX, vx = _vx, vy = _vy, vz = _vz, wx = _wx, wy = _wy, wz = _wz)
                            for (; x + width <= end; x += width)
                            {
                                var tau = new Vector<float>(tau0) + Vector.Max(Unsafe.ReadUnaligned<Vector<float>>(spx + x), new Vector<float>(rowSponge));
                                if (vx != null) tau += new Vector<float>(3f) * VremanWide(vx, vy, vz, row + x, _nx, _nx * _ny, (float)_s.VremanConstant);
                                var pull = Vector.Max(Unsafe.ReadUnaligned<Vector<float>>(abx + x), new Vector<float>(rowPull));
                                CollideWide(a, b, bs, row + x, n, tau, pull, smag18, magic, minOdd, mode, wx, wy, wz, fv);
                            }
                    for (; x < end; x++)
                    {
                        int i = row + x;
                        for (int q = 0; q < 19; q++) f[q] = a[bs[q] + i];
                        float tauHere = tau0 + MathF.Max(_spX[x], rowSponge);
                        if (_vx != null) tauHere += 3 * VremanNu(x, y, z);
                        Collide(f, tauHere, MathF.Max(_abX[x], rowPull), smag18, magic, minOdd, mode, out var vxo, out var vyo, out var vzo);
                        for (int q = 0; q < 19; q++) b[q * n + i] = f[q];
                        if (_wx != null) { _wx[i] = vxo; _wy![i] = vyo; _wz![i] = vzo; }
                    }
                }
            }
        }
    }

    /// <summary><see cref="Collide"/> for <c>Vector&lt;float&gt;.Count</c> neighbouring plain cells at once.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void CollideWide(float* a, float* b, int* bs, int i, int n, Vector<float> vt0, Vector<float> pull, float smag18, float magic, float minOdd, int mode, float* wx, float* wy, float* wz, Vector<float>* fv)
    {
        for (int q = 0; q < 19; q++) fv[q] = Unsafe.ReadUnaligned<Vector<float>>(a + bs[q] + i);
        CollideWideCore(fv, b, i, n, vt0, pull, smag18, magic, minOdd, mode, wx, wy, wz);
    }

    /// <summary>
    /// The vector collision on 19 populations already gathered (fv[q], one vector of neighbouring cells each), written to
    /// b[q * n + i]. Shared by the box solver and the sparse one (<see cref="SparseLbmSolver"/>), so both relax alike.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void CollideWideCore(Vector<float>* fv, float* b, int i, int n, Vector<float> vt0, Vector<float> pull, float smag18, float magic, float minOdd, int mode, float* wx, float* wy, float* wz)
    {
        var f0 = fv[0]; var f1 = fv[1]; var f2 = fv[2]; var f3 = fv[3]; var f4 = fv[4]; var f5 = fv[5]; var f6 = fv[6];
        var f7 = fv[7]; var f8 = fv[8]; var f9 = fv[9]; var f10 = fv[10]; var f11 = fv[11]; var f12 = fv[12];
        var f13 = fv[13]; var f14 = fv[14]; var f15 = fv[15]; var f16 = fv[16]; var f17 = fv[17]; var f18 = fv[18];
        var r = f0 + f1 + f2 + f3 + f4 + f5 + f6 + f7 + f8 + f9 + f10 + f11 + f12 + f13 + f14 + f15 + f16 + f17 + f18;
        var ux = f1 - f2 + f7 - f8 + f9 - f10 + f11 - f12 + f13 - f14;
        var uy = f3 - f4 + f7 - f8 - f9 + f10 + f15 - f16 + f17 - f18;
        var uz = f5 - f6 + f11 - f12 - f13 + f14 + f15 - f16 - f17 + f18;
        if (wx != null) { Unsafe.WriteUnaligned(wx + i, ux); Unsafe.WriteUnaligned(wy + i, uy); Unsafe.WriteUnaligned(wz + i, uz); }
        var tau = vt0;
        var half = new Vector<float>(0.5f);
        var one = Vector<float>.One;
        var u15 = new Vector<float>(1.5f) * (ux * ux + uy * uy + uz * uz);
        Vector<float> nxx = default, nyy = default, nzz = default, nxy = default, nxz = default, nyz = default;
        if (smag18 > 0 || mode == 2)
        {
            var pxx = f1 + f2 + f7 + f8 + f9 + f10 + f11 + f12 + f13 + f14;
            var pyy = f3 + f4 + f7 + f8 + f9 + f10 + f15 + f16 + f17 + f18;
            var pzz = f5 + f6 + f11 + f12 + f13 + f14 + f15 + f16 + f17 + f18;
            var pxy = f7 + f8 - f9 - f10; var pxz = f11 + f12 - f13 - f14; var pyz = f15 + f16 - f17 - f18;
            var r3 = r * (1f / 3f);
            nxx = pxx - r3 - ux * ux; nyy = pyy - r3 - uy * uy; nzz = pzz - r3 - uz * uz;
            nxy = pxy - ux * uy; nxz = pxz - ux * uz; nyz = pyz - uy * uz;
            if (smag18 > 0)
            {
                var qq = nxx * nxx + nyy * nyy + nzz * nzz + new Vector<float>(2f) * (nxy * nxy + nxz * nxz + nyz * nyz);
                tau = half * (vt0 + Vector.SquareRoot(vt0 * vt0 + new Vector<float>(smag18) * Vector.SquareRoot(qq + qq)));
            }
        }
        var wp = one / tau;
        var wa = new Vector<float>(1f / 18f); var wd = new Vector<float>(1f / 36f);
        // The absorbing layers draw the density back toward 1: a share `pull` of the density above it is taken
        // away, from each direction by its weight (the speed is left as it is).
        var drain = pull * r;
        if (mode == 2)
        {
            // Rebuilt: balance plus the shear part only, the shear part relaxed.
            var k = (one - wp) * new Vector<float>(4.5f);
            var tr3 = (nxx + nyy + nzz) * (1f / 3f);
            var rr = r - drain;
            Unsafe.WriteUnaligned(b + i, ((rr - u15) - k * tr3) * (1f / 3f));
            RegWide(b + 1 * n + i, b + 2 * n + i, wa, ux, rr, u15, k * (nxx - tr3));
            RegWide(b + 3 * n + i, b + 4 * n + i, wa, uy, rr, u15, k * (nyy - tr3));
            RegWide(b + 5 * n + i, b + 6 * n + i, wa, uz, rr, u15, k * (nzz - tr3));
            var two = new Vector<float>(2f);
            RegWide(b + 7 * n + i, b + 8 * n + i, wd, ux + uy, rr, u15, k * (nxx + nyy + two * nxy - tr3));
            RegWide(b + 9 * n + i, b + 10 * n + i, wd, ux - uy, rr, u15, k * (nxx + nyy - two * nxy - tr3));
            RegWide(b + 11 * n + i, b + 12 * n + i, wd, ux + uz, rr, u15, k * (nxx + nzz + two * nxz - tr3));
            RegWide(b + 13 * n + i, b + 14 * n + i, wd, ux - uz, rr, u15, k * (nxx + nzz - two * nxz - tr3));
            RegWide(b + 15 * n + i, b + 16 * n + i, wd, uy + uz, rr, u15, k * (nyy + nzz + two * nyz - tr3));
            RegWide(b + 17 * n + i, b + 18 * n + i, wd, uy - uz, rr, u15, k * (nyy + nzz - two * nyz - tr3));
            return;
        }
        var wm = mode == 1 ? wp : Vector.Max(new Vector<float>(minOdd), one / (new Vector<float>(magic) / (tau - half) + half));
        Unsafe.WriteUnaligned(b + i, f0 - wp * (f0 - (r - u15) * (1f / 3f)) - drain * (1f / 3f));
        PairWide(b + 1 * n + i, b + 2 * n + i, f1, f2, wa, ux, r, u15, wp, wm, drain);
        PairWide(b + 3 * n + i, b + 4 * n + i, f3, f4, wa, uy, r, u15, wp, wm, drain);
        PairWide(b + 5 * n + i, b + 6 * n + i, f5, f6, wa, uz, r, u15, wp, wm, drain);
        PairWide(b + 7 * n + i, b + 8 * n + i, f7, f8, wd, ux + uy, r, u15, wp, wm, drain);
        PairWide(b + 9 * n + i, b + 10 * n + i, f9, f10, wd, ux - uy, r, u15, wp, wm, drain);
        PairWide(b + 11 * n + i, b + 12 * n + i, f11, f12, wd, ux + uz, r, u15, wp, wm, drain);
        PairWide(b + 13 * n + i, b + 14 * n + i, f13, f14, wd, ux - uz, r, u15, wp, wm, drain);
        PairWide(b + 15 * n + i, b + 16 * n + i, f15, f16, wd, uy + uz, r, u15, wp, wm, drain);
        PairWide(b + 17 * n + i, b + 18 * n + i, f17, f18, wd, uy - uz, r, u15, wp, wm, drain);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void RegWide(float* to, float* toBack, Vector<float> w, Vector<float> cu, Vector<float> r, Vector<float> u15, Vector<float> shear)
    {
        var even = w * (r + new Vector<float>(4.5f) * cu * cu - u15 + shear);
        var odd = w * new Vector<float>(3f) * cu;
        Unsafe.WriteUnaligned(to, even + odd);
        Unsafe.WriteUnaligned(toBack, even - odd);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void PairWide(float* to, float* toBack, Vector<float> fq, Vector<float> fb, Vector<float> w, Vector<float> cu,
        Vector<float> r, Vector<float> u15, Vector<float> wp, Vector<float> wm, Vector<float> drain)
    {
        var eqp = w * (r + new Vector<float>(4.5f) * cu * cu - u15);
        var eqm = w * new Vector<float>(3f) * cu;
        var half = new Vector<float>(0.5f);
        var dp = wp * (half * (fq + fb) - eqp);
        var dm = wm * (half * (fq - fb) - eqm);
        var taken = w * drain;
        Unsafe.WriteUnaligned(to, fq - dp - dm - taken);
        Unsafe.WriteUnaligned(toBack, fb - dp + dm - taken);
    }

    private void CarefulCell(int s, float tau0, float smag18, float magic, float minOdd, int mode, ref double fx, ref double fy, ref double fz)
    {
        float* f = stackalloc float[19];
        int i = _slow[s];
        int x = i % _nx, y = i / _nx % _ny, z = i / (_nx * _ny);
        int n = _n;
        var cx = D3Q19.Cx; var cy = D3Q19.Cy; var cz = D3Q19.Cz; var w = D3Q19.W;
        bool ownKnown = false;
        float oRho = 1, oUx = 0, oUy = 0, oUz = 0;
        fixed (float* a = _a, b = _b)
        {
            f[0] = a[i];
            for (int q = 1; q < 19; q++)
            {
                int qb = (q & 1) == 1 ? q + 1 : q - 1;
                int sx = x - cx[q], sy = y - cy[q], sz = z - cz[q];
                // Sides crossed on the way to where this population comes from (after periodic wrapping).
                int crossX = -1, crossY = -1, crossZ = -1;
                if (sx < 0 || sx >= _nx) { if (_periodic[0]) sx = (sx + _nx) % _nx; else crossX = sx < 0 ? 0 : 1; }
                if (sy < 0 || sy >= _ny) { if (_periodic[1]) sy = (sy + _ny) % _ny; else crossY = sy < 0 ? 2 : 3; }
                if (sz < 0 || sz >= _nz) { if (_periodic[2]) sz = (sz + _nz) % _nz; else crossZ = sz < 0 ? 4 : 5; }
                float own = a[qb * n + i];
                if (crossX < 0 && crossY < 0 && crossZ < 0)
                {
                    int j = sx + _nx * (sy + _ny * sz);
                    if (_kind[j] != 2) { f[q] = a[q * n + j]; continue; }
                    // From a solid: bounced back off the wall between, at the place it really crosses if known.
                    float val = own;
                    float h = _hit[s * 19 + q];
                    if (_s.InterpolatedWalls && !float.IsNaN(h))
                    {
                        if (h < 0.5f)
                        {
                            int ux2 = x + cx[q], uy2 = y + cy[q], uz2 = z + cz[q];
                            if (ux2 >= 0 && uy2 >= 0 && uz2 >= 0 && ux2 < _nx && uy2 < _ny && uz2 < _nz)
                            {
                                int j2 = ux2 + _nx * (uy2 + _ny * uz2);
                                if (_kind[j2] != 2) val = 2 * h * own + (1 - 2 * h) * a[qb * n + j2];
                            }
                        }
                        else val = own / (2 * h) + (2 * h - 1) / (2 * h) * a[q * n + i];
                    }
                    f[q] = val;
                    // What the wall took: the population arriving at it and the one leaving it.
                    float m = own + val;
                    fx -= cx[q] * m; fy -= cy[q] * m; fz -= cz[q] * m;
                    continue;
                }
                // From outside the grid: what that side does at this cell's place on it.
                FaceKind kx = crossX >= 0 ? _grid.Faces[crossX][_grid.FaceIndex(crossX, x, y, z)] : FaceKind.Periodic;
                FaceKind ky = crossY >= 0 ? _grid.Faces[crossY][_grid.FaceIndex(crossY, x, y, z)] : FaceKind.Periodic;
                FaceKind kz = crossZ >= 0 ? _grid.Faces[crossZ][_grid.FaceIndex(crossZ, x, y, z)] : FaceKind.Periodic;
                if (kx == FaceKind.Inlet || ky == FaceKind.Inlet || kz == FaceKind.Inlet)
                {
                    float scale = (float)InletScale;
                    float cu = (float)(cx[q] * _s.InletX + cy[q] * _s.InletY + cz[q] * _s.InletZ) * scale;
                    f[q] = own + 6 * w[q] * cu;
                }
                else if (kx == FaceKind.Outlet || ky == FaceKind.Outlet || kz == FaceKind.Outlet)
                {
                    if (!ownKnown) { Moments(a, i, out oRho, out oUx, out oUy, out oUz); ownKnown = true; }
                    float rw = (float)_s.OutletDensity;
                    float cu = cx[q] * oUx + cy[q] * oUy + cz[q] * oUz;
                    float usq = oUx * oUx + oUy * oUy + oUz * oUz;
                    f[q] = -own + 2 * w[q] * (rw - 1) + 2 * w[q] * (4.5f * cu * cu - 1.5f * usq);
                }
                else if (kx == FaceKind.Wall || ky == FaceKind.Wall || kz == FaceKind.Wall)
                {
                    f[q] = own;
                }
                else
                {
                    // Slip: the mirror image across the side(s) crossed. It left this row heading for the side, so it
                    // comes from this cell's own position across that axis and from the neighbour along the others.
                    int rx = crossX >= 0 ? -cx[q] : cx[q], ry = crossY >= 0 ? -cy[q] : cy[q], rz = crossZ >= 0 ? -cz[q] : cz[q];
                    int mx = crossX >= 0 ? x : sx, my = crossY >= 0 ? y : sy, mz = crossZ >= 0 ? z : sz;
                    int r = D3Q19.Find(rx, ry, rz);
                    int jm = mx + _nx * (my + _ny * mz);
                    if (r >= 0 && mx >= 0 && my >= 0 && mz >= 0 && mx < _nx && my < _ny && mz < _nz && _kind[jm] != 2)
                        f[q] = a[r * n + jm];
                    else f[q] = own;
                }
            }
            float tau = tau0 + MathF.Max(_spX[x], MathF.Max(_spY[y], _spZ[z]));
            if (_vx != null) tau += 3 * VremanNu(x, y, z);
            Collide(f, tau, MathF.Max(_abX[x], MathF.Max(_abY[y], _abZ[z])), smag18, magic, minOdd, mode, out var vxo, out var vyo, out var vzo);
            if (_wx != null) { _wx[i] = vxo; _wy![i] = vyo; _wz![i] = vzo; }
            for (int q = 0; q < 19; q++) b[q * n + i] = f[q];
        }
    }

    /// <summary>Density and speed of a cell from the populations (lattice units).</summary>
    private void Moments(float* a, int i, out float rho, out float ux, out float uy, out float uz)
    {
        int n = _n;
        float r = 0, jx = 0, jy = 0, jz = 0;
        for (int q = 0; q < 19; q++)
        {
            float v = a[q * n + i];
            r += v; jx += D3Q19.Cx[q] * v; jy += D3Q19.Cy[q] * v; jz += D3Q19.Cz[q] * v;
        }
        rho = 1 + r;
        ux = jx; uy = jy; uz = jz;
    }

    /// <summary>
    /// Relaxes one cell's populations (given as f - w) toward balance. TRT: each opposite pair is split into its even
    /// part (relaxed at 1/tau) and odd part (relaxed at the rate the magic number ties to it). Regularized: the
    /// populations are rebuilt from density, speed and shear and only the shear relaxed. Either way the eddy viscosity
    /// (Smagorinsky) raises tau where the flow shears faster than the grid can show, and a sponge raises it more.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void Collide(float* f, float tau0, float pull, float smag18, float magic, float minOdd, int mode, out float vxo, out float vyo, out float vzo)
    {
        float f0 = f[0], f1 = f[1], f2 = f[2], f3 = f[3], f4 = f[4], f5 = f[5], f6 = f[6], f7 = f[7], f8 = f[8], f9 = f[9];
        float f10 = f[10], f11 = f[11], f12 = f[12], f13 = f[13], f14 = f[14], f15 = f[15], f16 = f[16], f17 = f[17], f18 = f[18];
        float r = f0 + f1 + f2 + f3 + f4 + f5 + f6 + f7 + f8 + f9 + f10 + f11 + f12 + f13 + f14 + f15 + f16 + f17 + f18;
        // Incompressible form (He and Luo): the speed is the momentum itself, the density only carries the pressure.
        float ux = f1 - f2 + f7 - f8 + f9 - f10 + f11 - f12 + f13 - f14;
        float uy = f3 - f4 + f7 - f8 - f9 + f10 + f15 - f16 + f17 - f18;
        float uz = f5 - f6 + f11 - f12 - f13 + f14 + f15 - f16 - f17 + f18;
        vxo = ux; vyo = uy; vzo = uz;
        float tau = tau0;
        float u15 = 1.5f * (ux * ux + uy * uy + uz * uz);
        float nxx = 0, nyy = 0, nzz = 0, nxy = 0, nxz = 0, nyz = 0;
        if (smag18 > 0 || mode == 2)
        {
            float pxx = f1 + f2 + f7 + f8 + f9 + f10 + f11 + f12 + f13 + f14;
            float pyy = f3 + f4 + f7 + f8 + f9 + f10 + f15 + f16 + f17 + f18;
            float pzz = f5 + f6 + f11 + f12 + f13 + f14 + f15 + f16 + f17 + f18;
            float pxy = f7 + f8 - f9 - f10, pxz = f11 + f12 - f13 - f14, pyz = f15 + f16 - f17 - f18;
            float r3 = r * (1f / 3f);
            // The shear the populations carry beyond balance (the non-equilibrium momentum flux).
            nxx = pxx - r3 - ux * ux; nyy = pyy - r3 - uy * uy; nzz = pzz - r3 - uz * uz;
            nxy = pxy - ux * uy; nxz = pxz - ux * uz; nyz = pyz - uy * uz;
            if (smag18 > 0)
            {
                float qq = nxx * nxx + nyy * nyy + nzz * nzz + 2 * (nxy * nxy + nxz * nxz + nyz * nyz);
                tau = 0.5f * (tau0 + MathF.Sqrt(tau0 * tau0 + smag18 * MathF.Sqrt(2 * qq)));
            }
        }
        float wp = 1 / tau;
        const float wa = 1f / 18f, wd = 1f / 36f;
        float drain = pull * r;          // absorbing layers: see CollideWide
        if (mode == 2)
        {
            float k = (1 - wp) * 4.5f, tr3 = (nxx + nyy + nzz) * (1f / 3f);
            r -= drain;
            f[0] = ((r - u15) - k * tr3) * (1f / 3f);
            Reg(f, 1, wa, ux, r, u15, k * (nxx - tr3));
            Reg(f, 3, wa, uy, r, u15, k * (nyy - tr3));
            Reg(f, 5, wa, uz, r, u15, k * (nzz - tr3));
            Reg(f, 7, wd, ux + uy, r, u15, k * (nxx + nyy + 2 * nxy - tr3));
            Reg(f, 9, wd, ux - uy, r, u15, k * (nxx + nyy - 2 * nxy - tr3));
            Reg(f, 11, wd, ux + uz, r, u15, k * (nxx + nzz + 2 * nxz - tr3));
            Reg(f, 13, wd, ux - uz, r, u15, k * (nxx + nzz - 2 * nxz - tr3));
            Reg(f, 15, wd, uy + uz, r, u15, k * (nyy + nzz + 2 * nyz - tr3));
            Reg(f, 17, wd, uy - uz, r, u15, k * (nyy + nzz - 2 * nyz - tr3));
            return;
        }
        float wm = mode == 1 ? wp : MathF.Max(minOdd, 1 / (magic / (tau - 0.5f) + 0.5f));
        f[0] = f0 - wp * (f0 - (1f / 3f) * (r - u15)) - drain * (1f / 3f);
        Pair(f, 1, f1, f2, wa, ux, r, u15, wp, wm, drain);
        Pair(f, 3, f3, f4, wa, uy, r, u15, wp, wm, drain);
        Pair(f, 5, f5, f6, wa, uz, r, u15, wp, wm, drain);
        Pair(f, 7, f7, f8, wd, ux + uy, r, u15, wp, wm, drain);
        Pair(f, 9, f9, f10, wd, ux - uy, r, u15, wp, wm, drain);
        Pair(f, 11, f11, f12, wd, ux + uz, r, u15, wp, wm, drain);
        Pair(f, 13, f13, f14, wd, ux - uz, r, u15, wp, wm, drain);
        Pair(f, 15, f15, f16, wd, uy + uz, r, u15, wp, wm, drain);
        Pair(f, 17, f17, f18, wd, uy - uz, r, u15, wp, wm, drain);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Reg(float* f, int q, float w, float cu, float r, float u15, float shear)
    {
        float even = w * (r + 4.5f * cu * cu - u15 + shear), odd = w * 3 * cu;
        f[q] = even + odd; f[q + 1] = even - odd;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Pair(float* f, int q, float fq, float fb, float w, float cu, float r, float u15, float wp, float wm, float drain)
    {
        float eqp = w * (r + 4.5f * cu * cu - u15);
        float eqm = w * 3 * cu;
        float dp = wp * (0.5f * (fq + fb) - eqp);
        float dm = wm * (0.5f * (fq - fb) - eqm);
        f[q] = fq - dp - dm - w * drain;
        f[q + 1] = fb - dp + dm - w * drain;
    }

    // ------------------------------------------------------------------ reading the fluid

    /// <summary>Density and speed of one cell (lattice units); a solid cell reads as at rest.</summary>
    public (double Rho, double Ux, double Uy, double Uz) At(int x, int y, int z)
    {
        int i = _grid.Index(x, y, z);
        if (_kind[i] == 2) return (1, 0, 0, 0);
        fixed (float* a = _a) { Moments(a, i, out var r, out var ux, out var uy, out var uz); return (r, ux, uy, uz); }
    }

    /// <summary>Density and speed of every cell (lattice units; solids at rest), for a picture or a saved result.</summary>
    public void Fields(float[] rho, float[] ux, float[] uy, float[] uz)
    {
        Parallel.For(0, _nz, z =>
        {
            fixed (float* a = _a)
            {
                for (int y = 0; y < _ny; y++)
                    for (int x = 0; x < _nx; x++)
                    {
                        int i = x + _nx * (y + _ny * z);
                        if (_kind[i] == 2) { rho[i] = 1; ux[i] = uy[i] = uz[i] = 0; continue; }
                        Moments(a, i, out rho[i], out ux[i], out uy[i], out uz[i]);
                    }
            }
        });
    }

    public void FluidFields(float[] rho, float[] ux, float[] uy, float[] uz)
    {
        var box = Cells.BoxIndices();
        Parallel.For(0, (box.Length + 4095) / 4096, k =>
        {
            fixed (float* a = _a)
                for (int id = k * 4096, e = Math.Min(box.Length, id + 4096); id < e; id++)
                    Moments(a, box[id], out rho[id], out ux[id], out uy[id], out uz[id]);
        });
    }

    public void AddFluidFields(float[] drho, float[] ux, float[] uy, float[] uz)
    {
        var box = Cells.BoxIndices();
        Parallel.For(0, (box.Length + 4095) / 4096, k =>
        {
            fixed (float* a = _a)
                for (int id = k * 4096, e = Math.Min(box.Length, id + 4096); id < e; id++)
                {
                    Moments(a, box[id], out var r, out var x, out var y, out var z);
                    drho[id] += r - 1; ux[id] += x; uy[id] += y; uz[id] += z;
                }
        });
    }

    /// <summary>
    /// Fluid crossing the plane of cells at the given coordinate of an axis, per step (lattice units: the sum of the
    /// momentum along the axis over the fluid cells of that layer), and the number of fluid cells in it.
    /// </summary>
    public (double Flux, int Cells) LayerFlux(int axis, int c)
    {
        double sum = 0; int cells = 0;
        int la = axis == 0 ? _ny : _nx, lb = axis == 2 ? _ny : _nz;
        fixed (float* a = _a)
        {
            for (int v = 0; v < lb; v++)
                for (int u = 0; u < la; u++)
                {
                    int x = axis == 0 ? c : u, y = axis == 1 ? c : axis == 0 ? u : v, z = axis == 2 ? c : v;
                    int i = _grid.Index(x, y, z);
                    if (_kind[i] == 2) continue;
                    Moments(a, i, out var r, out var ux, out var uy, out var uz);
                    sum += axis == 0 ? ux : axis == 1 ? uy : uz;
                    cells++;
                }
        }
        return (sum, cells);
    }

    /// <summary>Mean density over the fluid cells of a layer (lattice units), NaN when the layer has none.</summary>
    public double LayerDensity(int axis, int c)
    {
        double sum = 0; int cells = 0;
        int la = axis == 0 ? _ny : _nx, lb = axis == 2 ? _ny : _nz;
        fixed (float* a = _a)
        {
            for (int v = 0; v < lb; v++)
                for (int u = 0; u < la; u++)
                {
                    int x = axis == 0 ? c : u, y = axis == 1 ? c : axis == 0 ? u : v, z = axis == 2 ? c : v;
                    int i = _grid.Index(x, y, z);
                    if (_kind[i] == 2) continue;
                    Moments(a, i, out var r, out _, out _, out _);
                    sum += r; cells++;
                }
        }
        return cells == 0 ? double.NaN : sum / cells;
    }

    /// <summary>Mean density over a set of cells (lattice units).</summary>
    public double MeanDensity(IReadOnlyList<int> cells)
    {
        double sum = 0;
        fixed (float* a = _a)
            foreach (var i in cells) { Moments(a, i, out var r, out _, out _, out _); sum += r; }
        return cells.Count == 0 ? double.NaN : sum / cells.Count;
    }

    /// <summary>Sum of one speed component over a set of cells (lattice units).</summary>
    public double SumVelocity(IReadOnlyList<int> cells, int axis)
    {
        double sum = 0;
        fixed (float* a = _a)
            foreach (var i in cells)
            {
                if (_kind[i] == 2) continue;
                Moments(a, i, out _, out var ux, out var uy, out var uz);
                sum += axis == 0 ? ux : axis == 1 ? uy : uz;
            }
        return sum;
    }

    /// <summary>
    /// How much the modelled (eddy) viscosity adds next to the walls, as a share of the fluid's own viscosity: the
    /// mean over the fluid cells beside a solid. In smooth (laminar) flow it adds about this share to the wall
    /// friction, so it says how far the grid is from following the flow there. 0 without the model.
    /// </summary>
    public double WallEddyShare()
    {
        double tau0 = _s.Tau0, smag18 = 18 * _s.Smagorinsky * _s.Smagorinsky;
        if (smag18 <= 0 && _vx == null) return 0;
        double sum = 0; int count = 0;
        fixed (float* a = _a)
        {
            for (int s = 0; s < _slow.Length; s++)
            {
                int i = _slow[s];
                var (x, y, z) = _grid.Cell(i);
                bool wall = false;
                for (int q = 1; q < 19 && !wall; q++)
                {
                    int sx = x - D3Q19.Cx[q], sy = y - D3Q19.Cy[q], sz = z - D3Q19.Cz[q];
                    // A no-slip side of the grid is a wall too (a pipe's end round its opening, a test channel's plates).
                    if (sx < 0 || sx >= _nx) { if (!_periodic[0]) wall = _grid.Faces[sx < 0 ? 0 : 1][_grid.FaceIndex(sx < 0 ? 0 : 1, x, y, z)] == FaceKind.Wall; continue; }
                    if (sy < 0 || sy >= _ny) { if (!_periodic[1]) wall = _grid.Faces[sy < 0 ? 2 : 3][_grid.FaceIndex(sy < 0 ? 2 : 3, x, y, z)] == FaceKind.Wall; continue; }
                    if (sz < 0 || sz >= _nz) { if (!_periodic[2]) wall = _grid.Faces[sz < 0 ? 4 : 5][_grid.FaceIndex(sz < 0 ? 4 : 5, x, y, z)] == FaceKind.Wall; continue; }
                    wall = _kind[sx + _nx * (sy + _ny * sz)] == 2;
                }
                if (!wall) continue;
                if (_vx != null)
                {
                    double tauHere = tau0 + Math.Max(_spX[x], Math.Max(_spY[y], _spZ[z]));
                    sum += 3 * VremanNu(x, y, z) / (tauHere - 0.5);
                    count++;
                    continue;
                }
                // The shear carried beyond balance, from the populations as they left the last step (relaxing scales
                // it by 1 - 1/tau, so it is scaled back, tau being found by a few rounds).
                double r = 0, ux = 0, uy = 0, uz = 0, pxx = 0, pyy = 0, pzz = 0, pxy = 0, pxz = 0, pyz = 0;
                for (int q = 0; q < 19; q++)
                {
                    double v = a[q * _n + i];
                    int cx = D3Q19.Cx[q], cy = D3Q19.Cy[q], cz = D3Q19.Cz[q];
                    r += v; ux += cx * v; uy += cy * v; uz += cz * v;
                    pxx += cx * cx * v; pyy += cy * cy * v; pzz += cz * cz * v; pxy += cx * cy * v; pxz += cx * cz * v; pyz += cy * cz * v;
                }
                double nxx = pxx - r / 3 - ux * ux, nyy = pyy - r / 3 - uy * uy, nzz = pzz - r / 3 - uz * uz;
                double nxy = pxy - ux * uy, nxz = pxz - ux * uz, nyz = pyz - uy * uz;
                double qPost = Math.Sqrt(2 * (nxx * nxx + nyy * nyy + nzz * nzz + 2 * (nxy * nxy + nxz * nxz + nyz * nyz)));
                double tau = tau0 + Math.Max(_spX[x], Math.Max(_spY[y], _spZ[z]));
                double tauEff = tau;
                for (int k = 0; k < 6; k++)
                {
                    double qPre = qPost / Math.Max(0.05, Math.Abs(1 - 1 / tauEff));
                    tauEff = 0.5 * (tau + Math.Sqrt(tau * tau + smag18 * qPre));
                }
                sum += (tauEff - tau) / (tau - 0.5);
                count++;
            }
        }
        return count == 0 ? 0 : sum / count;
    }

    /// <summary>The fastest speed anywhere (lattice units); NaN if the run has broken down.</summary>
    public double MaxSpeed()
    {
        var best = new double[_nz];
        Parallel.For(0, _nz, z =>
        {
            double m = 0;
            fixed (float* a = _a)
                for (int y = 0; y < _ny; y++)
                    for (int x = 0; x < _nx; x++)
                    {
                        int i = x + _nx * (y + _ny * z);
                        if (_kind[i] == 2) continue;
                        Moments(a, i, out float rho, out float ux, out float uy, out float uz);
                        double v = ux * ux + uy * uy + uz * uz;
                        if (double.IsNaN(v) || float.IsNaN(rho)) { m = double.NaN; goto done; }
                        if (v > m) m = v;
                    }
            done:
            best[z] = m;
        });
        double all = 0;
        foreach (var m in best) { if (double.IsNaN(m)) return double.NaN; all = Math.Max(all, m); }
        return Math.Sqrt(all);
    }
}
