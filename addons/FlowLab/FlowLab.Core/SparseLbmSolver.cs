using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace TarazedCad.Flow;

/// <summary>
/// The lattice Boltzmann solver of <see cref="LbmSolver"/>, keeping only the fluid cells. Each fluid cell has a
/// number (the box's order, <see cref="CellIndex"/>) and a list of the numbers of the 18 cells its populations come
/// from. A pipe inside a block is mostly solid, so the same memory buys far finer cells across the bore.
///
/// Why a list of neighbours (and not blocks of 8 x 8 x 8 cells kept where fluid is): it stores no solid cell at all,
/// whatever shape the passage takes; and on a graphics card (stage 3) each cell becomes one thread that reads its 18
/// neighbours' numbers and then their populations — cells numbered in the box's order sit near their neighbours in
/// memory, so the reads stay close together. Blocks would waste the solid part of every block on a pipe's wall
/// (about half of each block at 20–40 cells across) and need copies of each block's edge every step.
///
/// The relaxing itself is <see cref="LbmSolver"/>'s, word for word (shared code), and the cells next to a wall or a
/// side of the box follow the same rules, worked out once when the solver is made: both solvers give the same
/// populations step for step.
/// </summary>
public sealed unsafe class SparseLbmSolver : IFlowSolver
{
    private readonly FlowGrid _grid;
    private readonly SolverSettings _s;
    private readonly CellIndex _cells;
    private readonly int _m;                 // fluid cells
    private float[] _a, _b;                   // populations [q * m + id], as f - w
    private readonly int[] _src;             // [(q - 1) * m + id]: where population q of a plain cell comes from
    private readonly int[] _box;             // box index of each cell
    private readonly byte[] _careful;        // 1: next to a wall or a side (rules below), 0: plain
    private readonly int[] _slow;            // the careful cells
    // Per careful cell and direction (index s * 19 + q): what to do (see Rule), a cell number, a direction, a wall place.
    private readonly byte[] _ruleType;
    private readonly int[] _ruleIdx;
    private readonly byte[] _ruleDir;
    private readonly float[] _hit;
    private readonly int[] _vremanNbr;        // careful cells: the 6 face neighbours (Vreman), -1 solid, -2 outside
    private readonly float[]? _tauAdd, _pull; // sponges and absorbing layers per cell (null: none)
    private float[]? _vx, _vy, _vz, _wx, _wy, _wz;
    private readonly int[] _blocks;           // work split: first cell of each block of cells, and the end

    private const byte RuleFluid = 0, RuleWall = 1, RuleInlet = 2, RuleOutlet = 3, RuleOwn = 4, RuleSlip = 5;

