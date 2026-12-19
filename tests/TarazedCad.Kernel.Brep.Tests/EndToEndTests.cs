using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Kernel.Brep;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>Bodies that stand end to end on one flat face are joined there, with nothing to cut (EndToEnd).</summary>
public static class EndToEndTests
{
    private static readonly Frame3d Ground = new(Vec3d.Zero, Vec3d.UnitX, Vec3d.UnitY);
    private static double Volume(Shape s) => K.Brep.MassProperties(s).Volume;
    private static string Faces(Shape s) => string.Join(" ", ((BrepShape)s).Faces.Select(f => f.Surface.GetType().Name.Replace("Surface", "")).OrderBy(n => n));

    /// <summary>Two posts of one radius, one on top of the other, are one post: one wall and two ends.</summary>
    [Test]
    public static void TwoPostsInLineAreOnePost()
    {
        var b = K.Brep;
        var lower = b.Cylinder(Ground, 10, 20);
        var upper = b.Cylinder(new Frame3d(new Vec3d(0, 0, 20), Vec3d.UnitX, Vec3d.UnitY), 10, 30);
        var post = b.Boolean(BooleanOp.Union, lower, new[] { upper });
        K.Check(post, "the post");
        Assert.Near(Math.PI * 100 * 50, Volume(post), 1e-6, "the two volumes together");
        Assert.Equal("Cylinder Plane Plane", Faces(post));
        // Turned about its axis the upper one's wall starts somewhere else and its outline is drawn from another
        // place: the outlines are still one outline only if their edges fall on each other, which here they do not
        // (each is one whole circle from its own start), so this is joined the general way, to the same body.
        var turned = b.Cylinder(new Frame3d(new Vec3d(0, 0, 20), new Vec3d(0.6, 0.8, 0), new Vec3d(-0.8, 0.6, 0)), 10, 30);
        var again = b.Boolean(BooleanOp.Union, lower, new[] { turned });
        K.Check(again, "the post, its upper half turned");
        Assert.Near(Math.PI * 100 * 50, Volume(again), 1e-6, "the same volume");
    }

    /// <summary>A block on a block of the same outline: one block. A smaller block on it is not end to end, and is joined the general way.</summary>
    [Test]
    public static void BlocksOnBlocks()
    {
        var b = K.Brep;
        var lower = b.Box(Ground, 20, 10, 5);
        // (Set on the lower one's top, wherever a box stands on its frame.)
        static double Top(Shape s) => ((BrepShape)s).Edges().Max(e => Math.Max(e.V0.P.Z, e.V1.P.Z));
        static double Foot(Shape s) => ((BrepShape)s).Edges().Min(e => Math.Min(e.V0.P.Z, e.V1.P.Z));
        Frame3d On(double sz) => new(new Vec3d(0, 0, Top(lower) - Foot(b.Box(Ground, 20, 10, sz))), Vec3d.UnitX, Vec3d.UnitY);
        var same = b.Box(On(7), 20, 10, 7);
        var block = b.Boolean(BooleanOp.Union, lower, new[] { same });
        K.Check(block, "the block");
        Assert.Near(20 * 10 * 12, Volume(block), 1e-9, "the two volumes together");
        Assert.Equal(6, ((BrepShape)block).Faces.Count(), "six faces: the sides have become one each");
        var small = b.Box(On(7), 10, 10, 7);
        var step = b.Boolean(BooleanOp.Union, lower, new[] { small });
        K.Check(step, "the step");
        Assert.Near(20 * 10 * 5 + 10 * 10 * 7, Volume(step), 1e-9, "a step");
    }
}
