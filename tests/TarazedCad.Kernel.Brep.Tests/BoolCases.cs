using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Kernel.Brep;
using TarazedCad.Mathematics;

/// <summary>Pairs of bodies for the boolean tests: the everyday cases and the awkward ones.</summary>
internal static class BoolCases
{
    public static IEnumerable<(string Name, Shape A, Shape B)> All()
    {
        var b = K.Brep;
        Frame3d At(double x, double y, double z) => new(new Vec3d(x, y, z), Vec3d.UnitX, Vec3d.UnitY);
        var block = b.Box(Frame3d.XY, 40, 30, 10);
        yield return ("hole through a block", block, b.Cylinder(At(20, 15, -5), 5, 20));
        yield return ("blind hole", block, b.Cylinder(At(12, 15, 4), 5, 12));
        yield return ("boss on a block", block, b.Cylinder(At(20, 15, 10), 6, 8));
        yield return ("boss sunk into a block", block, b.Cylinder(At(20, 15, 6), 6, 12));
        yield return ("hole at the edge of a block", block, b.Cylinder(At(40, 15, -5), 5, 20));
        yield return ("two blocks, corner in corner", block, b.Box(At(20, 15, 5), 40, 30, 10));
        yield return ("block through a block", block, b.Box(At(10, -5, 3), 8, 40, 4));
        yield return ("pocket flush with the top", block, b.Box(At(10, 10, 5), 10, 10, 5));
        yield return ("block standing on a block", block, b.Box(At(10, 10, 10), 10, 10, 6));
        yield return ("block inside a block", block, b.Box(At(10, 10, 3), 10, 10, 4));
        yield return ("blocks apart", block, b.Box(At(60, 0, 0), 10, 10, 10));
        yield return ("turned block", block, b.Transform(b.Box(At(-6, -6, 2), 30, 12, 6), Mat4d.Translate(20, 15, 0) * Mat4d.Rotate(Vec3d.UnitZ, 0.5)));
        yield return ("tilted block", block, b.Transform(b.Box(At(-15, -5, -3), 30, 10, 6), Mat4d.Translate(20, 15, 9) * Mat4d.Rotate(new Vec3d(1, 2, 0).Normalized(), 0.4)));
        yield return ("ball on a corner", block, b.Sphere(new Vec3d(40, 30, 10), 8));
        yield return ("ball in the top face", block, b.Sphere(new Vec3d(20, 15, 10), 6));
        yield return ("ball inside a block", b.Box(Frame3d.XY, 40, 30, 20), b.Sphere(new Vec3d(20, 15, 10), 6));
        yield return ("countersink", block, b.Cone(At(20, 15, 6), 0, 6, 6));
        yield return ("cone through a block", block, b.Cone(At(20, 15, -4), 9, 2, 18));
        yield return ("ring half sunk in a block", block, b.Torus(At(20, 15, 10), 9, 2));
        yield return ("slanted hole", block, b.Transform(b.Cylinder(At(0, 0, -15), 4, 30), Mat4d.Translate(20, 15, 5) * Mat4d.Rotate(Vec3d.UnitY, 0.5)));
        var post = b.Cylinder(Frame3d.XY, 10, 20);
        yield return ("bore in a post", post, b.Cylinder(At(0, 0, -5), 4, 30));
        yield return ("blind bore in a post", post, b.Cylinder(At(0, 0, 8), 4, 20));
        yield return ("post with a wider collar", post, b.Cylinder(At(0, 0, 6), 14, 5));
        yield return ("two posts side by side, overlapping", post, b.Cylinder(At(12, 0, 3), 8, 20));
        yield return ("countersunk post", post, b.Cone(At(0, 0, 14), 2, 8, 6));
        yield return ("ball on top of a post", post, b.Sphere(new Vec3d(0, 0, 20), 7));
        yield return ("cross-drilled post", post, b.Transform(b.Cylinder(At(0, 0, -15), 4, 30), Mat4d.Translate(0, 0, 10) * Mat4d.Rotate(Vec3d.UnitX, Math.PI / 2)));
        yield return ("two balls", b.Sphere(Vec3d.Zero, 10), b.Sphere(new Vec3d(8, 3, 2), 7));
        yield return ("ball drilled through its centre", b.Sphere(Vec3d.Zero, 10), b.Transform(b.Cylinder(At(0, 0, -15), 4, 30), Mat4d.Rotate(new Vec3d(1, 1, 0).Normalized(), 0.7)));
        yield return ("ball near a corner", block, b.Sphere(new Vec3d(37, 26.5, 7), 8));
        yield return ("ball drilled off its centre", b.Sphere(Vec3d.Zero, 10), b.Cylinder(At(3, 2, -15), 3, 30));
        yield return ("post drilled across at a slant", post, b.Transform(b.Cylinder(At(0, 0, -20), 3, 40), Mat4d.Translate(1, 0, 10) * Mat4d.Rotate(new Vec3d(1, 0.3, 0).Normalized(), 1.0)));
        yield return ("cone across a post", post, b.Transform(b.Cone(At(0, 0, -15), 5, 2, 30), Mat4d.Translate(0, 1, 10) * Mat4d.Rotate(Vec3d.UnitY, Math.PI / 2)));
        // Bodies that are themselves results: a block with one hole, drilled again across that hole.
        var drilled = b.Boolean(BooleanOp.Subtract, b.Box(Frame3d.XY, 40, 30, 20), new[] { b.Cylinder(At(20, 15, -5), 6, 30) });
        yield return ("second hole across the first", drilled, b.Transform(b.Cylinder(At(0, 0, -30), 3, 60), Mat4d.Translate(20, 15, 10) * Mat4d.Rotate(Vec3d.UnitY, Math.PI / 2)));
        yield return ("pin in a drilled block", drilled, b.Cylinder(At(20, 15, 4), 4, 30));
        var plate = b.Extrude(new PlanarProfile(Frame3d.XY, Profiles.Slot().Region), 0, 5);
        yield return ("plate with a hole and a block", plate, b.Box(At(10, 4, -2), 12, 12, 9));
        // Bodies that touch (more of these, with their volumes worked out, in Touching).
        yield return ("post standing on a block's corner", block, b.Cylinder(At(40, 30, 10), 6, 8));
        yield return ("post standing on a block's edge", block, b.Cylinder(At(40, 15, 10), 6, 8));
        yield return ("blind hole on a block's edge line", block, b.Cylinder(At(40, 15, 4), 5, 6));
        yield return ("block corner on a post's axis", post, b.Box(At(0, 0, 5), 20, 20, 10));
        yield return ("block edge through a ball's centre", b.Sphere(Vec3d.Zero, 10), b.Box(At(0, -15, 0), 15, 30, 15));
        yield return ("cone tip on a block face", block, b.Cone(At(20, 15, 10), 0, 6, 6));
        yield return ("cone tip on a block corner", block, b.Cone(At(40, 30, 10), 0, 6, 6));
        yield return ("turned block, corner on an edge", block, b.Transform(b.Box(Frame3d.XY, 10, 10, 10), Mat4d.Translate(40, 15, 5) * Mat4d.Rotate(Vec3d.UnitZ, Math.PI / 4)));
        yield return ("turned block, edges crossing in the top", block, b.Transform(b.Box(Frame3d.XY, 20, 20, 10), Mat4d.Translate(40, 5, 0) * Mat4d.Rotate(Vec3d.UnitZ, Math.PI / 4)));
        yield return ("plate and a block against its flat end", plate, b.Box(At(-10, 0, 0), 10, 20, 5));
        yield return ("plate and a block across its round end", plate, b.Box(At(35, -5, 0), 10, 30, 5));
        yield return ("plate and a block touching its round end", plate, b.Box(At(40, 0, 0), 10, 20, 5));
        yield return ("ball and the same ball turned", b.Sphere(Vec3d.Zero, 10), b.Transform(b.Sphere(Vec3d.Zero, 10), Mat4d.Rotate(Vec3d.UnitX, 1.0)));
        // A cut that leaves two parts touching along a line.
        var stepped = b.Boolean(BooleanOp.Subtract, block, new[] { b.Box(At(20, 0, 5), 20, 30, 5) });
        yield return ("step and a block under its high side", stepped, b.Box(At(0, 0, 0), 20, 30, 5));
        yield return ("ring and a block", b.Revolve(new PlanarProfile(Frame3d.XY, Profiles.Rect(10, 0, 15, 4)), new Axis3d(Vec3d.Zero, Vec3d.UnitY), MathX.TwoPi), b.Box(At(5, -2, -3), 20, 8, 6));
    }