    public SparseLbmSolver(FlowGrid grid, SolverSettings settings)
    {
        _grid = grid; _s = settings;
        if (settings.Tau0 <= 0.5) throw new ArgumentException("The relaxation time must be above 0.5.");
        _cells = CellIndex.FromMask(grid.Solid, grid.Nx, grid.Ny, grid.Nz);
        _m = _cells.Count;
        if (_m == 0) throw new ArgumentException("There is no fluid cell.");
        if ((long)_m * 19 > int.MaxValue) throw new ArgumentException("The grid is too big.");
        _box = _cells.BoxIndices();
        _a = new float[19 * _m];
        _b = new float[19 * _m];
        _src = new int[18 * _m];
        _careful = new byte[_m];
        int nx = grid.Nx, ny = grid.Ny, nz = grid.Nz;
        bool[] periodic = new bool[3];
        for (int ax = 0; ax < 3; ax++) periodic[ax] = grid.Faces[2 * ax].Length > 0 && grid.Faces[2 * ax][0] == FaceKind.Periodic;

        // Which cells are plain (as LbmSolver decides it: not on a side of the box, all 18 neighbours fluid) and,
        // for those, where each population comes from.
        var slow = new List<int>();
        Parallel.For(0, _m, id =>
        {
            int i = _box[id];
            int x = i % nx, y = i / nx % ny, z = i / (nx * ny);
            bool careful = x == 0 || y == 0 || z == 0 || x == nx - 1 || y == ny - 1 || z == nz - 1;
            for (int q = 1; q < 19; q++)
            {
                int j = careful ? -1 : _cells.Find(x - D3Q19.Cx[q], y - D3Q19.Cy[q], z - D3Q19.Cz[q]);
                if (j < 0) careful = true;
                _src[(q - 1) * _m + id] = j;
            }
            _careful[id] = careful ? (byte)1 : (byte)0;
        });
        for (int id = 0; id < _m; id++) if (_careful[id] != 0) slow.Add(id);
        _slow = slow.ToArray();

        // The careful cells' rules, link by link: the same choices LbmSolver makes every step, made once.
        int sc = _slow.Length;
        _ruleType = new byte[sc * 19]; _ruleIdx = new int[sc * 19]; _ruleDir = new byte[sc * 19];
        _hit = new float[sc * 19];
        Array.Fill(_hit, float.NaN);
        _vremanNbr = new int[sc * 6];
        Parallel.For(0, sc, s =>
        {
            int id = _slow[s], i = _box[id];
            int x = i % nx, y = i / nx % ny, z = i / (nx * ny);
            for (int q = 1; q < 19; q++)
            {
                int k = s * 19 + q;
                int cx = D3Q19.Cx[q], cy = D3Q19.Cy[q], cz = D3Q19.Cz[q];
                int sx = x - cx, sy = y - cy, sz = z - cz;
                int crossX = -1, crossY = -1, crossZ = -1;
                if (sx < 0 || sx >= nx) { if (periodic[0]) sx = (sx + nx) % nx; else crossX = sx < 0 ? 0 : 1; }
                if (sy < 0 || sy >= ny) { if (periodic[1]) sy = (sy + ny) % ny; else crossY = sy < 0 ? 2 : 3; }
                if (sz < 0 || sz >= nz) { if (periodic[2]) sz = (sz + nz) % nz; else crossZ = sz < 0 ? 4 : 5; }
                if (crossX < 0 && crossY < 0 && crossZ < 0)
                {
                    int j = _cells.Find(sx, sy, sz);
                    if (j >= 0) { _ruleType[k] = RuleFluid; _ruleIdx[k] = j; continue; }
                    // A solid neighbour: bounce back off the wall between (at the place the surface crosses if known).
                    _ruleType[k] = RuleWall;
                    _ruleIdx[k] = _cells.Find(x + cx, y + cy, z + cz);
                    if (grid.WallHit.TryGetValue((long)i * 19 + q, out var h)) _hit[k] = h;
                    continue;
                }
                FaceKind kx = crossX >= 0 ? grid.Faces[crossX][grid.FaceIndex(crossX, x, y, z)] : FaceKind.Periodic;
                FaceKind ky = crossY >= 0 ? grid.Faces[crossY][grid.FaceIndex(crossY, x, y, z)] : FaceKind.Periodic;
                FaceKind kz = crossZ >= 0 ? grid.Faces[crossZ][grid.FaceIndex(crossZ, x, y, z)] : FaceKind.Periodic;
                if (kx == FaceKind.Inlet || ky == FaceKind.Inlet || kz == FaceKind.Inlet) _ruleType[k] = RuleInlet;
                else if (kx == FaceKind.Outlet || ky == FaceKind.Outlet || kz == FaceKind.Outlet) _ruleType[k] = RuleOutlet;
                else if (kx == FaceKind.Wall || ky == FaceKind.Wall || kz == FaceKind.Wall) _ruleType[k] = RuleOwn;
                else
                {
                    int rx = crossX >= 0 ? -cx : cx, ry = crossY >= 0 ? -cy : cy, rz = crossZ >= 0 ? -cz : cz;
                    int mx = crossX >= 0 ? x : sx, my = crossY >= 0 ? y : sy, mz = crossZ >= 0 ? z : sz;
                    int r = D3Q19.Find(rx, ry, rz);
                    int jm = r >= 0 ? _cells.Find(mx, my, mz) : -1;
                    if (jm >= 0) { _ruleType[k] = RuleSlip; _ruleIdx[k] = jm; _ruleDir[k] = (byte)r; }
                    else _ruleType[k] = RuleOwn;
                }
            }
            // Face neighbours for Vreman's gradients: a solid one counts as still, one outside the box as this cell.
            for (int d = 0; d < 3; d++)
            {
                int dx = d == 0 ? 1 : 0, dy = d == 1 ? 1 : 0, dz = d == 2 ? 1 : 0;
                _vremanNbr[s * 6 + 2 * d] = Neighbour(x + dx, y + dy, z + dz);
                _vremanNbr[s * 6 + 2 * d + 1] = Neighbour(x - dx, y - dy, z - dz);
            }
        });

        // Sponges and absorbing layers, per cell (only when the setup has any).
        bool any = false;
        foreach (var arr in new[] { settings.SpongeX, settings.SpongeY, settings.SpongeZ, settings.AbsorbX, settings.AbsorbY, settings.AbsorbZ })
            if (arr != null && arr.Any(v => v != 0)) any = true;
        if (any)
        {
            float[] Axis(float[]? a, int len) => a != null && a.Length == len ? a : new float[len];
            var spx = Axis(settings.SpongeX, nx); var spy = Axis(settings.SpongeY, ny); var spz = Axis(settings.SpongeZ, nz);
            var abx = Axis(settings.AbsorbX, nx); var aby = Axis(settings.AbsorbY, ny); var abz = Axis(settings.AbsorbZ, nz);
            _tauAdd = new float[_m]; _pull = new float[_m];
            for (int id = 0; id < _m; id++)
            {
                int i = _box[id];
                int x = i % nx, y = i / nx % ny, z = i / (nx * ny);
                _tauAdd[id] = MathF.Max(spx[x], MathF.Max(spy[y], spz[z]));
                _pull[id] = MathF.Max(abx[x], MathF.Max(aby[y], abz[z]));
            }
        }
        if (settings.Eddy == EddyModel.Vreman)
        { _vx = new float[_m]; _vy = new float[_m]; _vz = new float[_m]; _wx = new float[_m]; _wy = new float[_m]; _wz = new float[_m]; }

        // Work blocks of about 4096 cells, ending on a multiple of 8 so vector groups never straddle two blocks.
        var blocks = new List<int> { 0 };
        for (int b = 4096; b < _m; b += 4096) blocks.Add(b);
        blocks.Add(_m);
        _blocks = blocks.ToArray();
        Initialise(0, 0, 0);

        int Neighbour(int px, int py, int pz)
        {
            if (px < 0 || py < 0 || pz < 0 || px >= nx || py >= ny || pz >= nz) return -2;
            int j = _cells.Find(px, py, pz);
            return j >= 0 ? j : -1;
        }
    }

