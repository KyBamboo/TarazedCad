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
    /// <param name="names">The surfaces of each wall with their names (v196), in the walls' order.</param>
    public static void Apply(EvalContext ctx, IReadOnlyList<Shape> walls, FeatureOperation operation, IReadOnlyList<string> targets, IReadOnlyList<IReadOnlyList<NamedSurface>> names)
    {
        string id = ctx.Feature.Id;
        ctx.Tool = ToolNames.BySurface(id, walls[0], names[0]);
        if (walls.Count == 1) { ctx.ApplyOperation(walls[0], operation, targets); return; }
        if (operation == FeatureOperation.NewBody)
        {
            // (Added one by one, not as one tool: walls that touch at a gap of 0 stay bodies of their own.)
            EvalBody? outer = null;
            for (int i = 0; i < walls.Count; i++)
            {
                var local = ctx.WorldToComponent(walls[i], ctx.Feature.ComponentId);
                ctx.Tool = ToolNames.BySurface(id, walls[i], names[i]);
                var body = ctx.AddBody(local, name: outer == null ? null : $"{outer.DefaultName} inner {i}");
                outer ??= body;
            }
            return;
        }
        var whole = ctx.Kernel.Compound(walls);
        ctx.Tool = ToolNames.BySurface(id, whole, names.SelectMany(n => n).ToList());
        ctx.ApplyOperation(whole, operation, targets);
    }
}

/// <summary>
/// The names of a hollow primitive's faces (v196). The outer wall's are those the solid shape has, so a pick on the
/// outside holds when Hollow is turned on or off; its hollow's are "in:...", an inner wall's "w1:..." and "w1:in:...".
/// </summary>
internal static class WallNames
{
    public static string Of(int wall) => wall == 0 ? "" : $"w{wall}:";

    /// <summary>
    /// The flat ends of a wall standing in frame <paramref name="f"/> from its low end: "base" and "far", and inside at
    /// closed ends "in:base" and "in:far". <paramref name="hung"/>: made with a negative height, so that the base (where
    /// the shape is placed) is the high end.
    /// </summary>
    public static IEnumerable<NamedSurface> Ends(string w, Frame3d f, HollowHeights.Span s, bool hung)
    {
        string low = hung ? "far" : "base", high = hung ? "base" : "far";
        yield return ToolNames.Level(w + low, f, s.Bottom);
        yield return ToolNames.Level(w + high, f, s.Top);
        if (s.EndBottom > 0) yield return ToolNames.Level($"{w}in:{low}", f, s.Bottom + s.EndBottom);
        if (s.EndTop > 0) yield return ToolNames.Level($"{w}in:{high}", f, s.Top - s.EndTop);
    }

