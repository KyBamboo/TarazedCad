using System.Globalization;
using TarazedCad.Core.Eval;
using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Mathematics;

namespace TarazedCad.Core.Features;

// Hollow primitives with walls inside them: the hollow Cylinder (a tube, a cup, a cover, a sealed can) and the inner
// walls of a hollow Cylinder or Dome (a tube inside the tube, a dome inside the dome: an igloo's layers).
//
// THE RULE for an inner wall, the same for every shape: it is the same kind of shape, made to fit the space inside
// the wall outside it with its Gap left clear all round. Where the shape is open (a tube's ends, a cup's mouth, a
// dome's base) the inner wall ends flush with the wall outside it, on the same plane; where it is closed (a cup's
// floor, a cover's top) the Gap is left there too. So a cover inside a cover stands on the same base plane with the
// Gap above its top, and a cup inside a cup has its mouth level with the outer cup's and its floor the Gap above
// the outer cup's floor. (Floors on one plane would run the inner cup's floor through the outer cup's.)
//
// Each wall is a body of its own (the author's ruling: a shell inside another is a separate part).

/// <summary>A feature whose hollow shape can have more walls inside it, kept as text (see <see cref="InnerWallList"/>).</summary>
public interface IInnerWalls
{
    /// <summary>The inner walls as text, outermost first: "gap thickness; gap thickness" in mm. Empty for none.</summary>
    string InnerWalls { get; set; }
    /// <summary>The outer wall's thickness (what a first inner wall is started from in the dialog).</summary>
    Expressions.Expr WallThickness { get; }
}

/// <summary>One inner wall: the clear space to the wall outside it, and its own thickness (mm).</summary>
public readonly record struct InnerWall(double Gap, double Thickness);

/// <summary>
/// The inner walls as they are kept and as a script writes them: one "gap thickness" pair in mm to a wall, with ';'
/// between walls, the outermost first ("5 2; 3 1.5" is a wall 2 thick with 5 clear outside it, then one 1.5 thick with
/// 3 clear outside that). The dialog shows them as rows (the window's WallRows) and writes this text back.
/// </summary>
public static class InnerWallList
{
    public const string Help = "Walls inside the wall, outermost first, each a body of its own: 'gap thickness' in mm with ';' between walls. Example: 5 2; 3 1.5";

    /// <summary>Reads the text; a plain sentence (a <see cref="FeatureException"/>) when it cannot be read.</summary>
    public static List<InnerWall> Parse(string? text)
    {
        var walls = new List<InnerWall>();
        if (string.IsNullOrWhiteSpace(text)) return walls;
        int n = 0;
        foreach (var part in text.Split(';', StringSplitOptions.TrimEntries))
        {
            n++;
            if (part.Length == 0) continue; // "5 2;" with nothing after the last ';'
            // (A "mm" standing by itself after a number is let through: people write it.)
            var words = part.Split(new[] { ' ', '\t', ',' }, StringSplitOptions.RemoveEmptyEntries).Where(w => !w.Equals("mm", StringComparison.OrdinalIgnoreCase)).ToArray();
            if (words.Length != 2 || !Number(words[0], out var gap) || !Number(words[1], out var thickness))
                throw new FeatureException($"Inner Walls: wall {n} reads '{part}'. Write each wall as its gap and its thickness in mm, as in '5 2; 3 1.5'.");
            walls.Add(new InnerWall(gap, thickness));
        }
        return walls;
    }