    /// <summary>Test hook: false makes every plain cell go one at a time (the gathered vector path must agree).</summary>
    internal static bool AllowVectors { get; set; } = true;

    public FlowGrid Grid => _grid;
    public SolverSettings Settings => _s;
    public GridLayout Layout => GridLayout.Sparse;
    public CellIndex Cells => _cells;
    public long Steps { get; private set; }
    public int FluidCells => _m;
    public int CarefulCells => _slow.Length;
    public double InletScale { get; set; } = 1.0;
    public (double X, double Y, double Z) Force { get; private set; }

    public void Initialise(double ux, double uy, double uz)
    {
        float usq = (float)(1.5 * (ux * ux + uy * uy + uz * uz));
        for (int q = 0; q < 19; q++)
        {
            float cu = (float)(D3Q19.Cx[q] * ux + D3Q19.Cy[q] * uy + D3Q19.Cz[q] * uz);
            float v = D3Q19.W[q] * (3 * cu + 4.5f * cu * cu - usq);
            Array.Fill(_a, v, q * _m, _m);
            Array.Fill(_b, v, q * _m, _m);
        }
        if (_vx != null)
        {
            Array.Fill(_vx, (float)ux); Array.Fill(_wx!, (float)ux);
            Array.Fill(_vy!, (float)uy); Array.Fill(_wy!, (float)uy);
            Array.Fill(_vz!, (float)uz); Array.Fill(_wz!, (float)uz);
        }
        Steps = 0;
    }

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
        Parallel.For(0, _blocks.Length - 1, k => PlainBlock(_blocks[k], _blocks[k + 1], tau0, smag18, magic, minOdd, mode));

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

