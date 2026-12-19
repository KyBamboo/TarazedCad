using TarazedCad.Kernel;

namespace TarazedCad.Kernel.Occt;

/// <summary>
/// A stand-in for a second kernel that this source does not carry. Many tests end with "and if another kernel is
/// here, ask it too and compare": they ask for it by this name, are told it is not here, and carry on with the
/// Tarazed kernel alone. Nothing is ever made of this type; it exists so that those tests read the same with or
/// without the other kernel.
/// </summary>
internal interface OcctKernel : IGeometryKernel, ICylinderWrapKernel
{
    /// <summary>Why there is no second kernel: said by the tests that skip for want of one.</summary>
    const string NotHere = "this source does not carry a second kernel";

    /// <summary>Always "not here".</summary>
    static bool TryCreate(out OcctKernel? kernel, out string? reason)
    {
        kernel = null;
        reason = NotHere;
        return false;
    }

    /// <summary>How many closed solids a body is (asked only of a kernel that is here).</summary>
    int SolidCount(Shape shape);
}