    private static bool Number(string s, out double v)
    {
        // (A trailing "mm" is let through: people write it.)
        if (s.EndsWith("mm", StringComparison.OrdinalIgnoreCase)) s = s[..^2];
        return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) && double.IsFinite(v);
    }

    public static string Format(IEnumerable<InnerWall> walls) =>
        string.Join("; ", walls.Select(w => $"{Num(w.Gap)} {Num(w.Thickness)}"));

    private static string Num(double v) => v.ToString("0.######", CultureInfo.InvariantCulture);

    /// <summary>
    /// The checks every shape shares, in the words the dialog shows: a gap cannot be negative, a wall must have a
    /// thickness, and the two together must be less than <paramref name="room"/> (the radius of the space inside the
    /// wall outside this one), so that the wall has a hollow of its own. <paramref name="n"/> counts from 1.
    /// </summary>
    public static void Check(int n, InnerWall w, double room, string roomIs)
    {
        if (w.Gap < 0) throw new FeatureException($"Gap {n} cannot be less than 0.");
        if (!(w.Thickness > 0)) throw new FeatureException($"Thickness {n} must be more than 0.");
        if (!(w.Gap + w.Thickness < room - 1e-9))
        {
            double most = room - w.Gap;
            throw new FeatureException(most > 1e-9
                ? $"Gap {n} and Thickness {n} leave no room: together they must be less than {Mm(room)} ({roomIs}). With this gap, Thickness {n} must be less than {Mm(most)}."
                : $"Gap {n} and Thickness {n} leave no room: together they must be less than {Mm(room)} ({roomIs}).");
        }
    }

    /// <summary>What the space inside wall <paramref name="n"/>'s outer neighbour is called (n counts inner walls from 1).</summary>
    public static string RoomInside(int n) => n == 1 ? "the radius of the space inside the outer wall" : $"the radius of the space inside inner wall {n - 1}";

    internal static string Mm(double v) => $"{v:0.###} mm";

    /// <summary>Notes for the dialog that are the same for every shape: which walls touch, and what becomes of the walls.</summary>
    public static string? Note(string? text, FeatureOperation operation)
    {
        List<InnerWall> walls;
        try { walls = Parse(text); } catch (FeatureException) { return null; }
        if (walls.Count == 0) return null;
        string count = walls.Count == 1 ? "1 inner wall" : $"{walls.Count} inner walls";
        string note = operation switch
        {
            FeatureOperation.NewBody => $"{count}: every wall is a body of its own.",
            FeatureOperation.Join => $"{count}: every wall is joined to the bodies it meets (a wall that meets none is a body of its own).",
            FeatureOperation.Cut => $"{count}: every wall is cut from the bodies.",
            _ => $"{count}: what the bodies have in common with the walls is kept.",
        };
        var touching = Enumerable.Range(0, walls.Count).Where(i => walls[i].Gap == 0).Select(i => (i + 1).ToString()).ToList();
        if (touching.Count == 1) note += $" Gap 0: inner wall {touching[0]} touches the wall outside it.";
        else if (touching.Count > 1) note += $" Gap 0: inner walls {string.Join(", ", touching)} each touch the wall outside them.";
        return note;
    }

    /// <summary>
    /// Puts the walls into the model. One wall goes the usual way. Several: as New Body each is a body of its own,
    /// the outer one named as any body is and the inner ones after it ("Body3 inner 1"); for Join, Cut and Intersect
    /// they are one tool, so every wall is joined to, cut from or kept in common with the bodies.
    /// </summary>
    public static void Apply(EvalContext ctx, IReadOnlyList<Shape> walls, FeatureOperation operation, IReadOnlyList<string> targets)
    {
        if (walls.Count == 1) { ctx.ApplyOperation(walls[0], operation, targets); return; }
        if (operation == FeatureOperation.NewBody)
        {
            // (Added one by one, not as one tool: walls that touch at a gap of 0 stay bodies of their own.)
            EvalBody? outer = null;
            for (int i = 0; i < walls.Count; i++)
            {
                var local = ctx.WorldToComponent(walls[i], ctx.Feature.ComponentId);
                var body = ctx.AddBody(local, name: outer == null ? null : $"{outer.DefaultName} inner {i}");
                outer ??= body;
            }
            return;
        }
        ctx.ApplyOperation(ctx.Kernel.Compound(walls), operation, targets);
    }
}

/// <summary>Which ends of a hollow Cylinder are closed.</summary>
public enum CylinderEnds
{
    /// <summary>A tube.</summary>
    OpenBoth,
    /// <summary>A cup: closed at the low end along the axis, open at the high end.</summary>
    ClosedBottom,
    /// <summary>A cover, as a hollow dome is: open at the low end, closed at the high end.</summary>
    ClosedTop,
    /// <summary>A sealed can, its hollow shut inside.</summary>
    ClosedBoth,
}

/// <summary>
/// The hollow cylinder and its inner walls, in a base frame (origin at the middle of the low end, Z along the axis).
/// </summary>
public static class TubeGeometry
{
    /// <summary>One wall: its outside radius, its thickness, where it begins and ends along the axis, and how thick its closed ends are (0 for an open end).</summary>
    public sealed record Wall(double Radius, double Thickness, double Bottom, double Top, double EndBottom, double EndTop)
    {
        public double Inside => Radius - Thickness;
        /// <summary>Volume by formula: the cylinder less its hollow.</summary>
        public double Volume => Math.PI * (Radius * Radius * (Top - Bottom) - Inside * Inside * (Top - Bottom - EndBottom - EndTop));
    }

    public static bool ClosedBottom(CylinderEnds e) => e is CylinderEnds.ClosedBottom or CylinderEnds.ClosedBoth;
    public static bool ClosedTop(CylinderEnds e) => e is CylinderEnds.ClosedTop or CylinderEnds.ClosedBoth;