    /// <summary>The four sides of a box, half its length and width given.</summary>
    public static IEnumerable<NamedSurface> Sides(string w, Frame3d f, double l, double b)
    {
        yield return ToolNames.Side(w + "x+", f, f.XDir, l);
        yield return ToolNames.Side(w + "x-", f, -f.XDir, l);
        yield return ToolNames.Side(w + "y+", f, f.YDir, b);
        yield return ToolNames.Side(w + "y-", f, -f.YDir, b);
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
/// Where each wall of a hollow primitive begins and ends along its axis, and how thick its closed ends are: the same
/// for the Cylinder, the Box and the Cone. The outer wall runs from 0 to the height; an inner wall is flush with the
/// wall outside it at an open end and the gap in from its closed end otherwise; every closed end is End Thickness thick
/// (the outer wall's thickness while End Thickness follows it). What does not fit is refused with the most that does.
/// </summary>
public static class HollowHeights
{
    /// <summary>A wall's extent along the axis (from the low end), and its closed ends' thicknesses (0 for an open end).</summary>
    public readonly record struct Span(double Bottom, double Top, double EndBottom, double EndTop);

    /// <summary>
    /// The outer wall's span over height <paramref name="h"/>, and the thickness every closed end has: the typed End
    /// Thickness, else the wall's. Refuses what leaves no hollow along the axis.
    /// </summary>
    public static (Span Outer, double EndThickness) Outer(double h, double wall, CylinderEnds ends, double? endThickness)
    {
        bool cb = TubeGeometry.ClosedBottom(ends), ct = TubeGeometry.ClosedTop(ends);
        int closed = (cb ? 1 : 0) + (ct ? 1 : 0);
        if (endThickness is { } typed && closed > 0)
        {
            if (!(typed > 0)) throw new FeatureException("End Thickness must be positive.");
            if (!(typed * closed < h - 1e-9))
                throw new FeatureException($"End Thickness must be less than {InnerWallList.Mm(h / closed)} ({(closed == 2 ? "half the height" : "the height")}).");
        }
        double e0 = closed == 0 ? 0 : endThickness ?? wall;
        if (closed > 0 && !(e0 * closed < h - 1e-9))
            throw new FeatureException($"Wall Thickness must be less than {InnerWallList.Mm(h / closed)} ({(closed == 2 ? "half the height" : "the height")}: a closed end is as thick as the wall unless End Thickness says otherwise).");
        return (new Span(0, h, cb ? e0 : 0, ct ? e0 : 0), e0);
    }

    /// <summary>
    /// Inner wall <paramref name="n"/>'s span inside the wall whose span is <paramref name="outside"/>, with gap
    /// <paramref name="g"/> left at its closed ends and every closed end <paramref name="e"/> thick.
    /// </summary>
    public static Span Inner(int n, Span outside, double g, double e, CylinderEnds ends, bool endTyped)
    {
        bool cb = TubeGeometry.ClosedBottom(ends), ct = TubeGeometry.ClosedTop(ends);
        int closed = (cb ? 1 : 0) + (ct ? 1 : 0);
        // Open ends flush with the wall outside; closed ends the gap in from its closed ends.
        double bottom = cb ? outside.Bottom + outside.EndBottom + g : outside.Bottom;
        double top = ct ? outside.Top - outside.EndTop - g : outside.Top;
        // (One End Thickness for every wall: a cap that took its own wall's thickness would jump when the two were
        // told apart by anything but a state.)
        // The height it has to fit into: the inside of the wall outside it, from closed end to closed end (or to the
        // open end). Each closed end of this wall takes its own thickness and the gap beyond it. What does not fit is
        // refused with the most that does.
        double span = (outside.Top - outside.EndTop) - (outside.Bottom + outside.EndBottom);
        if (closed > 0 && !(e * closed < span - 1e-9))
            throw new FeatureException($"{(endTyped ? "End Thickness" : "Wall Thickness (which End Thickness follows)")} must be less than {InnerWallList.Mm(span / closed)}: inner wall {n} has {InnerWallList.Mm(span)} of height inside the wall outside it, and {(closed == 2 ? "each of its two closed ends" : "its closed end")} is that thick.");
        if (closed > 0 && !((g + e) * closed < span - 1e-9))
            throw new FeatureException($"Gap {n} must be less than {InnerWallList.Mm(span / closed - e)}: inner wall {n} has {InnerWallList.Mm(span)} of height inside the wall outside it, for {(closed == 2 ? $"its two closed ends ({InnerWallList.Mm(e)} each) and the gap beyond each" : $"its closed end ({InnerWallList.Mm(e)}) and the gap beyond it")}.");
        return new Span(bottom, top, cb ? e : 0, ct ? e : 0);
    }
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
        if (!(wall > 0)) throw new FeatureException("Wall Thickness must be positive.");
        if (!(wall < r - 1e-9)) throw new FeatureException($"Wall Thickness must be less than {InnerWallList.Mm(r)} (the radius).");
        var (span, e0) = HollowHeights.Outer(h, wall, ends, endThickness);
        var walls = new List<Wall> { new(r, wall, span.Bottom, span.Top, span.EndBottom, span.EndTop) };
        for (int i = 0; i < inner.Count; i++)
        {
            int n = i + 1;
            var outside = walls[^1];
            InnerWallList.Check(n, inner[i], outside.Inside, InnerWallList.RoomInside(n));
            var at = HollowHeights.Inner(n, new HollowHeights.Span(outside.Bottom, outside.Top, outside.EndBottom, outside.EndTop), inner[i].Gap, e0, ends, endThickness.HasValue);
            walls.Add(new Wall(outside.Inside - inner[i].Gap, inner[i].Thickness, at.Bottom, at.Top, at.EndBottom, at.EndTop));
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

/// <summary>
/// The hollow box and its inner walls, in a base frame (origin at the middle of the low end, Z along the axis): a wall
/// the same thickness on all four sides, its hollow a smaller box with the outside's square corners; the ends along the
/// axis open or closed as a cylinder's are. An inner wall is a box inside the hollow with its Gap clear on every side
/// (and at its closed ends; open ends flush), so the rule of HollowWalls.cs holds for the box too.
/// </summary>
public static class BoxGeometry
{
    /// <summary>One wall: half its outside length and width, its thickness, and where it begins and ends along the axis with its closed ends' thicknesses.</summary>
    public sealed record Wall(double HalfLength, double HalfWidth, double Thickness, HollowHeights.Span Span)
    {
        public double InsideHalfLength => HalfLength - Thickness;
        public double InsideHalfWidth => HalfWidth - Thickness;
        /// <summary>Volume by formula: the box less its hollow.</summary>
        public double Volume => 4 * (HalfLength * HalfWidth * (Span.Top - Span.Bottom) - InsideHalfLength * InsideHalfWidth * (Span.Top - Span.Bottom - Span.EndBottom - Span.EndTop));
    }

    /// <summary>What the space inside wall <paramref name="n"/>'s outer neighbour is measured by (n counts inner walls from 1).</summary>
    public static string RoomInside(int n) => n == 1 ? "half the narrower side of the space inside the outer wall" : $"half the narrower side of the space inside inner wall {n - 1}";

    /// <summary>
    /// Every wall of a hollow box <paramref name="l"/> × <paramref name="w"/> × <paramref name="h"/> (all positive), or a
    /// refusal in a sentence that says the most that fits. Closed ends are <paramref name="endThickness"/> thick, every
    /// wall's alike; null: as thick as the outer wall.
    /// </summary>
    public static List<Wall> Plan(double l, double w, double h, double wall, CylinderEnds ends, double? endThickness, IReadOnlyList<InnerWall> inner)
    {
        double half = Math.Min(l, w) / 2;
        if (!(wall > 0)) throw new FeatureException("Wall Thickness must be positive.");
        if (!(wall < half - 1e-9)) throw new FeatureException($"Wall Thickness must be less than {InnerWallList.Mm(half)} (half the narrower side).");
        var (span, e0) = HollowHeights.Outer(h, wall, ends, endThickness);
        var walls = new List<Wall> { new(l / 2, w / 2, wall, span) };
        for (int i = 0; i < inner.Count; i++)
        {
            int n = i + 1;
            var outside = walls[^1];
            InnerWallList.Check(n, inner[i], Math.Min(outside.InsideHalfLength, outside.InsideHalfWidth), RoomInside(n));
            var at = HollowHeights.Inner(n, outside.Span, inner[i].Gap, e0, ends, endThickness.HasValue);
            walls.Add(new Wall(outside.InsideHalfLength - inner[i].Gap, outside.InsideHalfWidth - inner[i].Gap, inner[i].Thickness, at));
        }
        return walls;
    }

    /// <summary>
    /// One wall as a solid in frame <paramref name="f"/>: its box less the box of its hollow. At an open end the hollow's
    /// box reaches a wall's height past it, so the cut goes clean through with no face lying on another.
    /// </summary>
    public static Shape Build(IGeometryKernel k, Frame3d f, Wall w)
    {
        double z0 = w.Span.Bottom, z1 = w.Span.Top, clear = z1 - z0;
        double a = w.Span.EndBottom > 0 ? z0 + w.Span.EndBottom : z0 - clear;
        double b = w.Span.EndTop > 0 ? z1 - w.Span.EndTop : z1 + clear;
        var outer = k.Box(Corner(f, w.HalfLength, w.HalfWidth, z0), 2 * w.HalfLength, 2 * w.HalfWidth, z1 - z0);
        var hollow = k.Box(Corner(f, w.InsideHalfLength, w.InsideHalfWidth, a), 2 * w.InsideHalfLength, 2 * w.InsideHalfWidth, b - a);
        return k.Boolean(BooleanOp.Subtract, outer, new[] { hollow });
    }

    private static Frame3d Corner(Frame3d f, double halfLength, double halfWidth, double z) =>
        new(f.PointAt(-halfLength, -halfWidth) + f.ZDir * z, f.XDir, f.YDir);
}

/// <summary>
/// The hollow cone (or truncated cone) and its inner walls, in a base frame (origin at the middle of the base, Z along
/// the axis). Every surface is the cone's slanted side moved in square to itself by a depth: its radius at height z is
/// r(z) − depth·L/h (L the slanted side's length, h the height), so every wall and every gap is the same thickness all
/// along the slant; a surface that reaches the axis ends in a point of its own. A pointed end is closed by its point,
/// whatever Ends says, and the walls' points stand one inside another there with their gaps between them; a flat end is
/// open or closed as a cylinder's is.
/// </summary>
public static class ConeGeometry
{
    /// <summary>The cone: base and top radius (one may be 0, a point) and height.</summary>
    public readonly record struct Outline(double R1, double R2, double H)
    {
        public double Slant => Math.Sqrt((R1 - R2) * (R1 - R2) + H * H);
        /// <summary>The radius a surface loses for each mm it lies in from the side, measured square to it (L/h).</summary>
        public double PerDepth => Slant / H;
        /// <summary>The radius at height z of the surface <paramref name="depth"/> in from the side.</summary>
        public double Radius(double depth, double z) => R1 + (R2 - R1) * z / H - depth * PerDepth;
        /// <summary>How deep the axis lies under the side at height z, measured square to the side.</summary>
        public double AxisDepth(double z) => (R1 + (R2 - R1) * z / H) / PerDepth;
        /// <summary>The height at which the surface <paramref name="depth"/> in reaches the axis (NaN for straight sides, which never do).</summary>
        public double PointAt(double depth) => R1 == R2 ? double.NaN : (R1 * H - depth * Slant) / (R1 - R2);
        public bool BasePoint => R1 <= 0;
        public bool TopPoint => R2 <= 0;
    }

    /// <summary>One wall: the depths of its outside and inside surfaces in from the cone's side, and where it begins and ends along the axis with its closed ends' thicknesses.</summary>
    public sealed record Wall(double Out, double In, HollowHeights.Span Span);

    /// <summary>The ends as they are used: a pointed end counts as neither open nor closed by a cap (its point closes it).</summary>
    public static CylinderEnds Flat(Outline c, CylinderEnds ends)
    {
        bool cb = TubeGeometry.ClosedBottom(ends) && !c.BasePoint, ct = TubeGeometry.ClosedTop(ends) && !c.TopPoint;
        return cb && ct ? CylinderEnds.ClosedBoth : cb ? CylinderEnds.ClosedBottom : ct ? CylinderEnds.ClosedTop : CylinderEnds.OpenBoth;
    }

    /// <summary>
    /// Every wall of the hollow cone, or a refusal in a sentence that says the most that fits. Closed flat ends are
    /// <paramref name="endThickness"/> thick, every wall's alike; null: as thick as the outer wall.
    /// </summary>
    public static List<Wall> Plan(Outline c, double wall, CylinderEnds ends, double? endThickness, IReadOnlyList<InnerWall> inner)
    {
        var flat = Flat(c, ends);
        bool baseWide = c.R1 >= c.R2;
        string wideEnd = baseWide ? "base" : "top";
        double wide = c.AxisDepth(baseWide ? 0 : c.H);
        if (!(wall > 0)) throw new FeatureException("Wall Thickness must be positive.");
        if (!(wall < wide - 1e-9))
            throw new FeatureException($"Wall Thickness must be less than {InnerWallList.Mm(wide)} (how far the slanted side stands from the axis at the {wideEnd}, measured square to the side).");
        foreach (var (z, end) in OpenEnds(c, flat))
            if (!(wall < c.AxisDepth(z) - 1e-9))
                throw new FeatureException($"Wall Thickness must be less than {InnerWallList.Mm(c.AxisDepth(z))} for the {end} to stay open (how far the slanted side stands from the axis there, measured square to the side), or close the {end}.");
        var (span, e0) = HollowHeights.Outer(c.H, wall, flat, endThickness);
        var walls = new List<Wall> { new(0, wall, span) };
        HasHollow(c, walls[0], 0, endThickness.HasValue);
        for (int i = 0; i < inner.Count; i++)
        {
            int n = i + 1;
            var outside = walls[^1];
            string inside = n == 1 ? "the inside of the outer wall" : $"the inside of inner wall {n - 1}";
            InnerWallList.Check(n, inner[i], wide - outside.In, $"how far {inside} stands from the axis at the {wideEnd}, measured square to the side");
            double o = outside.In + inner[i].Gap, d = o + inner[i].Thickness;
            foreach (var (z, end) in OpenEnds(c, flat))
                if (!(d < c.AxisDepth(z) - 1e-9))
                    throw new FeatureException($"Gap {n} and Thickness {n} leave no room at the {end}, which is open: together they must be less than {InnerWallList.Mm(c.AxisDepth(z) - outside.In)} (how far {inside} stands from the axis there, measured square to the side).");
            var at = HollowHeights.Inner(n, outside.Span, inner[i].Gap, e0, flat, endThickness.HasValue);
            walls.Add(new Wall(o, d, at));
            HasHollow(c, walls[^1], n, endThickness.HasValue);
        }
        return walls;
    }

    /// <summary>The flat ends that are open: height and name.</summary>
    private static IEnumerable<(double Z, string End)> OpenEnds(Outline c, CylinderEnds flat)
    {
        if (!c.BasePoint && !TubeGeometry.ClosedBottom(flat)) yield return (0, "base");
        if (!c.TopPoint && !TubeGeometry.ClosedTop(flat)) yield return (c.H, "top");
    }

    /// <summary>Where along the axis the surface <paramref name="depth"/> in lies off the axis, within z0..z1.</summary>
    private static (double Z0, double Z1) OffAxis(Outline c, double depth, double z0, double z1)
    {
        if (c.R1 > c.R2) z1 = Math.Min(z1, c.PointAt(depth));
        else if (c.R1 < c.R2) z0 = Math.Max(z0, c.PointAt(depth));
        return (z0, z1);
    }

    /// <summary>Refuses a wall whose inside comes to its point before its closed end: it would have no hollow.</summary>
    private static void HasHollow(Outline c, Wall w, int n, bool endTyped)
    {
        double lo = w.Span.Bottom + w.Span.EndBottom, hi = w.Span.Top - w.Span.EndTop;
        var (z0, z1) = OffAxis(c, w.In, lo, hi);
        if (z1 - z0 > 1e-9) return;
        double p = c.PointAt(w.In);
        string where = c.R1 > c.R2 ? $"{InnerWallList.Mm(p)} above the base" : $"{InnerWallList.Mm(c.H - p)} below the top";
        string what = n == 0 ? "the outer wall's inside" : $"inner wall {n}'s inside";
        string cap = endTyped ? "End Thickness" : "Wall Thickness (which End Thickness follows)";
        throw new FeatureException($"No room for a hollow: {what}, measured square to the slanted side, comes to its point {where}, before its closed end. Make {cap} or the gaps smaller, or close the other end instead.");
    }

    /// <summary>
    /// One wall as a solid in frame <paramref name="f"/>: the cone of its outside less the cone of its hollow, each
    /// ending in its own point where it reaches the axis. Past an open end the hollow reaches on a little, so the cut goes
    /// clean through with no face lying on another.
    /// </summary>
    public static Shape Build(IGeometryKernel k, Frame3d f, Outline c, Wall w)
    {
        var (o0, o1) = OffAxis(c, w.Out, w.Span.Bottom, w.Span.Top);
        var solid = Frustum(k, f, c, w.Out, o0, o1);
        double slope = Math.Abs(c.R2 - c.R1) / c.H;
        double a = w.Span.Bottom + w.Span.EndBottom, b = w.Span.Top - w.Span.EndTop;
        // An open end: on past it by a wall's height, or less where the hollow narrows that way (it must not reach the axis).
        if (w.Span.EndBottom == 0 && !c.BasePoint)
            a -= c.R2 > c.R1 ? Math.Min(c.H, 0.5 * c.Radius(w.In, a) / slope) : c.H;
        if (w.Span.EndTop == 0 && !c.TopPoint)
            b += c.R1 > c.R2 ? Math.Min(c.H, 0.5 * c.Radius(w.In, b) / slope) : c.H;
        var (h0, h1) = OffAxis(c, w.In, a, b);
        var hollow = Frustum(k, f, c, w.In, h0, h1);
        return k.Boolean(BooleanOp.Subtract, solid, new[] { hollow });
    }

    /// <summary>The surface <paramref name="depth"/> in, as a solid cone from height z0 to z1 (a radius that comes to the axis is a point).</summary>
    private static Shape Frustum(IGeometryKernel k, Frame3d f, Outline c, double depth, double z0, double z1)
    {
        double r0 = c.Radius(depth, z0), r1 = c.Radius(depth, z1);
        return k.Cone(f.Offset(z0), r0 < 1e-9 ? 0 : r0, r1 < 1e-9 ? 0 : r1, z1 - z0);
    }
}
