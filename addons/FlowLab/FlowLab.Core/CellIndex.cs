namespace TarazedCad.Flow;

/// <summary>
/// The fluid cells of a box grid, numbered 0, 1, 2 … in the box's own order (x fastest, then y, then z), and kept row by
/// row: for each row of the box (one y and z) the runs of fluid cells along x and the number of the first. A pipe
/// inside a block is mostly solid; this keeps only what the fluid needs, so the same memory buys much finer cells
/// across the bore. Finding a cell's number is a look along its row's few runs.
/// </summary>
public sealed class CellIndex
{
    private readonly int[] _rowStart;   // per row (y + Ny * z): its first run; one more entry at the end
    private readonly int[] _runX0;      // per run: first x
    private readonly int[] _runX1;      // per run: one past the last x
    private readonly int[] _runFirst;   // per run: number of its first cell
    private readonly int[] _runRow;     // per run: its row

    private CellIndex(int nx, int ny, int nz, int[] rowStart, int[] x0, int[] x1, int[] first, int[] row, int count)
    {
        Nx = nx; Ny = ny; Nz = nz;
        _rowStart = rowStart; _runX0 = x0; _runX1 = x1; _runFirst = first; _runRow = row;
        Count = count;
    }

    public int Nx { get; }
    public int Ny { get; }
    public int Nz { get; }
    /// <summary>How many fluid cells.</summary>
    public int Count { get; }
    /// <summary>How many runs (stretches of fluid cells side by side along x).</summary>
    public int Runs => _runX0.Length;

    /// <summary>The fluid cells of a box: those where <paramref name="solid"/> is 0.</summary>
    public static CellIndex FromMask(byte[] solid, int nx, int ny, int nz)
    {
        if (solid.Length != nx * ny * nz) throw new ArgumentException("The mask is not the grid's size.");
        var rowStart = new int[ny * nz + 1];
        var x0 = new List<int>(); var x1 = new List<int>(); var first = new List<int>(); var rows = new List<int>();
        int count = 0;
        for (int row = 0; row < ny * nz; row++)
        {
            rowStart[row] = x0.Count;
            int b = row * nx;
            int x = 0;
            while (x < nx)
            {
                if (solid[b + x] != 0) { x++; continue; }
                int e = x + 1;
                while (e < nx && solid[b + e] == 0) e++;
                x0.Add(x); x1.Add(e); first.Add(count); rows.Add(row);
                count += e - x;
                x = e;
            }
        }
        rowStart[ny * nz] = x0.Count;
        return new CellIndex(nx, ny, nz, rowStart, x0.ToArray(), x1.ToArray(), first.ToArray(), rows.ToArray(), count);
    }

    /// <summary>Every cell of the box is fluid (a wind tunnel's grid read as a whole, for a result kept from it).</summary>
    public static CellIndex All(int nx, int ny, int nz) => FromMask(new byte[nx * ny * nz], nx, ny, nz);

    /// <summary>The number of the fluid cell at (x, y, z), or -1 when it is solid or outside the box.</summary>
    public int Find(int x, int y, int z)
    {
        if ((uint)x >= (uint)Nx || (uint)y >= (uint)Ny || (uint)z >= (uint)Nz) return -1;
        int row = y + Ny * z;
        for (int r = _rowStart[row], e = _rowStart[row + 1]; r < e; r++)
        {
            if (x < _runX0[r]) return -1;
            if (x < _runX1[r]) return _runFirst[r] + x - _runX0[r];
        }
        return -1;
    }

    /// <summary>The number of the fluid cell at a box index, or -1.</summary>
    public int FindIndex(int i) => Find(i % Nx, i / Nx % Ny, i / (Nx * Ny));

    /// <summary>Where a fluid cell is in the box.</summary>
    public (int X, int Y, int Z) Cell(int id)
    {
        if ((uint)id >= (uint)Count) throw new ArgumentOutOfRangeException(nameof(id));
        int lo = 0, hi = _runFirst.Length - 1;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) >> 1;
            if (_runFirst[mid] <= id) lo = mid; else hi = mid - 1;
        }
        int row = _runRow[lo];
        return (_runX0[lo] + id - _runFirst[lo], row % Ny, row / Ny);
    }

    /// <summary>The box index of every fluid cell, in order (4 bytes a cell).</summary>
    public int[] BoxIndices()
    {
        var all = new int[Count];
        for (int r = 0; r < _runX0.Length; r++)
        {
            int b = _runRow[r] * Nx;
            for (int x = _runX0[r]; x < _runX1[r]; x++) all[_runFirst[r] + x - _runX0[r]] = b + x;
        }
        return all;
    }

    /// <summary>Calls back for each run: its row's y and z, first x, one past the last x, and the number of its first cell.</summary>
    public void ForEachRun(Action<int, int, int, int, int> visit)
    {
        for (int r = 0; r < _runX0.Length; r++)
            visit(_runRow[r] % Ny, _runRow[r] / Ny, _runX0[r], _runX1[r], _runFirst[r]);
    }

    /// <summary>Writes the runs compactly (row by row: the number of runs, then each run's start and length).</summary>
    public void Write(BinaryWriter w)
    {
        w.Write(Nx); w.Write(Ny); w.Write(Nz);
        w.Write(_runX0.Length);
        for (int row = 0; row < Ny * Nz; row++)
        {
            int from = _rowStart[row], to = _rowStart[row + 1];
            Write7(w, to - from);
            int prev = 0;
            for (int r = from; r < to; r++) { Write7(w, _runX0[r] - prev); Write7(w, _runX1[r] - _runX0[r]); prev = _runX1[r]; }
        }
    }

    public static CellIndex Read(BinaryReader r)
    {
        int nx = r.ReadInt32(), ny = r.ReadInt32(), nz = r.ReadInt32();
        int runs = r.ReadInt32();
        if (nx <= 0 || ny <= 0 || nz <= 0 || runs < 0 || (long)nx * ny * nz > int.MaxValue) throw new InvalidDataException("A flow result's cells are damaged.");
        var rowStart = new int[ny * nz + 1];
        var x0 = new int[runs]; var x1 = new int[runs]; var first = new int[runs]; var rows = new int[runs];
        int k = 0, count = 0;
        for (int row = 0; row < ny * nz; row++)
        {
            rowStart[row] = k;
            int n = Read7(r), prev = 0;
            for (int j = 0; j < n; j++)
            {
                if (k >= runs) throw new InvalidDataException("A flow result's cells are damaged.");
                int a = prev + Read7(r), len = Read7(r);
                if (len <= 0 || a + len > nx) throw new InvalidDataException("A flow result's cells are damaged.");
                x0[k] = a; x1[k] = a + len; first[k] = count; rows[k] = row;
                count += len; prev = a + len; k++;
            }
        }
        if (k != runs) throw new InvalidDataException("A flow result's cells are damaged.");
        rowStart[ny * nz] = k;
        return new CellIndex(nx, ny, nz, rowStart, x0, x1, first, rows, count);
    }

    private static void Write7(BinaryWriter w, int v)
    {
        uint u = (uint)v;
        while (u >= 0x80) { w.Write((byte)(u | 0x80)); u >>= 7; }
        w.Write((byte)u);
    }

    private static int Read7(BinaryReader r)
    {
        int v = 0, shift = 0;
        while (true)
        {
            byte b = r.ReadByte();
            v |= (b & 0x7F) << shift;
            if (b < 0x80) return v;
            shift += 7;
            if (shift > 28) throw new InvalidDataException("A flow result's cells are damaged.");
        }
    }
}