    /// <summary>Pairs that touch: corners on corners, corners on edges, edges along edges, faces in one plane.
    /// The volume of the two together, the first less the second, and the part in both, are given with each.</summary>
    public static IEnumerable<(string Name, Shape A, Shape B, double Join, double Cut, double Both)> Touching()
    {
        var b = K.Brep;
        Frame3d At(double x, double y, double z) => new(new Vec3d(x, y, z), Vec3d.UnitX, Vec3d.UnitY);
        var block = b.Box(Frame3d.XY, 40, 30, 10);
        yield return ("blocks side by side", block, b.Box(At(40, 0, 0), 20, 30, 10), 18000, 12000, 0);
        yield return ("small block against a side", block, b.Box(At(40, 5, 0), 20, 10, 10), 14000, 12000, 0);
        yield return ("blocks overlapping, sides flush", block, b.Box(At(30, 0, 0), 20, 30, 10), 15000, 9000, 3000);
        yield return ("block in a corner of a block", block, b.Box(At(30, 20, 0), 10, 10, 10), 12000, 11000, 1000);
        yield return ("block in a corner, standing proud", block, b.Box(At(30, 20, 5), 10, 10, 10), 12500, 11500, 500);
        yield return ("block past a corner", block, b.Box(At(30, 20, 0), 20, 20, 10), 15000, 11000, 1000);
        yield return ("block standing on an end, sides flush", block, b.Box(At(0, 0, 10), 10, 30, 15), 16500, 12000, 0);
        yield return ("step", block, b.Box(At(0, 0, 5), 20, 30, 10), 15000, 9000, 3000);
        yield return ("block along an edge of the top", block, b.Box(At(10, 0, 10), 20, 8, 6), 12960, 12000, 0);
        yield return ("notch from a top edge", block, b.Box(At(10, 0, 6), 20, 8, 4), 12000, 11360, 640);
        yield return ("slot across the top, end to end", block, b.Box(At(15, 0, 6), 10, 30, 4), 12000, 10800, 1200);
        yield return ("the same block twice", block, b.Box(Frame3d.XY, 40, 30, 10), 12000, 0, 12000);
        yield return ("half of a block", block, b.Box(Frame3d.XY, 20, 30, 10), 12000, 6000, 6000);
        double ring = 16000 - Math.PI * 2250, quarter = 1000;
        var plate = b.Boolean(BooleanOp.Subtract, b.Box(At(-20, -20, 0), 40, 40, 10), new[] { b.Cylinder(At(0, 0, -5), 15, 20) });
        // The corner block [10,20]² loses the part of the hole inside it: a quarter-disc corner beyond x, y = 10.
        double inHole = 10 * HoleInCorner(15, 10);
        yield return ("drilled plate and a block in its corner", plate, b.Box(At(10, 10, 0), 10, 10, 10), ring + inHole, ring - (quarter - inHole), quarter - inHole);
        yield return ("drilled plate and a block beside it", plate, b.Box(At(20, -20, 0), 10, 40, 10), ring + 4000, ring, 0);
        var post = b.Cylinder(Frame3d.XY, 10, 20);
        yield return ("post halved by a block", post, b.Box(At(0, -15, 0), 15, 30, 20), Math.PI * 1000 + 9000, Math.PI * 1000, Math.PI * 1000);
        yield return ("post and a block to its top and bottom", post, b.Box(At(-4, -4, 0), 8, 8, 20), Math.PI * 2000, Math.PI * 2000 - 1280, 1280);
        yield return ("blocks meeting along an edge", block, b.Box(At(40, 0, 10), 10, 30, 5), 13500, 12000, 0);
        yield return ("blocks meeting along part of an edge", block, b.Box(At(40, 10, 10), 10, 10, 5), 12500, 12000, 0);
        yield return ("blocks meeting at a corner", block, b.Box(At(40, 30, 10), 5, 5, 5), 12125, 12000, 0);
        var slabs = b.Split(block, new Plane3d(new Vec3d(15, 0, 0), Vec3d.UnitX));
        yield return ("two slabs of a block", slabs.Positive!, slabs.Negative!, 12000, 7500, 0);
        yield return ("ball on a corner", block, b.Sphere(new Vec3d(40, 30, 10), 8), 12000 + Math.PI * 512 * 7 / 6, 12000 - Math.PI * 512 / 6, Math.PI * 512 / 6);
        // Faces of the two bodies on one curved surface.
        double disc = Math.PI * 100;
        yield return ("post on a post of the same size", post, b.Cylinder(At(0, 0, 20), 10, 5), disc * 25, disc * 20, 0);
        yield return ("post on a post of the same size, turned", post, b.Transform(b.Cylinder(At(0, 0, 20), 10, 5), Mat4d.Rotate(Vec3d.UnitZ, 1.0)), disc * 25, disc * 20, 0);
        yield return ("the same post twice", post, b.Cylinder(Frame3d.XY, 10, 20), disc * 20, 0, disc * 20);
        yield return ("posts of one size overlapping", post, b.Cylinder(At(0, 0, 10), 10, 20), disc * 30, disc * 10, disc * 10);
        yield return ("posts of one size overlapping, turned", post, b.Transform(b.Cylinder(At(0, 0, 10), 10, 20), Mat4d.Rotate(Vec3d.UnitZ, 1.0)), disc * 30, disc * 10, disc * 10);
        yield return ("pin filling a hole", b.Boolean(BooleanOp.Subtract, block, new[] { b.Cylinder(At(20, 15, -5), 5, 20) }), b.Cylinder(At(20, 15, 0), 5, 10), 12000, 12000 - Math.PI * 250, 0);
        yield return ("pin filling a hole and standing proud, turned", b.Boolean(BooleanOp.Subtract, block, new[] { b.Cylinder(At(20, 15, -5), 5, 20) }), b.Transform(b.Cylinder(At(0, 0, 2), 5, 14), Mat4d.Translate(20, 15, 0) * Mat4d.Rotate(Vec3d.UnitZ, 2.0)), 12000 - Math.PI * 50 + Math.PI * 150, 12000 - Math.PI * 250, 0);
        var sleeve = b.Boolean(BooleanOp.Subtract, b.Cylinder(At(0, 0, 5), 14, 10), new[] { b.Transform(b.Cylinder(Frame3d.XY, 10, 30), Mat4d.Rotate(Vec3d.UnitZ, 2.0)) });
        yield return ("sleeve on a post", post, sleeve, disc * 20 + Math.PI * 960, disc * 20, 0);
        var halves = b.Split(post, new Plane3d(Vec3d.Zero, Vec3d.UnitX));
        yield return ("two halves of a post", halves.Positive!, halves.Negative!, disc * 20, disc * 10, 0);
        yield return ("half a post and a block on its flat", halves.Positive!, b.Box(At(-10, -10, 0), 10, 20, 20), disc * 10 + 4000, disc * 10, 0);
        yield return ("half a post and a quarter of it", halves.Positive!, b.Split(halves.Positive!, new Plane3d(Vec3d.Zero, Vec3d.UnitY)).Positive!, disc * 10, disc * 5, disc * 5);
        yield return ("half a post and a quarter beside it", halves.Positive!, b.Split(halves.Negative!, new Plane3d(Vec3d.Zero, Vec3d.UnitY)).Positive!, disc * 15, disc * 10, 0);
        var ball = b.Split(b.Sphere(Vec3d.Zero, 10), new Plane3d(Vec3d.Zero, Vec3d.UnitX));
        yield return ("two halves of a ball", ball.Positive!, ball.Negative!, Math.PI * 4000 / 3, Math.PI * 2000 / 3, 0);
        // A cone from radius 10 to 4 over 12, and the lower half of it (to radius 7 over 6).
        double whole = Math.PI * 12 * (100 + 40 + 16) / 3, lower = Math.PI * 6 * (100 + 70 + 49) / 3;
        yield return ("cone and its own lower part", b.Cone(Frame3d.XY, 10, 4, 12), b.Cone(Frame3d.XY, 10, 7, 6), whole, whole - lower, lower);
        yield return ("wedge on a block, edges shared", block, b.Extrude(new PlanarProfile(new Frame3d(new Vec3d(0, 30, 10), Vec3d.UnitX, Vec3d.UnitZ), new Region2d(new Loop2d(new LineSeg2d(new Vec2d(0, 0), new Vec2d(40, 0)), new LineSeg2d(new Vec2d(40, 0), new Vec2d(0, 12)), new LineSeg2d(new Vec2d(0, 12), new Vec2d(0, 0))))), 0, 30), 12000 + 7200, 12000, 0);
    }