    private void PlainBlock(int from, int to, float tau0, float smag18, float magic, float minOdd, int mode)
    {
        float* f = stackalloc float[19];
        Vector<float>* fv = stackalloc Vector<float>[19];
        int m = _m;
        bool wide = AllowVectors && Avx2.IsSupported && Vector<float>.Count == 8;
        float vc = (float)_s.VremanConstant;
        fixed (float* a = _a, b = _b, tauAdd = _tauAdd, pull = _pull, vx = _vx, vy = _vy, vz = _vz, wx = _wx, wy = _wy, wz = _wz)
        fixed (int* src = _src)
        fixed (byte* careful = _careful)
        {
            int id = from;
            while (id < to)
            {
                if (careful[id] != 0) { id++; continue; }
                int end = id + 1;
                while (end < to && careful[end] == 0) end++;
                // A run of plain cells numbered one after another: eight at a time, each population gathered from
                // the eight cells it comes from (one vector), the results written side by side.
                if (wide)
                    for (; id + 8 <= end; id += 8)
                    {
                        fv[0] = Unsafe.ReadUnaligned<Vector<float>>(a + id);
                        for (int q = 1; q < 19; q++)
                        {
                            var idx = Vector256.Load(src + (q - 1) * m + id);
                            fv[q] = Avx2.GatherVector256(a + q * m, idx, 4).AsVector();
                        }
                        var tau = new Vector<float>(tau0);
                        if (tauAdd != null) tau += Unsafe.ReadUnaligned<Vector<float>>(tauAdd + id);
                        if (vx != null) tau += new Vector<float>(3f) * VremanGathered(vx, vy, vz, src, m, id, vc);
                        var pl = pull != null ? Unsafe.ReadUnaligned<Vector<float>>(pull + id) : Vector<float>.Zero;
                        LbmSolver.CollideWideCore(fv, b, id, m, tau, pl, smag18, magic, minOdd, mode, wx, wy, wz);
                    }
                for (; id < end; id++)
                {
                    f[0] = a[id];
                    for (int q = 1; q < 19; q++) f[q] = a[q * m + src[(q - 1) * m + id]];
                    float tauHere = tau0 + (tauAdd != null ? tauAdd[id] : 0);
                    if (vx != null) tauHere += 3 * VremanPlain(vx, vy, vz, src, m, id, vc);
                    LbmSolver.Collide(f, tauHere, pull != null ? pull[id] : 0, smag18, magic, minOdd, mode, out var vxo, out var vyo, out var vzo);
                    for (int q = 0; q < 19; q++) b[q * m + id] = f[q];
                    if (wx != null) { wx[id] = vxo; wy[id] = vyo; wz[id] = vzo; }
                }
            }
        }
    }

