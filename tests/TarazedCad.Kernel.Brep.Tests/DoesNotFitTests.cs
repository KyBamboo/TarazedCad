using System.Globalization;
using System.Text.RegularExpressions;
using TarazedCad.Kernel;
using TarazedCad.Kernel.Brep;
using TarazedCad.Testing;

namespace TarazedCad.Kernel.Brep.Tests;

/// <summary>
/// A round is refused in one of two ways: "The fillet does not fit: ..." (no round of that size has room there:
/// ask for a smaller one) or "The Tarazed kernel cannot round here yet: ..." (the kernel is short of something). Some
/// rounds too big for where they were asked used to be refused the second way, in the words of a round that "does
/// not run out". They are told that they do not fit, but only where the kernel has itself found a fact that makes
/// it so (BrepKernel.DoesNotFitHere): never by what was picked, and never because a smaller round is made.
/// The bodies and picks are the blend survey's own.
/// </summary>
public static class DoesNotFitTests
{
    private static string Refused(BrepShape body, List<int> edges, double radius) => Assert.Throws<KernelException>(() => K.Brep.Fillet(body, edges, radius)).Message;

    /// <summary>
    /// An edge picked by itself that simply ends at a corner, and whose round cannot end there: rolled on past
    /// the corner, the ball does not come clear of the face across the end (a thread's crest where a ring-shaped
    /// groove cuts the shaft; a pocket's edge coming out through a knob's bead; the curve where a ring is joined
    /// on across a knob). The refusal says so and names the radius at which the ball does come clear, and at that
    /// radius the round is made.
    /// </summary>
    [Test]
    public static void ARoundThatCannotEndWhereItsEdgeEndsIsSaidNotToFit()
    {
        foreach (var (body, pick, about) in new[] { (165, 0, 0.2), (168, 0, 0.46), (137, 1, 0.21), (140, 0, 0.72) })
        {
            var (shape, edges, name) = BlendSurveyTests.Case(body, pick);
            string said = Refused(shape, edges, 0.8), what = $"{body}.{pick} ({name}) at 0.8";
            Assert.True(said.StartsWith("The fillet does not fit: the round has nowhere to end at the corner where a picked edge ends."), what + ": " + said);
            var named = Regex.Match(said, @"with a radius of about ([0-9.]+) or less it does\.$");
            Assert.True(named.Success, what + ": the radius at which the ball comes clear is named: " + said);
            double radius = double.Parse(named.Groups[1].Value, CultureInfo.InvariantCulture);
            Assert.Near(about, radius, 1e-9, what + ": the radius named");
            var made = K.Brep.Fillet(shape, edges, radius);
            K.Check(made, $"{body}.{pick} at the radius named, {radius}");
            Assert.Null(BlendSurveyTests.Fault(shape, made, radius, true), $"{body}.{pick} at {radius}: the shape of the new faces");
        }
    }

    /// <summary>
    /// A round all the way round a closed curve (where a ring joined onto a block meets a hole drilled through
    /// it) that is wider than the face beside it: the face was left with an outline crossing itself, and the
    /// round was refused as one that "runs out over the edge of a face beside it". A closed run has no end where
    /// it could pass over onto another face: the face is not wide enough. A smaller round is made.
    /// </summary>
    [Test]
    public static void ARoundAllTheWayRoundThatIsWiderThanItsFaceIsSaidNotToFit()
    {
        var (shape, edges, name) = BlendSurveyTests.Case(152, 1);
        Assert.Equal("The fillet does not fit: a face beside the edge is not wide enough for it.", Refused(shape, edges, 0.8), $"152.1 ({name}) at 0.8");
        K.Check(K.Brep.Fillet(shape, edges, 0.5), "152.1 at 0.5");
    }

    /// <summary>
    /// A pin joined onto a block with every edge picked (the corner of BossTests), standing 0.86 mm proud: the
    /// round of its rim and the round at its foot need 1.6 of its side between them at radius 0.8. The second of
    /// the two goes finds the side not wide enough, and that is what is said; at 0.3 both are made.
    /// </summary>
    [Test]
    public static void ABossTooShortForTheTwoRoundsIsSaidNotToFit()
    {
        var (shape, edges, name) = BlendSurveyTests.Case(146, 4);
        Assert.Equal("The fillet does not fit: a face beside the edge is not wide enough for it.", Refused(shape, edges, 0.8), $"146.4 ({name}) at 0.8");
        K.Check(K.Brep.Fillet(shape, edges, 0.3), "146.4 at 0.3");
    }

    /// <summary>
    /// With OpenCascade behind, nothing changes in who is asked: a round the Tarazed kernel says does not fit is
    /// handed over just as one it "cannot yet" make (only a round that can never be is not). Where OpenCascade
    /// makes a body, that is the answer as before (152.1). Where it fails too, or hands back a body with faults
    /// (165.0: by its own check), the user is now told what does not fit and what would, in place of
    /// "OpenCascade's result did not come out right".
    /// </summary>
    [Test]
    public static void WithOpenCascadeBehindTheSameRoundsAreHandedOver()
    {
        if (!TarazedCad.Kernel.Occt.OcctKernel.TryCreate(out var occ, out _)) return;
        using var both = new HybridKernel(occ!);
        long Handed() => KernelTally.Pending().Where(r => r.Operation == "Fillet" && r.Outcome == KernelTally.HandedOver).Sum(r => (long)r.Count);

        var (ring, curve, _) = BlendSurveyTests.Case(152, 1);
        long before = Handed();
        var made = both.Fillet(new HybridShape(both, ring, null), curve, 0.8);
        Assert.Equal(before + 1, Handed(), "152.1: handed to OpenCascade, as it was");
        Assert.True(made is HybridShape { IsNative: false }, "152.1: OpenCascade's body is the answer, as it was");

        var (knob, edge, _) = BlendSurveyTests.Case(165, 0);
        before = Handed();
        var said = Assert.Throws<KernelException>(() => both.Fillet(new HybridShape(both, knob, null), edge, 0.8));
        Assert.Equal(before + 1, Handed(), "165.0: handed to OpenCascade, as it was");
        Assert.True(said.Message.StartsWith("The fillet does not fit: the round has nowhere to end at the corner where a picked edge ends."), "165.0: what does not fit is said: " + said.Message);
    }

    /// <summary>
    /// What the kernel has not found to be a matter of size keeps the words of something it cannot do yet: a
    /// corner where a picked outside edge and a picked inside edge meet (refused at every radius, for want of a
    /// way to make it: never to be told that it does not fit), also where another edge of the same pick does not
    /// end by itself; three edges that end on one another; a round whose fitted end is what does not come out.
    /// </summary>
    [Test]
    public static void WhatIsNotKnownToBeTooBigKeepsItsWords()
    {
        // (20.3 since v150: 20.2, which stood here, is made now, its inside round stopping with a flat end.)
        foreach (var (body, pick) in new[] { (20, 3), (166, 3), (165, 3), (93, 0), (144, 4) })
        {
            var (shape, edges, name) = BlendSurveyTests.Case(body, pick);
            string said = Refused(shape, edges, 0.8);
            Assert.True(said.StartsWith("The Tarazed kernel cannot round here yet: "), $"{body}.{pick} ({name}) at 0.8: " + said);
        }
    }
}