    /// <summary>
    /// Pairs whose round faces only touch (a post lying on a plate, a ball in a bore of its own size) or cross only
    /// in part (pipes of one size, a hole breaking out of the side of a shaft). <c>Knife</c>: cutting the second from
    /// the first leaves a part that thins to nothing along a line, where its skin meets itself.
    /// </summary>
    public static IEnumerable<(string Name, Shape A, Shape B, bool Knife)> Round()
    {
        var b = K.Brep;
        Frame3d At(double x, double y, double z) => new(new Vec3d(x, y, z), Vec3d.UnitX, Vec3d.UnitY);
        // A cylinder lying along +X.
        Shape AlongX(double x, double y, double z, double r, double h) => b.Cylinder(new Frame3d(new Vec3d(x, y, z), Vec3d.UnitY, Vec3d.UnitZ), r, h);
        var block = b.Box(Frame3d.XY, 40, 30, 10);
        var post = b.Cylinder(Frame3d.XY, 10, 20);
        var plate = b.Extrude(new PlanarProfile(Frame3d.XY, Profiles.Slot().Region), 0, 5);
        var bored = b.Boolean(BooleanOp.Subtract, b.Box(At(-15, -15, 0), 30, 30, 20), new[] { b.Cylinder(At(0, 0, -5), 8, 30) });
        // Touching.
        yield return ("plate and a block touching its round end", plate, b.Box(At(40, 0, 0), 10, 20, 5), false);
        yield return ("post lying on a block", block, AlongX(5, 15, 15, 5, 30), false);
        yield return ("post lying in a block's top", block, AlongX(5, 15, 5, 5, 30), false);
        yield return ("post against a block's side", block, b.Cylinder(At(45, 15, 0), 5, 10), false);
        yield return ("taller post against a block's side", block, b.Cylinder(At(45, 15, -3), 5, 20), false);
        yield return ("posts side by side, touching", post, b.Cylinder(At(16, 0, 3), 6, 20), false);
        yield return ("post inside a post, touching", post, b.Cylinder(At(4, 0, 3), 6, 20), true);
        yield return ("post inside a post of the same height, touching", post, b.Cylinder(At(4, 0, 0), 6, 20), true);
        yield return ("ball in a bore of its size", bored, b.Sphere(new Vec3d(0, 0, 10), 8), false);
        yield return ("ball inside a post of its size", post, b.Sphere(new Vec3d(0, 0, 10), 10), false);
        yield return ("ball resting on a block", block, b.Sphere(new Vec3d(20, 15, 16), 6), false);
        yield return ("ball touching the top from inside", b.Box(Frame3d.XY, 40, 30, 20), b.Sphere(new Vec3d(20, 15, 14), 6), false);
        yield return ("two balls touching", b.Sphere(Vec3d.Zero, 10), b.Sphere(new Vec3d(16, 0, 0), 6), false);
        yield return ("ring lying on a block", block, b.Torus(At(20, 15, 12), 8, 2), false);
        yield return ("block with a corner on a post's seam", post, b.Box(At(0, 0, 5), 10, 10.0001, 10), false);
        yield return ("square peg touching a bore", bored, b.Box(At(-8, -3, 0), 16, 6, 20), false);
        // Crossing in part.
        var shaft = b.Cylinder(At(0, 0, -20), 10, 40);
        yield return ("cross of two equal pipes", shaft, AlongX(-20, 0, 0, 10, 40), false);
        yield return ("tee of two equal pipes", shaft, AlongX(0, 0, 0, 10, 20), false);
        yield return ("tee, the branch ending on the far wall", shaft, AlongX(-10, 0, 0, 10, 30), false);
        yield return ("equal pipes crossing at a slant", shaft, b.Transform(b.Cylinder(At(0, 0, -30), 10, 60), Mat4d.Rotate(Vec3d.UnitY, 1.0)), false);
        yield return ("elbow of two equal pipes", b.Cylinder(Frame3d.XY, 10, 30), AlongX(0, 0, 0, 10, 30), false);
        yield return ("hole breaking out of a shaft", shaft, AlongX(-20, 8, 0, 4, 40), false);
        yield return ("blind hole breaking out of a shaft", shaft, AlongX(0, 8, 0, 4, 20), false);
        yield return ("hole just breaking out of a shaft", shaft, AlongX(-20, 6.5, 0, 4, 40), false);
        yield return ("big hole across a shaft, off centre", shaft, AlongX(-20, 7, 0, 8, 40), false);
        yield return ("bigger pipe across a shaft", shaft, AlongX(-20, 3, 0, 12, 40), false);
        yield return ("hole breaking out of a ball", b.Sphere(Vec3d.Zero, 10), AlongX(-20, 7, 0, 5, 40), false);
        yield return ("cone breaking out of a shaft", shaft, b.Transform(b.Cone(At(0, 0, -20), 6, 2, 40), Mat4d.Translate(0, 7, 0) * Mat4d.Rotate(Vec3d.UnitY, Math.PI / 2)), false);
        yield return ("hole breaking out of a cone", b.Cone(At(0, 0, -10), 12, 4, 20), AlongX(-20, 6, 0, 4, 40), false);
        yield return ("equal pipes passing each other", shaft, AlongX(-20, 6, 0, 10, 40), false);
        // Flat faces cutting cones along hyperbolas and parabolas, and rings at a slant.
        var cone = b.Cone(Frame3d.XY, 10, 2, 16);
        var ring = b.Torus(Frame3d.XY, 12, 3);
        yield return ("countersink at a plate's edge", b.Box(At(-20, -15, 0), 40, 30, 6), b.Cone(At(20, 0, 2), 2, 6, 4), false);
        yield return ("cone standing against a block", cone, b.Box(At(4, -12, 0), 10, 24, 20), false);
        yield return ("cone and a slanted block", cone, b.Transform(b.Box(At(0, -12, 0), 12, 24, 30), Mat4d.Translate(4, 0, 0) * Mat4d.Rotate(Vec3d.UnitY, 0.3)), false);
        yield return ("ring and a slanted block", ring, b.Transform(b.Box(At(-20, -20, 0), 40, 40, 10), Mat4d.Rotate(Vec3d.UnitX, 0.4)), false);
        yield return ("ring and a block across one side", ring, b.Transform(b.Box(At(8, -6, -5), 10, 12, 10), Mat4d.Rotate(Vec3d.UnitZ, 0.3) * Mat4d.Rotate(Vec3d.UnitX, 0.2)), false);
        yield return ("ring with a flat milled on it", ring, b.Box(At(13.5, -10, -5), 5, 20, 10), false);
    }

    /// <summary>Area of the part of the square [c, ∞)² inside a circle of radius r about the origin (c below r/√2).</summary>
    private static double HoleInCorner(double r, double c)
    {
        // ∫ from c to √(r²−c²) of (√(r²−x²) − c) dx.
        double x1 = Math.Sqrt(r * r - c * c);
        double F(double x) => 0.5 * (x * Math.Sqrt(r * r - x * x) + r * r * Math.Asin(x / r));
        return F(x1) - F(c) - c * (x1 - c);
    }
}
