namespace TarazedCad.Mathematics;

/// <summary>
/// How a table tells apart two whole numbers packed into one 64-bit key (the two corners of a mesh edge, the
/// column and row of a grid square): give it to the <c>Dictionary</c> or <c>HashSet</c> that holds such keys.
/// </summary>
/// <remarks>
/// Left to itself, a table files a 64-bit number under its top half XOR its bottom half. For an edge from corner
/// a to corner b that is a XOR b, and the corners of a mesh edge have numbers close together: one after the next
/// gives 1, 3, 7, 15 and little else. Tens of thousands of edges are then filed in a dozen places, and each one
/// is looked for among all the rest (ten seconds to set up the flat faces of a perforated plate, 70 000 triangles
/// each, against a tenth of a second). Grid squares fare little better: every square on one diagonal is filed
/// together. Here the key is multiplied through by 2⁶⁴ / φ first and the top half kept, which depends on every bit
/// of it (Fibonacci hashing).
/// The order in which a table gives its entries back does not depend on any of this: that is the order they
/// were put in. So giving a table this comparer changes how fast it is and nothing else.
/// </remarks>
public sealed class LongComparer : IEqualityComparer<long>
{
    public static readonly LongComparer Instance = new();
    public bool Equals(long x, long y) => x == y;
    public int GetHashCode(long x) => (int)(((ulong)x * 0x9E3779B97F4A7C15UL) >> 32);
}
