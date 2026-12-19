using TarazedCad.Kernel;
using TarazedCad.Kernel.Brep;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

namespace TarazedCad.Kernel.Brep.Tests;

/// <summary>
/// Tests of the blend survey's own check (<see cref="BlendSurveyTests.Shaped"/>), for the two things it learnt in
/// v158. One: it reads along the edges of a new face and not only the points the face is drawn from, so a straight
/// side on a flat face, which is drawn with its two ends and nothing between, is asked the rule between them. Two:
/// by the author's ruling the four-sided patch that joins two chamfers under a third is the right shape at such a corner,
/// and the check holds the patch's side to the patch's own rule (straight on its face between two ends that are
/// where the chamfers' cuts put them) in place of "the chamfer's size from an edge at most", which that side does
/// not meet and is not meant to.
/// </summary>
public static class CheckTests
{
    /// <summary>
    /// A corner cut off a block by a flat cut, passed off as a chamfer of 0.8. The cut's three sides run straight
    /// across the block's faces from edge to edge: their ends are on the block's own edges, where nothing is wrong,
    /// and their middles are a millimetre and more from any edge. Until v158 the check said nothing (the test
    /// holds that too: no point of the drawing is at fault). Now each side is asked between its ends and is caught.
    /// The same cut made small enough (every place of it within 0.8 of an edge) passes, so it is not the reading
    /// along edges as such that finds fault.
    /// </summary>
    [Test]
    public static void AStraightSideOnAFlatFaceIsAskedBetweenItsEnds()
    {
        var b = K.Brep;
        var block = (BrepShape)b.Box(Frame3d.XY, 10, 10, 10);
        var low = b.Bounds(block).Min;
        BrepShape CutOff(double along)
        {
            // (The cut through the three places that far from the corner along the block's three edges.)
            var (one, other) = b.Split(block, new Plane3d(low + new Vec3d(along, 0, 0), new Vec3d(1, 1, 1)));
            var parts = new[] { one, other }.Where(x => x != null).Select(x => (BrepShape)x!).ToList();
            Assert.Equal(2, parts.Count, "the cut takes a corner off");
            return parts.MaxBy(x => b.MassProperties(x).Volume)!;
        }
        var wrong = CutOff(2.0);
        var notes = new List<string>();
        string? says = BlendSurveyTests.Shaped(block, wrong, 0.8, false, b.Tessellate(wrong, TessellationOptions.Default), notes);
        Assert.True(says != null && says.Contains("places along edges off"), $"a side a millimetre and more from any edge is caught between its ends: {says ?? "nothing found"}");
        Assert.False(says!.Contains("points off"), $"and by nothing else (the drawing's own points are its ends, which are on the block's edges): {says}");
        Assert.True(notes.Count > 0 && notes.All(n => n.Contains("no patch's side: the face is not four-sided")), "and it is no patch: " + string.Join("; ", notes.Take(3)));
        var small = CutOff(0.7);
        Assert.Null(BlendSurveyTests.Shaped(block, small, 0.8, false, b.Tessellate(small, TessellationOptions.Default)), "a cut whose sides stay within the size of an edge passes");
    }

    /// <summary>
    /// The patch on a flat face: every edge of a drilled block with a cone-shaped pocket chamfered by 0.8 (151.4 of
    /// the list). At two corners of the block's flat bottom the patch's side runs straight across the bottom face,
    /// up to 0.92 from the nearest edge for a chamfer of 0.8. The check passes it as a patch's side, twice, and
    /// finds nothing else. Then the same body with one of the two sides bowed by a hundredth of a millimetre in
    /// the bottom face, its ends where they were: no longer straight, so no patch's side, and what is left is a
    /// chamfer's side too far from its edge, a fault. And the patch asked at another size than it was made with
    /// (0.7): its ends are then not that size from the edges, and it is a fault too.
    /// </summary>
    [Test]
    public static void APatchsSideIsHeldToThePatchsRule()
    {
        var b = K.Brep;
        var (body, edges, name) = BlendSurveyTests.Case(151, 4);
        var made = (BrepShape)b.Chamfer(body, edges, 0.8);
        var mesh = b.Tessellate(made, TessellationOptions.Default);
        var notes = new List<string>();
        Assert.Null(BlendSurveyTests.Shaped(body, made, 0.8, false, mesh, notes), $"{name}: the body with its two patches passes");
        Assert.Equal(2, notes.Count(n => n.EndsWith("a patch's side on a plane face")), "two sides were asked and are patch sides: " + string.Join("; ", notes));
        Assert.Equal(2, notes.Count, "and nothing else was asked: " + string.Join("; ", notes));

        // The side the first note names (by its middle), bowed in the bottom face.
        var at = notes[0].Split(':')[0].Split(',').Select(x => double.Parse(x, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        var middle = new Vec3d(at[0], at[1], at[2]);
        var side = made.Edges().Where(e => e.Curve != null && !e.IsDegenerate).MinBy(e => Vec3d.Distance(e.Curve!.At(0.5 * (e.T0 + e.T1)), middle))!;
        Assert.True(Vec3d.Distance(side.Curve!.At(0.5 * (side.T0 + side.T1)), middle) < 2e-3, "the side the note names is found");
        Vec3d p1 = side.V0.P, p2 = side.V1.P;
        Assert.Near(-10, p1.Z, 1e-9, "the side is on the block's bottom");
        Assert.Near(-10, p2.Z, 1e-9, "the side is on the block's bottom");
        var across = Vec3d.Cross(new Vec3d(0, 0, 1), (p2 - p1).Normalized());
        // (A curve of the second degree from end to end, its middle pole 0.02 to one side: it bows by half that.)
        var bowed = new Edge(new BSpline3(2, new double[] { 0, 0, 0, 1, 1, 1 }, new[] { p1, 0.5 * (p1 + p2) + across * 0.02, p2 }), 0, 1, side.V0, side.V1);
        var faces = made.Faces.Select(f => new Face(f.Surface, f.Sense, f.Loops.Select(l => new Loop(l.Coedges.Select(c => ReferenceEquals(c.Edge, side) ? new Coedge(bowed, c.Forward, c.Pcurve) : c))))).ToList();
        var tampered = new BrepShape(b, new[] { new Solid(faces) });
        var why = new List<string>();
        string? says = BlendSurveyTests.Shaped(body, tampered, 0.8, false, mesh, why);
        Assert.True(says != null && says.Contains("places along edges off"), $"the bowed side is a fault: {says ?? "nothing found"}");
        Assert.True(why.Any(n => n.Contains("no patch's side: the side is not straight on its face")), "because it is not straight: " + string.Join("; ", why));
        Assert.Equal(1, why.Count(n => n.EndsWith("a patch's side on a plane face")), "the other side is still a patch's: " + string.Join("; ", why));

        var other = new List<string>();
        Assert.NotNull(BlendSurveyTests.Shaped(body, made, 0.7, false, mesh, other), "asked as a chamfer of 0.7 the same body is at fault");
        Assert.True(other.Any(n => n.Contains("its ends are not the chamfer's size from two edges of the face")), "its patches' ends are not 0.7 from the edges: " + string.Join("; ", other.Take(3)));
    }
}
