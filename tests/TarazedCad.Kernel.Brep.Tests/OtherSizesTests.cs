using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Kernel.Brep;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>
/// The list of rounds and chamfers (BlendSurveyTests) is run at 0.8. Run at 0.3, 0.5, 1.2 and 1.6 as well, it
/// held 17 bodies that the kernel made and the list's own check faulted (found at v153, the same 17 since v150
/// at least). They were three things; v155 settled two of them:
///
///   - six rounds at 1.6 whose surface was folded over on itself between its two sides (refused: it does not fit);
///   - two rounds at 0.3 with nothing wrong with them whose display mesh did not close (the mesh is put right);
///   - nine chamfers whose patch across a third chamfer's foot lies further off the face than the list's check
///     allows a chamfer's side. Those are left as they were: the patch is the kernel's rule for such a corner,
///     put in to be OpenCascade's body and held by tests of its own (BlendSurveyTests.TheFacetGivesWayToThePatch
///     WhereOpenCascadesDoes and three more), and which of the two is right is a ruling, not a repair. See
///     the hand-over record, "Made with a fault at other radii".
///
/// Each test here is one of the first two kinds, by its number in the list, with a body of the same kind beside
/// it that is made as before.
/// </summary>
public static class OtherSizesTests
{
    private static BrepShape Body(int body, int pick, out List<int> edges)
    {
        var (made, picked, _) = BlendSurveyTests.Case(body, pick);
        edges = picked;
        return made;
    }

    /// <summary>
    /// A round whose middle goes backwards while its two sides go forwards is folded over on itself: the ball's
    /// path bends more tightly than the ball is round, towards the round's own side. The rim of a groove that a
    /// ring cuts into a post (23.2), and the like on a ring cut by a ring (61.3), by 1.6. Until v155 these were
    /// made, sound to look at, with two sheets of the one face up to 0.005 mm apart; the list's check saw it as
    /// a point "off its own face" (its search for the point's place came to rest on the other sheet). By 1.2
    /// both are made as they always were. And one more that the list's check had not caught at all: an edge of
    /// a frustum that a ring cuts into (49.1) by 1.2, where the middle of the arc goes back by up to a third of
    /// the centre's step; by 0.8 it is made as it always was.
    ///
    /// The run that finds a fold goes on as it always did, and the round is refused only if the body it ends
    /// with has a face on the folded surface: so a round that was refused for something else keeps its words,
    /// and nothing is made or refused differently from before but a body with a folded round in it.
    /// </summary>
    [Test]
    public static void ARoundThatWouldFoldOverOnItselfDoesNotFit()
    {
        const string words = "The fillet does not fit: the ball's path bends more tightly than the ball is round, and the round would fold over on itself.";
        foreach (var (body, pick, folds, fits, made) in new[] { (23, 2, 1.6, 1.2, 8760.484527), (61, 3, 1.6, 1.2, 7937.468817), (49, 1, 1.2, 0.8, 5573.687366) })
        {
            var from = Body(body, pick, out var edges);
            Assert.Equal(words, Assert.Throws<KernelException>(() => K.Brep.Fillet(from, edges, folds)).Message, $"{body}.{pick} by {folds}");
            var smaller = (BrepShape)K.Brep.Fillet(from, edges, fits);
            Assert.True(BlendSurveyTests.Fault(from, smaller, fits, true) is null, $"{body}.{pick} by {fits}: {BlendSurveyTests.Fault(from, smaller, fits, true)}");
            Assert.Near(made, K.Brep.MassProperties(smaller).Volume, 1e-6, $"{body}.{pick} by {fits}: the volume it had");
        }
    }

    /// <summary>
    /// The round of a frustum's rim where an oval post stands through it, by 0.3 (50.3). The body was right and
    /// its display mesh had an edge with four triangles on it: two of them a pillow of no thickness, a thin
    /// triangle the triangulation had the right way up and the mesh drew upside down, because the mesh kept an
    /// inside point where it was asked for and the triangulation had moved it a hair. The mesh keeps such a
    /// point where the triangulation has it now.
    /// </summary>
    [Test]
    public static void InsidePointsOfAMeshAreWhereItsTriangulationHasThem()
    {
        var from = Body(50, 3, out var edges);
        var made = (BrepShape)K.Brep.Fillet(from, edges, 0.3);
        Assert.Near(6165.829696, K.Brep.MassProperties(made).Volume, 1e-6, "the body is the one it was");
        Assert.True(BlendSurveyTests.Fault(from, made, 0.3, true) is null, $"50.3 by 0.3: {BlendSurveyTests.Fault(from, made, 0.3, true)}");
        foreach (var options in new[] { TessellationOptions.Default, TessellationOptions.Fine, TessellationOptions.Coarse })
            Assert.Equal(0, K.OpenEdges(K.Brep.Tessellate(made, options)), $"open edges in the mesh at a deflection of {options.LinearDeflection}");
    }

    /// <summary>
    /// The foot of a block that stands 0.6 mm in from the curved rim of the face it stands on, rounded by 0.3
    /// (79.2). The line the corner's round leaves on that face is a quarter circle that comes within 0.0011 mm
    /// of the rim and does not touch it: what is left of the face between them is a neck a thousandth of a
    /// millimetre wide, both of whose sides are in the face's one outline. Drawn with chords further off their
    /// curves than that, the sides crossed and the mesh could not close. Chords of two edges of one outline are
    /// halved until they do not cross, as chords of two outlines were already.
    /// </summary>
    [Test]
    public static void ANeckAThousandthWideIsDrawnWithoutItsSidesCrossing()
    {
        var from = Body(79, 2, out var edges);
        var made = (BrepShape)K.Brep.Fillet(from, edges, 0.3);
        Assert.Near(4694.248939, K.Brep.MassProperties(made).Volume, 1e-6, "the body is the one it was");
        Assert.True(BlendSurveyTests.Fault(from, made, 0.3, true) is null, $"79.2 by 0.3: {BlendSurveyTests.Fault(from, made, 0.3, true)}");
        foreach (var options in new[] { TessellationOptions.Default, TessellationOptions.Fine })
            Assert.Equal(0, K.OpenEdges(K.Brep.Tessellate(made, options)), $"open edges in the mesh at a deflection of {options.LinearDeflection}");
        // The neck is there, and is that narrow: the quarter circle of radius 0.6 on the top face (z = 8), and how
        // near it comes to the rim, the spline edge of the body as it was that passes it closest.
        var arc = made.Edges().Where(e => !e.IsDegenerate && e.Curve is BSpline3 && Math.Abs(e.V0.P.Z - 8) < 1e-9 && Math.Abs(e.V1.P.Z - 8) < 1e-9
            && Math.Abs(Vec3d.Distance(e.V0.P, e.V1.P) - 0.6 * Math.Sqrt(2)) < 1e-6).ToList();
        Assert.True(arc.Count >= 1, "the corner round's line on the top face");
        double least = double.MaxValue;
        foreach (var line in arc)
            foreach (var rim in from.Edges().Where(e => !e.IsDegenerate && e.Curve is BSpline3 && Math.Abs(e.V0.P.Z - 8) < 1e-9 && Math.Abs(e.V1.P.Z - 8) < 1e-9))
                for (int i = 0; i <= 256; i++)
                {
                    var p = line.At(line.T0 + (line.T1 - line.T0) * i / 256);
                    for (int k = 0; k <= 4000; k++) least = Math.Min(least, Vec3d.Distance(p, rim.At(rim.T0 + (rim.T1 - rim.T0) * k / 4000)));
                }
        Assert.True(least > 0.0008 && least < 0.002, $"the neck: {least:G4} mm");
    }
}