    /// <summary>
    /// Works out every wall of a hollow cylinder of outside radius <paramref name="r"/> and height <paramref name="h"/>
    /// (both positive), or refuses in a sentence that says the most that fits. Every wall's closed end is
    /// <paramref name="endThickness"/> thick, the inner walls' as the outer one's; null: as thick as the outer wall.
    /// </summary>
    public static List<Wall> Plan(double r, double h, double wall, CylinderEnds ends, double? endThickness, IReadOnlyList<InnerWall> inner)
    {
        bool cb = ClosedBottom(ends), ct = ClosedTop(ends);
        int closed = (cb ? 1 : 0) + (ct ? 1 : 0);
        if (!(wall > 0)) throw new FeatureException("Wall Thickness must be positive.");
        if (!(wall < r - 1e-9)) throw new FeatureException($"Wall Thickness must be less than {InnerWallList.Mm(r)} (the radius).");
        if (endThickness is { } typed && closed > 0)
        {
            if (!(typed > 0)) throw new FeatureException("End Thickness must be positive.");
            if (!(typed * closed < h - 1e-9))
                throw new FeatureException($"End Thickness must be less than {InnerWallList.Mm(h / closed)} ({(closed == 2 ? "half the height" : "the height")}).");
        }
        double e0 = closed == 0 ? 0 : endThickness ?? wall;
        if (closed > 0 && !(e0 * closed < h - 1e-9))
            throw new FeatureException($"Wall Thickness must be less than {InnerWallList.Mm(h / closed)} ({(closed == 2 ? "half the height" : "the height")}: a closed end is as thick as the wall unless End Thickness says otherwise).");
        var walls = new List<Wall> { new(r, wall, 0, h, cb ? e0 : 0, ct ? e0 : 0) };
        for (int i = 0; i < inner.Count; i++)
        {
            int n = i + 1;
            var outside = walls[^1];
            InnerWallList.Check(n, inner[i], outside.Inside, InnerWallList.RoomInside(n));
            double g = inner[i].Gap, t = inner[i].Thickness;
            // Open ends flush with the wall outside; closed ends the gap in from its closed ends.
            double bottom = cb ? outside.Bottom + outside.EndBottom + g : outside.Bottom;
            double top = ct ? outside.Top - outside.EndTop - g : outside.Top;
            // (One End Thickness for every wall: a cap that took its own wall's thickness would jump when the two
            // were told apart by anything but a state.)
            double e = e0;
            // The height it has to fit into: the inside of the wall outside it, from closed end to closed end (or to
            // the open end). Each closed end of this wall takes its own thickness and the gap beyond it. What does
            // not fit is refused with the most that does.
            double span = (outside.Top - outside.EndTop) - (outside.Bottom + outside.EndBottom);
            if (closed > 0 && !(e * closed < span - 1e-9))
                throw new FeatureException($"{(endThickness.HasValue ? "End Thickness" : "Wall Thickness (which End Thickness follows)")} must be less than {InnerWallList.Mm(span / closed)}: inner wall {n} has {InnerWallList.Mm(span)} of height inside the wall outside it, and {(closed == 2 ? "each of its two closed ends" : "its closed end")} is that thick.");
            if (closed > 0 && !((g + e) * closed < span - 1e-9))
                throw new FeatureException($"Gap {n} must be less than {InnerWallList.Mm(span / closed - e)}: inner wall {n} has {InnerWallList.Mm(span)} of height inside the wall outside it, for {(closed == 2 ? $"its two closed ends ({InnerWallList.Mm(e)} each) and the gap beyond each" : $"its closed end ({InnerWallList.Mm(e)}) and the gap beyond it")}.");
            walls.Add(new Wall(outside.Inside - g, t, bottom, top, cb ? e : 0, ct ? e : 0));
        }
        return walls;
    }

    /// <summary>
    /// One wall as a solid in frame <paramref name="f"/>: turned from its cross-section (a rectangle for a tube, an L
    /// for a cup or a cover), so its faces are the two cylinders and the flat ends and nothing else; a sealed can is
    /// the cylinder with the hollow taken out of its middle.
    /// </summary>
    public static Shape Build(IGeometryKernel k, Frame3d f, Wall w)
    {
        double r = w.Radius, ri = w.Inside, z0 = w.Bottom, z1 = w.Top, a = z0 + w.EndBottom, b = z1 - w.EndTop;
        if (w.EndBottom > 0 && w.EndTop > 0)
        {
            var solid = k.Cylinder(f.Offset(z0), r, z1 - z0);
            var hollow = k.Cylinder(f.Offset(a), ri, b - a);
            return k.Boolean(BooleanOp.Subtract, solid, new[] { hollow });
        }
        // Cross-section in the plane through the axis: x out from the axis, y along it.
        Vec2d[] p = w.EndBottom > 0 ? new[] { new Vec2d(0, z0), new Vec2d(r, z0), new Vec2d(r, z1), new Vec2d(ri, z1), new Vec2d(ri, a), new Vec2d(0, a) }
            : w.EndTop > 0 ? new[] { new Vec2d(ri, z0), new Vec2d(r, z0), new Vec2d(r, z1), new Vec2d(0, z1), new Vec2d(0, b), new Vec2d(ri, b) }
            : new[] { new Vec2d(ri, z0), new Vec2d(r, z0), new Vec2d(r, z1), new Vec2d(ri, z1) };
        var segs = new Curve2d[p.Length];
        for (int i = 0; i < p.Length; i++) segs[i] = new LineSeg2d(p[i], p[(i + 1) % p.Length]);
        var pf = new Frame3d(f.Origin, f.XDir, f.ZDir);
        return k.Revolve(new PlanarProfile(pf, new Region2d(new Loop2d(segs)).Normalized()), new Axis3d(f.Origin, f.ZDir), MathX.TwoPi);
    }
}