    // Face neighbours of a plain cell: x+1 is where direction 2 (-x) comes from, x-1 direction 1, and so on.
    private static float VremanPlain(float* vx, float* vy, float* vz, int* src, int m, int id, float c)
    {
        float* g = stackalloc float[9];
        for (int d = 0; d < 3; d++)
        {
            int p = src[(2 * d + 1) * m + id], n = src[2 * d * m + id];   // directions 2d+2 (from +) and 2d+1 (from -)
            g[d * 3] = 0.5f * (vx[p] - vx[n]); g[d * 3 + 1] = 0.5f * (vy[p] - vy[n]); g[d * 3 + 2] = 0.5f * (vz[p] - vz[n]);
        }
        return LbmSolver.Vreman(g, c);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector<float> VremanGathered(float* vx, float* vy, float* vz, int* src, int m, int id, float c)
    {
        var half = new Vector<float>(0.5f);
        Vector<float> D(float* v, int d)
        {
            var p = Avx2.GatherVector256(v, Vector256.Load(src + (2 * d + 1) * m + id), 4).AsVector();
            var n = Avx2.GatherVector256(v, Vector256.Load(src + 2 * d * m + id), 4).AsVector();
            return half * (p - n);
        }
        var g00 = D(vx, 0); var g01 = D(vy, 0); var g02 = D(vz, 0);
        var g10 = D(vx, 1); var g11 = D(vy, 1); var g12 = D(vz, 1);
        var g20 = D(vx, 2); var g21 = D(vy, 2); var g22 = D(vz, 2);
        var aa = g00 * g00 + g01 * g01 + g02 * g02 + g10 * g10 + g11 * g11 + g12 * g12 + g20 * g20 + g21 * g21 + g22 * g22;
        var b00 = g00 * g00 + g10 * g10 + g20 * g20; var b11 = g01 * g01 + g11 * g11 + g21 * g21; var b22 = g02 * g02 + g12 * g12 + g22 * g22;
        var b01 = g00 * g01 + g10 * g11 + g20 * g21; var b02 = g00 * g02 + g10 * g12 + g20 * g22; var b12 = g01 * g02 + g11 * g12 + g21 * g22;
        var bb = Vector.Max(Vector<float>.Zero, b00 * b11 - b01 * b01 + b00 * b22 - b02 * b02 + b11 * b22 - b12 * b12);
        var ok = Vector.GreaterThan(aa, new Vector<float>(1e-20f));
        var nu = new Vector<float>(c) * Vector.SquareRoot(bb / Vector.Max(aa, new Vector<float>(1e-20f)));
        return Vector.ConditionalSelect(ok, nu, Vector<float>.Zero);
    }

    private void CarefulCell(int s, float tau0, float smag18, float magic, float minOdd, int mode, ref double fx, ref double fy, ref double fz)
    {
        float* f = stackalloc float[19];
        int id = _slow[s];
        int m = _m;
        var cx = D3Q19.Cx; var cy = D3Q19.Cy; var cz = D3Q19.Cz; var w = D3Q19.W;
        bool ownKnown = false;
        float oUx = 0, oUy = 0, oUz = 0;
        bool interpolated = _s.InterpolatedWalls;
        fixed (float* a = _a, b = _b)
        {
            f[0] = a[id];
            for (int q = 1; q < 19; q++)
            {
                int k = s * 19 + q;
                int qb = (q & 1) == 1 ? q + 1 : q - 1;
                float own = a[qb * m + id];
                switch (_ruleType[k])
                {
                    case RuleFluid:
                        f[q] = a[q * m + _ruleIdx[k]];
                        break;
                    case RuleWall:
                    {
                        float val = own;
                        float h = _hit[k];
                        if (interpolated && !float.IsNaN(h))
                        {
                            if (h < 0.5f) { int j2 = _ruleIdx[k]; if (j2 >= 0) val = 2 * h * own + (1 - 2 * h) * a[qb * m + j2]; }
                            else val = own / (2 * h) + (2 * h - 1) / (2 * h) * a[q * m + id];
                        }
                        f[q] = val;
                        float mom = own + val;
                        fx -= cx[q] * mom; fy -= cy[q] * mom; fz -= cz[q] * mom;
                        break;
                    }
                    case RuleInlet:
                    {
                        float scale = (float)InletScale;
                        float cu = (float)(cx[q] * _s.InletX + cy[q] * _s.InletY + cz[q] * _s.InletZ) * scale;
                        f[q] = own + 6 * w[q] * cu;
                        break;
                    }
                    case RuleOutlet:
                    {
                        if (!ownKnown) { Moments(a, id, out _, out oUx, out oUy, out oUz); ownKnown = true; }
                        float rw = (float)_s.OutletDensity;
                        float cu = cx[q] * oUx + cy[q] * oUy + cz[q] * oUz;
                        float usq = oUx * oUx + oUy * oUy + oUz * oUz;
                        f[q] = -own + 2 * w[q] * (rw - 1) + 2 * w[q] * (4.5f * cu * cu - 1.5f * usq);
                        break;
                    }
                    case RuleSlip:
                        f[q] = a[_ruleDir[k] * m + _ruleIdx[k]];
                        break;
                    default:
                        f[q] = own;
                        break;
                }
            }
            float tau = tau0 + (_tauAdd != null ? _tauAdd[id] : 0);
            if (_vx != null) tau += 3 * VremanCareful(s, id);
            LbmSolver.Collide(f, tau, _pull != null ? _pull[id] : 0, smag18, magic, minOdd, mode, out var vxo, out var vyo, out var vzo);
            if (_wx != null) { _wx[id] = vxo; _wy![id] = vyo; _wz![id] = vzo; }
            for (int q = 0; q < 19; q++) b[q * m + id] = f[q];
        }
    }

    private float VremanCareful(int s, int id)
    {
        float* g = stackalloc float[9];
        for (int d = 0; d < 3; d++)
        {
            Speed(_vremanNbr[s * 6 + 2 * d], id, out var px, out var py, out var pz);
            Speed(_vremanNbr[s * 6 + 2 * d + 1], id, out var mx, out var my, out var mz);
            g[d * 3] = 0.5f * (px - mx); g[d * 3 + 1] = 0.5f * (py - my); g[d * 3 + 2] = 0.5f * (pz - mz);
        }
        return LbmSolver.Vreman(g, (float)_s.VremanConstant);
    }

    private void Speed(int j, int here, out float ux, out float uy, out float uz)
    {
        if (j == -1) { ux = uy = uz = 0; return; }
        if (j == -2) j = here;
        ux = _vx![j]; uy = _vy![j]; uz = _vz![j];
    }

    private void Moments(float* a, int id, out float rho, out float ux, out float uy, out float uz)
    {
        int m = _m;
        float r = 0, jx = 0, jy = 0, jz = 0;
        for (int q = 0; q < 19; q++)
        {
            float v = a[q * m + id];
            r += v; jx += D3Q19.Cx[q] * v; jy += D3Q19.Cy[q] * v; jz += D3Q19.Cz[q] * v;
        }
        rho = 1 + r; ux = jx; uy = jy; uz = jz;
    }

    // ------------------------------------------------------------------ reading the fluid

    public (double Rho, double Ux, double Uy, double Uz) At(int x, int y, int z)
    {
        int id = _cells.Find(x, y, z);
        if (id < 0) return (1, 0, 0, 0);
        fixed (float* a = _a) { Moments(a, id, out var r, out var ux, out var uy, out var uz); return (r, ux, uy, uz); }
    }

    public void FluidFields(float[] rho, float[] ux, float[] uy, float[] uz)
    {
        Parallel.For(0, _blocks.Length - 1, k =>
        {
            fixed (float* a = _a)
                for (int id = _blocks[k]; id < _blocks[k + 1]; id++)
                    Moments(a, id, out rho[id], out ux[id], out uy[id], out uz[id]);
        });
    }

    public void AddFluidFields(float[] drho, float[] ux, float[] uy, float[] uz)
    {
        Parallel.For(0, _blocks.Length - 1, k =>
        {
            fixed (float* a = _a)
                for (int id = _blocks[k]; id < _blocks[k + 1]; id++)
                {
                    Moments(a, id, out var r, out var x, out var y, out var z);
                    drho[id] += r - 1; ux[id] += x; uy[id] += y; uz[id] += z;
                }
        });
    }

    public double MeanDensity(IReadOnlyList<int> cells)
    {
        double sum = 0; int n = 0;
        fixed (float* a = _a)
            foreach (var i in cells)
            {
                int id = _cells.FindIndex(i);
                if (id < 0) continue;
                Moments(a, id, out var r, out _, out _, out _); sum += r; n++;
            }
        return n == 0 ? double.NaN : sum / n;
    }

    public double SumVelocity(IReadOnlyList<int> cells, int axis)
    {
        double sum = 0;
        fixed (float* a = _a)
            foreach (var i in cells)
            {
                int id = _cells.FindIndex(i);
                if (id < 0) continue;
                Moments(a, id, out _, out var ux, out var uy, out var uz);
                sum += axis == 0 ? ux : axis == 1 ? uy : uz;
            }
        return sum;
    }

    public double MaxSpeed()
    {
        var best = new double[_blocks.Length - 1];
        Parallel.For(0, _blocks.Length - 1, k =>
        {
            double top = 0;
            fixed (float* a = _a)
                for (int id = _blocks[k]; id < _blocks[k + 1]; id++)
                {
                    Moments(a, id, out float rho, out float ux, out float uy, out float uz);
                    double v = ux * ux + uy * uy + uz * uz;
                    if (double.IsNaN(v) || float.IsNaN(rho)) { top = double.NaN; break; }
                    if (v > top) top = v;
                }
            best[k] = top;
        });
        double all = 0;
        foreach (var t in best) { if (double.IsNaN(t)) return double.NaN; all = Math.Max(all, t); }
        return Math.Sqrt(all);
    }

    /// <summary>As <see cref="LbmSolver.WallEddyShare"/>: the mean over the fluid cells beside a solid or a no-slip side.</summary>
    public double WallEddyShare()
    {
        double tau0 = _s.Tau0, smag18 = 18 * _s.Smagorinsky * _s.Smagorinsky;
        if (smag18 <= 0 && _vx == null) return 0;
        double sum = 0; int count = 0;
        int m = _m;
        fixed (float* a = _a)
        {
            for (int s = 0; s < _slow.Length; s++)
            {
                int id = _slow[s];
                bool wall = false;
                for (int q = 1; q < 19 && !wall; q++)
                {
                    int k = s * 19 + q;
                    // A solid neighbour, or a no-slip side of the box (a pipe's end round its opening).
                    wall = _ruleType[k] == RuleWall || (_ruleType[k] == RuleOwn && IsWallSide(id, q));
                }
                if (!wall) continue;
                double tau = tau0 + (_tauAdd != null ? _tauAdd[id] : 0);
                if (_vx != null)
                {
                    sum += 3 * VremanCareful(s, id) / (tau - 0.5);
                    count++;
                    continue;
                }
                double r = 0, ux = 0, uy = 0, uz = 0, pxx = 0, pyy = 0, pzz = 0, pxy = 0, pxz = 0, pyz = 0;
                for (int q = 0; q < 19; q++)
                {
                    double v = a[q * m + id];
                    int cx = D3Q19.Cx[q], cy = D3Q19.Cy[q], cz = D3Q19.Cz[q];
                    r += v; ux += cx * v; uy += cy * v; uz += cz * v;
                    pxx += cx * cx * v; pyy += cy * cy * v; pzz += cz * cz * v; pxy += cx * cy * v; pxz += cx * cz * v; pyz += cy * cz * v;
                }
                double nxx = pxx - r / 3 - ux * ux, nyy = pyy - r / 3 - uy * uy, nzz = pzz - r / 3 - uz * uz;
                double nxy = pxy - ux * uy, nxz = pxz - ux * uz, nyz = pyz - uy * uz;
                double qPost = Math.Sqrt(2 * (nxx * nxx + nyy * nyy + nzz * nzz + 2 * (nxy * nxy + nxz * nxz + nyz * nyz)));
                double tauEff = tau;
                for (int it = 0; it < 6; it++)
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

    // LbmSolver counts a cell beside a no-slip side of the box as beside a wall; "own" rules also come from slip sides
    // with no mirror cell, so the side is looked up again here.
    private bool IsWallSide(int id, int q)
    {
        var g = _grid;
        int i = _box[id];
        int x = i % g.Nx, y = i / g.Nx % g.Ny, z = i / (g.Nx * g.Ny);
        int sx = x - D3Q19.Cx[q], sy = y - D3Q19.Cy[q], sz = z - D3Q19.Cz[q];
        if (sx < 0 || sx >= g.Nx) return g.Faces[sx < 0 ? 0 : 1][g.FaceIndex(sx < 0 ? 0 : 1, x, y, z)] == FaceKind.Wall;
        if (sy < 0 || sy >= g.Ny) return g.Faces[sy < 0 ? 2 : 3][g.FaceIndex(sy < 0 ? 2 : 3, x, y, z)] == FaceKind.Wall;
        if (sz < 0 || sz >= g.Nz) return g.Faces[sz < 0 ? 4 : 5][g.FaceIndex(sz < 0 ? 4 : 5, x, y, z)] == FaceKind.Wall;
        return false;
    }
}
