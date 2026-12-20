using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Kernel.Brep;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>
/// Corners where three chamfers meet, joined by the four-sided patch across the third (the rule since v158), on
/// bodies where the third chamfer ends on a wall that one of its faces touches (v190).
/// </summary>
public static class CornersOfThreeTests
{
    /// <summary>
    /// 165.4 of the list, a knob with a ring, every edge chamfered by 0.8. At four corners three inside chamfers
    /// meet, and the third one ends on the knob's wall, which one of its faces touches there. The kernel declined
    /// it until v190: looking for the face that chamfer runs out through, it took in the chamfer of another of
    /// the ring's edges, eleven millimetres away round the knob, and found no way out. Now only faces near the
    /// place count. The body is held to the list's own check (the patch's sides included) and to its volume.
    /// OpenCascade's body is 8586.7077 by its own measure.
    /// </summary>
    [Test]
    public static void AKnobWithARingHasItsPatches()
    {
        var b = K.Brep;
        var (body, edges, name) = BlendSurveyTests.Case(165, 4);
        var made = (BrepShape)b.Chamfer(body, edges, 0.8);
        Assert.True(b.IsValid(made, out string? problem), $"{name}: {problem}");
        Assert.Equal(1, b.Solids(made).Count, name + ": one solid");
        Assert.True(BlendSurveyTests.Fault(body, made, 0.8, false) == null, $"{name}: " + BlendSurveyTests.Fault(body, made, 0.8, false));
        Assert.Near(8586.718580, b.MassProperties(made).Volume, 1e-6, name + ": the body made in v190");
    }
}
