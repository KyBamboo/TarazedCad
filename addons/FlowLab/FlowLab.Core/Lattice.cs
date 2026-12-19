namespace TarazedCad.Flow;

/// <summary>
/// The D3Q19 lattice: each cell holds 19 numbers ("populations"), the amounts of fluid moving to the cell from
/// each of its 18 neighbours (6 faces, 12 edges) plus the part at rest. Directions come in opposite pairs: an odd
/// number and the even number after it point opposite ways (1 and 2, 3 and 4, ...), so Opposite(q) is a step away.
/// </summary>
public static class D3Q19
{
    public const int Q = 19;
    public static readonly int[] Cx = { 0, 1, -1, 0, 0, 0, 0, 1, -1, 1, -1, 1, -1, 1, -1, 0, 0, 0, 0 };
    public static readonly int[] Cy = { 0, 0, 0, 1, -1, 0, 0, 1, -1, -1, 1, 0, 0, 0, 0, 1, -1, 1, -1 };
    public static readonly int[] Cz = { 0, 0, 0, 0, 0, 1, -1, 0, 0, 0, 0, 1, -1, -1, 1, 1, -1, -1, 1 };
    /// <summary>Weights: 1/3 at rest, 1/18 along the axes, 1/36 along the edges.</summary>
    public static readonly float[] W =
    {
        1f / 3f,
        1f / 18f, 1f / 18f, 1f / 18f, 1f / 18f, 1f / 18f, 1f / 18f,
        1f / 36f, 1f / 36f, 1f / 36f, 1f / 36f, 1f / 36f, 1f / 36f, 1f / 36f, 1f / 36f, 1f / 36f, 1f / 36f, 1f / 36f, 1f / 36f,
    };

    public static int Opposite(int q) => q == 0 ? 0 : (q & 1) == 1 ? q + 1 : q - 1;

    /// <summary>The direction whose components are the given ones (-1, 0 or 1 each, not all three non-zero), or -1.</summary>
    public static int Find(int cx, int cy, int cz)
    {
        for (int q = 0; q < Q; q++) if (Cx[q] == cx && Cy[q] == cy && Cz[q] == cz) return q;
        return -1;
    }
}
