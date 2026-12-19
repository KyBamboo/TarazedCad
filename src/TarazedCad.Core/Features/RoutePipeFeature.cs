using System.Globalization;
using TarazedCad.Core.Data;
using TarazedCad.Core.Eval;
using TarazedCad.Core.Expressions;
using TarazedCad.Core.Ops;
using TarazedCad.Core.Rna;
using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Mathematics;

namespace TarazedCad.Core.Features;

/// <summary>The shape of a routed pipe's cross-section. Everything but Round is a regular polygon.</summary>
public enum RouteSection { Round, Triangle, Square, Pentagon, Hexagon, Octagon }

/// <summary>
/// A pipe of round or many-sided section along a route of points anywhere in space, added to the model or cut out
/// of it: a water line that punches through one shell, climbs and curves between two, and punches through the
/// next somewhere else, in one feature.
/// </summary>
/// <remarks>
/// <para>
/// <b>The route</b> is the list of points, in millimetres, one after another with a semicolon between them (or one
/// to a line, where it is written in a script): <c>x y z</c>, then optionally how the pipe arrives at that point
/// from the one before:
/// </para>
/// <list type="bullet">
/// <item><c>straight</c> (or nothing): in a straight line.</item>
/// <item><c>tangent</c>: in a circular arc that leaves the point before the way the pipe was already going, so the
/// two run into each other with no corner. (After the first point there is no "already going": straight.)</item>
/// <item><c>arc h a</c>: in a circular arc that stands h mm off the straight line between the two points at its
/// middle, turned a degrees about that line. At 0 it bows upwards (towards +Z, or +X where the line itself is
/// upright); 90 is a quarter turn on, looking from the point before to this one, anticlockwise.</item>
/// </list>
/// <para>and optionally <c>size d</c>, the pipe's size at that point, which counts only with Keep Girth off, and
/// <c>twist a</c>: a many-sided section turns a degrees about the pipe's own line, evenly, over the piece that
/// arrives at that point (anticlockwise looking back along the pipe from the point; it stays turned from there on).</para>
/// <para>
/// <b>How it is made.</b> Not as one sweep. Each straight run is the section pushed along it, each arc the section
/// turned about the arc's own axis, and the pieces are joined. A straight run is then exactly a cylinder (or a
/// prism) and a bend exactly a piece of a ring, which is what a kernel cuts most surely and what a drawing or a
/// STEP file reads best.
/// </para>
/// <para>
/// <b>Keep Girth</b> on: the section is the same size all the way, and every corner is rounded with a bend, so
/// the pipe is as wide round the corner as before and after it. Between two straight runs the bend is one arc;
/// where an arc meets a straight run or another arc at a corner, the two are each cut back a little and joined by
/// two arcs that run into each other and into both (a single arc cannot leave one line in space and arrive on
/// another, both the right way, unless they happen to lie in one plane; two always can). The bend's radius (to the
/// pipe's middle line) is Bend Radius, and never less than three quarters of the pipe's size, which leaves the
/// inside of the bend a quarter of the size clear; where the points are too close together for that, it says so.
/// Off: corners stay sharp (a round pipe gets a ball at each, which closes the gap on the outside of the corner),
/// and each point may have its own size, the pipe tapering evenly along a straight run from one to the next. An
/// arc keeps the size it starts with.
/// </para>
/// <para>
/// <b>Hidden bodies are left alone.</b> A body that is hidden when OK is pressed is neither cut nor joined to, then
/// or on any later recompute: which bodies were hidden is written down at OK (<see cref="OnCommitted"/>), since a
/// design's history must not change because somebody later hides or shows a body. While the dialog is still open
/// the preview goes by what is hidden at that moment.
/// </para>
/// </remarks>
[Feature("route_pipe", "Route Pipe", Category = "Create", Icon = "sweep", Order = 36,
    Description = "A round or many-sided pipe along a list of points in space, straight or curved between them; add it or cut it out.")]
public sealed class RoutePipeFeature : Feature
{
    // (Plain text for now: the dialog draws a text property as one line, so the points are written one after another
    // with semicolons. A list with a row to each point, and handles in the view to drag, is the next step.)
    [Prop("Points", Order = -50,
        Description = "Points in mm with ';' between them: x y z, then optionally 'straight', 'tangent' or 'arc <height> <angle>' for how the pipe arrives there, 'twist <deg>' and 'size <d>'. Example: 0 0 0; 0 0 30; 20 0 50 tangent; 50 0 50")]
    public string Points { get; set; } = "0 0 0; 0 0 30; 20 0 50 tangent; 50 0 50";

    [Prop("Section")] public RouteSection Section { get; set; } = RouteSection.Round;
    [Prop("Size", Subtype = PropSubtype.Distance, Description = "Across the section: a round pipe's diameter, a many-sided one's corner-to-corner circle.")]
    public Expr Size { get; set; } = "6 mm";
    [Prop("Section Angle", Subtype = PropSubtype.Angle, Description = "Turns a many-sided section about the pipe's own line.")]
    public Expr SectionAngle { get; set; } = "0 deg";

    [Prop("Keep Girth", Description = "Same size all the way, every corner rounded with a bend. Off: sharp corners, and a size at each point.")]
    public bool KeepGirth { get; set; } = true;
    [Prop("Bend Radius", Subtype = PropSubtype.Distance, ShowIf = "KeepGirth", Description = "To the pipe's middle line. Never less than three quarters of the size.")]
    public Expr BendRadius { get; set; } = "0 mm";

    [Prop("Hollow", Description = "A tube with a wall (when adding material).")] public bool Hollow { get; set; }
    [Prop("Wall Thickness", Subtype = PropSubtype.Distance, ShowIf = "Hollow")] public Expr Wall { get; set; } = "1 mm";

    [Prop("Operation")] public FeatureOperation Operation { get; set; } = FeatureOperation.Cut;

    // Which bodies were hidden at OK. Kept with the design (a property the dialog does not show), or a design opened
    // again would go by what happens to be hidden that day. See the remarks on the class.
    [Prop("Hidden Bodies", Hidden = true)] public List<string> HiddenBodies { get; set; } = new();
    /// <summary>Components that were hidden at OK, each with everything in it.</summary>
    [Prop("Hidden Components", Hidden = true)] public List<string> HiddenComponents { get; set; } = new();
    /// <summary>Whether OK has been pressed, and the two lists above therefore say what was hidden then.</summary>
    [Prop("Hidden Noted", Hidden = true)] public bool HiddenNoted { get; set; }

    public override void OnCommitted(Document doc)
    {
        HiddenBodies = doc.Bodies.Where(b => !b.Value.Visible).Select(b => b.Key).ToList();
        HiddenComponents = doc.Components.Where(c => !c.Visible).Select(c => c.Id).ToList();
        HiddenNoted = true;
    }

    /// <summary>The size, section angle and bend radius as last worked out (mm, radians, mm): what the view draws the route's outlines by.</summary>
    public double ShownSize { get; private set; } = 6;
    public double ShownAngle { get; private set; }
    public double ShownBend { get; private set; } = 4.5;

    // ---------------------------------------------------------------- the route

    /// <summary>One point of <see cref="Points"/>.</summary>
    public sealed record RoutePoint(Vec3d P, string Arrives, double Height, double Angle, double? Size, double Twist = 0);

    /// <summary>Reads <see cref="Points"/>. A point that cannot be read is named by its number.</summary>
    public static List<RoutePoint> Parse(string text)
    {
        var points = new List<RoutePoint>();
        int number = 0;
        foreach (var raw in text.Split('\n', ';', '|'))
        {
            var words = raw.Split(new[] { ' ', '\t', ',', '\r' }, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0 || words[0].StartsWith('#')) continue;
            number++;
            double Num(int i, string what) =>
                i < words.Length && double.TryParse(words[i], NumberStyles.Float, CultureInfo.InvariantCulture, out double v)
                    ? v : throw new FeatureException($"Points, point {number}: {what} is missing or not a number.");
            var p = new Vec3d(Num(0, "x"), Num(1, "y"), Num(2, "z"));
            string arrives = "straight"; double height = 0, angle = 0, twist = 0; double? size = null;
            for (int i = 3; i < words.Length; i++)
                switch (words[i].ToLowerInvariant())
                {
                    case "straight": case "line": arrives = "straight"; break;
                    case "tangent": case "smooth": arrives = "tangent"; break;
                    case "arc":
                        arrives = "arc"; height = Num(++i, "the arc's height");
                        if (i + 1 < words.Length && double.TryParse(words[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out double a)) { angle = a; i++; }
                        if (Math.Abs(height) < 1e-9) arrives = "straight";
                        break;
                    case "size": size = Num(++i, "the size"); break;
                    case "twist": twist = Num(++i, "the twist"); break;
                    default: throw new FeatureException($"Points, point {number}: '{words[i]}' is not understood (straight, tangent, arc <height> <angle>, twist <deg>, size <d>).");
                }
            points.Add(new RoutePoint(p, arrives, height, angle, size, twist));
        }
        return points;
    }

    /// <summary>Writes a list of points as <see cref="Points"/> takes them: the other way round from <see cref="Parse"/>.</summary>
    public static string Format(IEnumerable<RoutePoint> points)
    {
        static string N(double v) => Math.Round(v, 6).ToString("0.######", CultureInfo.InvariantCulture);
        return string.Join("; ", points.Select((p, i) =>
            $"{N(p.P.X)} {N(p.P.Y)} {N(p.P.Z)}"
            + (i > 0 && p.Arrives == "tangent" ? " tangent" : i > 0 && p.Arrives == "arc" ? $" arc {N(p.Height)} {N(p.Angle)}" : "")
            + (p.Twist != 0 ? $" twist {N(p.Twist)}" : "") + (p.Size is { } d ? $" size {N(d)}" : "")));
    }

    /// <summary>
    /// The section as it stands at the start of every piece and at the end of the last: where, which way its own x
    /// direction points, which way the pipe is going, and its size. The same carrying-along as <see cref="Solid"/>
    /// does; for drawing the outlines in the view.
    /// </summary>
    public static List<(Vec3d At, Vec3d X, Vec3d Way, double Size)> Stations(IReadOnlyList<Piece> pieces, double sectionAngle)
    {
        var stations = new List<(Vec3d, Vec3d, Vec3d, double)>();
        var way = pieces[0].StartWay;
        var x = Vec3d.UnitZ - way * Vec3d.Dot(Vec3d.UnitZ, way);
        if (x.Length < 1e-6) x = Vec3d.UnitX - way * Vec3d.Dot(Vec3d.UnitX, way);
        x = Turned(x.Normalized(), way, sectionAngle);
        foreach (var piece in pieces)
        {
            var start = piece.StartWay;
            var corner = Vec3d.Cross(way, start);
            if (corner.Length > 1e-9) x = Turned(x, corner.Normalized(), Math.Atan2(corner.Length, Vec3d.Dot(way, start)));
            x = (x - start * Vec3d.Dot(x, start)).Normalized();
            stations.Add((piece.A, x, start, piece.SizeA));
            if (piece.IsArc) x = Turned(x, piece.Normal, piece.Turn);
            if (piece.Twist != 0) x = Turned(x, piece.EndWay, piece.Twist);
            way = piece.EndWay;
        }
        stations.Add((pieces[^1].B, x, way, pieces[^1].SizeB));
        return stations;
    }

    /// <summary>
    /// One piece of the pipe's middle line: straight from A to B, or an arc from A to B about an axis through
    /// <see cref="Centre"/> along <see cref="Normal"/>, turning by <see cref="Turn"/> radians (anticlockwise seen
    /// from the tip of the normal).
    /// </summary>
    public sealed class Piece
    {
        public Vec3d A, B, Centre, Normal;
        public double Turn;            // 0 for a straight piece
        public double SizeA, SizeB;
        public double Twist;           // how far the section turns about the pipe's line over this piece, radians
        public bool IsArc => Turn != 0;
        public Vec3d StartWay => IsArc ? Vec3d.Cross(Normal, A - Centre).Normalized() : (B - A).Normalized();
        public Vec3d EndWay => IsArc ? Vec3d.Cross(Normal, B - Centre).Normalized() : (B - A).Normalized();
        public double Length => IsArc ? Vec3d.Distance(A, Centre) * Turn : Vec3d.Distance(A, B);
        public double Radius => Vec3d.Distance(A, Centre);
    }

    private static Vec3d Turned(Vec3d v, Vec3d axis, double angle) => Mat4d.RotateAbout(Vec3d.Zero, axis, angle).TransformVector(v);

    /// <summary>The arc from a to b that leaves a going the way <paramref name="way"/>; null where b is straight ahead.</summary>
    private static Piece? TangentArc(Vec3d a, Vec3d way, Vec3d b)
    {
        var chord = b - a;
        var across = Vec3d.Cross(way, chord);
        if (across.Length <= 1e-9 * chord.Length) return Vec3d.Dot(way, chord) > 0 ? null : throw new FeatureException("A tangent piece cannot turn straight back on itself.");
        var normal = across.Normalized();
        var inward = Vec3d.Cross(normal, way);
        double radius = Vec3d.Dot(chord, chord) / (2 * Vec3d.Dot(chord, inward));
        return new Piece { A = a, B = b, Centre = a + inward * radius, Normal = normal, Turn = 2 * Math.Atan2(Vec3d.Dot(chord, inward), Vec3d.Dot(chord, way)) };
    }

    /// <summary>The arc from a to b standing <paramref name="height"/> off the straight line between them, turned <paramref name="degrees"/> about that line.</summary>
    private static Piece BowedArc(Vec3d a, Vec3d b, double height, double degrees)
    {
        var chord = b - a; double c = chord.Length; var along = chord / c;
        // "Up": +Z as far as it is square to the line, or +X where the line is upright.
        var up = Vec3d.UnitZ - along * Vec3d.Dot(Vec3d.UnitZ, along);
        if (up.Length < 1e-6) up = Vec3d.UnitX - along * Vec3d.Dot(Vec3d.UnitX, along);
        var bow = Turned(up.Normalized(), along, degrees * Math.PI / 180) * Math.Sign(height);
        double h = Math.Abs(height), radius = (c * c / 4 + h * h) / (2 * h);
        var middle = (a + b) * 0.5;
        var centre = middle + bow * (h - radius);
        var top = middle + bow * h;
        var normal = Vec3d.Cross(a - centre, top - centre).Normalized();
        double half = Math.Asin(Math.Min(1, c / (2 * radius)));
        return new Piece { A = a, B = b, Centre = centre, Normal = normal, Turn = h <= radius ? 2 * half : 2 * Math.PI - 2 * half };
    }

    /// <summary>
    /// The pieces of the middle line for a list of points: as written, and then, with <paramref name="keepGirth"/>,
    /// every corner between two straight pieces rounded with a bend of <paramref name="bend"/> (to the middle line).
    /// </summary>
    public static List<Piece> Route(IReadOnlyList<RoutePoint> points, double size, bool keepGirth, double bend)
    {
        if (points.Count < 2) throw new FeatureException("A route needs at least two points.");
        var pieces = new List<Piece>();
        for (int i = 1; i < points.Count; i++)
        {
            Vec3d a = points[i - 1].P, b = points[i].P;
            if (Vec3d.Distance(a, b) < 1e-6) throw new FeatureException($"Points {i} and {i + 1} are in the same place.");
            Piece? piece = points[i].Arrives switch
            {
                "arc" => BowedArc(a, b, points[i].Height, points[i].Angle),
                "tangent" when pieces.Count > 0 => TangentArc(a, pieces[^1].EndWay, b),
                _ => null,
            };
            piece ??= new Piece { A = a, B = b };
            piece.SizeA = keepGirth ? size : points[i - 1].Size ?? size;
            piece.SizeB = keepGirth ? size : piece.IsArc ? piece.SizeA : points[i].Size ?? size;
            piece.Twist = points[i].Twist * Math.PI / 180;
            pieces.Add(piece);
        }
        if (!keepGirth) return pieces;
        // The bends. A corner is where one piece ends going one way and the next begins going another. Each piece is
        // cut back from the corner, by the bend's radius times the tangent of half the turn (which between two
        // straight runs gives exactly that radius), and by no more than it can spare: nearly all of itself where it
        // has a corner at one end only, just under half where it has one at each.
        int n = pieces.Count;
        var length = pieces.Select(p => p.Length).ToArray();
        var turn = new double[n];
        for (int i = 0; i + 1 < n; i++)
        {
            turn[i] = Math.Acos(Math.Clamp(Vec3d.Dot(pieces[i].EndWay, pieces[i + 1].StartWay), -1, 1));
            if (turn[i] > Math.PI - 1e-3) throw new FeatureException($"The route turns straight back at point {i + 2}.");
            if (turn[i] <= 1e-6) turn[i] = 0;
        }
        var back = new double[n];
        for (int i = 0; i + 1 < n; i++)
        {
            if (turn[i] == 0) continue;
            double room = Math.Min(length[i] * (i > 0 && turn[i - 1] > 0 ? 0.49 : 0.98), length[i + 1] * (turn[i + 1] > 0 ? 0.49 : 0.98));
            back[i] = Math.Min(bend * Math.Tan(turn[i] / 2), room);
        }
        FeatureException Crowded(int i, double has) => new(
            $"Points {i + 1} to {i + 3} are too close together for the bend at point {i + 2}: it needs {0.75 * size * Math.Tan(turn[i] / 2):0.###} mm of pipe on either side and has {has:0.###}. Move them apart, make the pipe smaller, or turn Keep Girth off.");
        var rounded = new List<Piece>();
        for (int i = 0; i < n; i++)
        {
            var here = pieces[i];
            // (Both ends are cut back before anything is asked of the piece: an arc's end direction changes with it.)
            if (i > 0 && back[i - 1] > 0) TrimStart(here, back[i - 1]);
            if (back[i] > 0) TrimEnd(here, back[i]);
            rounded.Add(here);
            if (back[i] == 0) continue;
            var next = pieces[i + 1];
            // The next piece's start as it will be once it is cut back in its turn.
            var (to, onward) = AfterStart(next, back[i]);
            if (!here.IsArc && !next.IsArc)
            {
                double radius = back[i] / Math.Tan(turn[i] / 2);
                if (radius < 0.55 * size) throw Crowded(i, back[i]);
                Vec3d d1 = here.EndWay, corner = here.B + d1 * back[i];
                rounded.Add(new Piece { A = here.B, B = to, Centre = corner + (onward - d1).Normalized() * (radius / Math.Cos(turn[i] / 2)), Normal = Vec3d.Cross(d1, onward).Normalized(), Turn = turn[i], SizeA = size, SizeB = size });
                continue;
            }
            foreach (var arc in TwoArcs(here.B, here.EndWay, to, onward))
            {
                if (arc.IsArc && arc.Radius < 0.55 * size) throw Crowded(i, back[i]);
                arc.SizeA = arc.SizeB = size;
                rounded.Add(arc);
            }
        }
        return rounded;
    }

    private static void TrimStart(Piece p, double by)
    {
        if (!p.IsArc) { p.A += p.StartWay * by; return; }
        double angle = by / p.Radius;
        p.A = p.Centre + Turned(p.A - p.Centre, p.Normal, angle); p.Turn -= angle;
    }

    private static void TrimEnd(Piece p, double by)
    {
        if (!p.IsArc) { p.B -= p.EndWay * by; return; }
        double angle = by / p.Radius;
        p.B = p.Centre + Turned(p.B - p.Centre, p.Normal, -angle); p.Turn -= angle;
    }

    /// <summary>Where a piece will start, and which way it will be going there, once <paramref name="by"/> has been cut off its start.</summary>
    private static (Vec3d At, Vec3d Way) AfterStart(Piece p, double by)
    {
        if (!p.IsArc) return (p.A + p.StartWay * by, p.StartWay);
        var at = p.Centre + Turned(p.A - p.Centre, p.Normal, by / p.Radius);
        return (at, Vec3d.Cross(p.Normal, at - p.Centre).Normalized());
    }

    /// <summary>
    /// Two arcs, one after the other with no corner between, from a going <paramref name="wayA"/> to b going
    /// <paramref name="wayB"/>. The first runs as far from a along wayA as the second runs back from b along wayB
    /// before they would turn, d: where the two lines' ends are 2d apart, the arcs meet half way between them.
    /// (Either may come out straight.)
    /// </summary>
    private static List<Piece> TwoArcs(Vec3d a, Vec3d wayA, Vec3d b, Vec3d wayB)
    {
        var v = b - a; var both = wayA + wayB;
        double alike = Vec3d.Dot(wayA, wayB), along = Vec3d.Dot(v, both), open = 2 * (1 - alike);
        double d = open > 1e-12 ? (-along + Math.Sqrt(along * along + open * Vec3d.Dot(v, v))) / open : Vec3d.Dot(v, v) / (2 * along);
        Vec3d q1 = a + wayA * d, q2 = b - wayB * d, meet = (q1 + q2) * 0.5, across = (q2 - q1).Normalized();
        return new List<Piece>
        {
            TangentArc(a, wayA, meet) ?? new Piece { A = a, B = meet },
            TangentArc(meet, across, b) ?? new Piece { A = meet, B = b },
        };
    }

    // ---------------------------------------------------------------- the body

    /// <summary>How many sides the section has; 0 for a round one.</summary>
    public int Sides => Section switch { RouteSection.Triangle => 3, RouteSection.Square => 4, RouteSection.Pentagon => 5, RouteSection.Hexagon => 6, RouteSection.Octagon => 8, _ => 0 };

    private PlanarProfile Profile(Vec3d at, Vec3d x, Vec3d way, double size)
    {
        var loop = Sides == 0 ? Loop2d.Circle(Vec2d.Zero, size / 2) : Loop2d.RegularPolygon(Vec2d.Zero, size / 2, Sides);
        return new PlanarProfile(new Frame3d(at, x, Vec3d.Cross(way, x)), new Region2d(loop).Normalized());
    }

    /// <summary>The solid pipe along the pieces, its size everywhere <paramref name="less"/> smaller than written (for the bore of a hollow one).</summary>
    /// <summary>
    /// The whole pipe as one sweep of its section along its middle line, where that is all it is: more than one
    /// piece, one size from end to end, no twist, and every piece leaving the way the one before arrived (so with
    /// Keep Girth on, always). Null where it is not, or where the kernel cannot sweep it; the pipe is then made
    /// piece by piece and the pieces joined.
    /// </summary>
    /// <remarks>
    /// Made piece by piece, the pieces have to be joined into one body, and the Tarazed kernel cannot yet join a
    /// straight piece to a bend (their walls meet in the circle they share). The join went to OpenCascade, the pipe
    /// was then an OpenCascade body, and every cut with it went there too: 7 s for a pipe through two rounded
    /// shells, against well under one for the same cuts by the Tarazed kernel. A sweep along lines and arcs is
    /// something the Tarazed kernel makes itself, exactly: straight walls and walls of a ring, as before.
    /// </remarks>
    private Shape? InOneGo(EvalContext ctx, List<Piece> pieces, Vec3d x, double less)
    {
        if (pieces.Count < 2) return null;
        double size = pieces[0].SizeA - less;
        if (size <= 0) return null;
        var path = new List<Curve3d>();
        var way = pieces[0].StartWay;
        foreach (var piece in pieces)
        {
            if (Math.Abs(piece.SizeA - less - size) > 1e-9 * size || Math.Abs(piece.SizeB - less - size) > 1e-9 * size) return null;
            if (piece.Twist != 0 && Sides != 0) return null;
            if (Vec3d.Cross(way, piece.StartWay).Length > 1e-9) return null;
            if (piece.IsArc)
            {
                // (Too tight a bend is said by the piece-by-piece way, in its own words.)
                if (piece.Radius < 0.5 * size * 1.02) return null;
                var u = (piece.A - piece.Centre).Normalized();
                path.Add(new PlanarCurve3d(new Frame3d(piece.Centre, u, Vec3d.Cross(piece.Normal, u)), new ArcSeg2d(Vec2d.Zero, piece.Radius, 0, piece.Turn)));
            }
            else path.Add(new Polyline3d(new List<Vec3d> { piece.A, piece.B }));
            way = piece.EndWay;
        }
        var start = pieces[0].StartWay;
        x = (x - start * Vec3d.Dot(x, start)).Normalized();
        try { return ctx.Kernel.Sweep(Profile(pieces[0].A, x, start, size), new Path3d(path), new SweepOptions { Orientation = SweepOrientation.Perpendicular }); }
        catch (KernelException) { return null; }
    }

    private Shape Solid(EvalContext ctx, List<Piece> pieces, double sectionAngle, double less)
    {
        var parts = new List<Shape>();
        // The section's own x direction, carried along: "up" as far as it is square to the pipe at the start, turned
        // by the section angle; then turned with every arc, and at a sharp corner by the corner's own turn.
        var way = pieces[0].StartWay;
        var x = Vec3d.UnitZ - way * Vec3d.Dot(Vec3d.UnitZ, way);
        if (x.Length < 1e-6) x = Vec3d.UnitX - way * Vec3d.Dot(Vec3d.UnitX, way);
        x = Turned(x.Normalized(), way, sectionAngle);
        if (InOneGo(ctx, pieces, x, less) is { } whole) return whole;
        for (int i = 0; i < pieces.Count; i++)
        {
            var piece = pieces[i];
            var start = piece.StartWay;
            var corner = Vec3d.Cross(way, start);
            if (corner.Length > 1e-9)
            {
                x = Turned(x, corner.Normalized(), Math.Atan2(corner.Length, Vec3d.Dot(way, start)));
                if (Sides == 0) parts.Add(ctx.Kernel.Sphere(piece.A, (piece.SizeA - less) / 2));
            }
            // (Square to the pipe again to the last digit: a turn carried through many pieces drifts.)
            x = (x - start * Vec3d.Dot(x, start)).Normalized();
            double a = piece.SizeA - less, b = piece.SizeB - less;
            if (a <= 0 || b <= 0) throw new FeatureException("The pipe's size must be positive (and more than twice the wall).");
            if (piece.IsArc && piece.Radius < 0.5 * a * 1.02)
                throw new FeatureException($"The arc at piece {i + 1} is tighter than the pipe is wide: its radius is {piece.Radius:0.###} mm and the pipe's half size {a / 2:0.###}.");
            if (piece.Twist != 0 && Sides != 0)
            {
                // A section that turns as it goes is a sweep with a twist: the one kind of piece here that is not a
                // push or a turn. (A round one looks the same turned, and is made the plain way.)
                var u = (piece.A - piece.Centre).Normalized();
                Curve3d line = piece.IsArc
                    ? new PlanarCurve3d(new Frame3d(piece.Centre, u, Vec3d.Cross(piece.Normal, u)), new ArcSeg2d(Vec2d.Zero, piece.Radius, 0, piece.Turn))
                    : new Polyline3d(new List<Vec3d> { piece.A, piece.B });
                parts.Add(ctx.Kernel.Sweep(Profile(piece.A, x, start, a), new Path3d(line), new SweepOptions { Orientation = SweepOrientation.Perpendicular, TwistAngle = piece.Twist, EndScale = b / a }));
                if (piece.IsArc) x = Turned(x, piece.Normal, piece.Turn);
                x = Turned(x, piece.EndWay, piece.Twist);
            }
            else if (piece.IsArc)
            {
                parts.Add(ctx.Kernel.Revolve(Profile(piece.A, x, start, a), new Axis3d(piece.Centre, piece.Normal), piece.Turn));
                x = Turned(x, piece.Normal, piece.Turn);
            }
            else if (Math.Abs(a - b) <= 1e-9 * Math.Max(a, b))
                parts.Add(ctx.Kernel.Extrude(Profile(piece.A, x, start, a), 0, piece.Length));
            else
                parts.Add(ctx.Kernel.Loft(new[] { Profile(piece.A, x, start, a), Profile(piece.B, x, start, b) }, new LoftOptions { Ruled = true }));
            way = piece.EndWay;
        }
        return parts.Count == 1 ? parts[0] : ctx.Kernel.Boolean(BooleanOp.Union, parts[0], parts.Skip(1).ToList());
    }

    public override void Evaluate(EvalContext ctx)
    {
        double size = ctx.Length(Size), angle = ctx.Angle(SectionAngle), bend = Math.Max(ctx.Length(BendRadius), 0.75 * size);
        if (size <= 0) throw new FeatureException("Size must be positive.");
        ShownSize = size; ShownAngle = angle; ShownBend = bend;
        var pieces = Route(Parse(Points), size, KeepGirth, bend);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var tool = Solid(ctx, pieces, angle, 0);
        if (Hollow && Operation != FeatureOperation.Cut)
        {
            double wall = ctx.Length(Wall);
            if (wall <= 0 || 2 * wall >= size) throw new FeatureException("Wall thickness must be between 0 and half the size.");
            tool = ctx.Kernel.Boolean(BooleanOp.Subtract, tool, new[] { Solid(ctx, pieces, angle, 2 * wall) });
        }
        // Hidden bodies are left alone: see the remarks on the class. Where nothing is hidden this is the ordinary
        // way (every body the tool meets); where something is, the bodies are named, the hidden ones left out.
        SolidMs = clock.Elapsed.TotalMilliseconds; clock.Restart();
        try { Apply(); } finally { ApplyMs = clock.Elapsed.TotalMilliseconds; }
        return;

        bool Hidden(EvalBody b)
        {
            if (!HiddenNoted) return !ExportOp.BodyIsVisible(ctx.Doc, b);
            if (HiddenBodies.Contains(b.Key)) return true;
            var c = ctx.Doc.FindComponent(b.ComponentId);
            for (int guard = 0; c != null && guard < 256; guard++)
            {
                if (HiddenComponents.Contains(c.Id)) return true;
                c = c.ParentId != null ? ctx.Doc.FindComponent(c.ParentId) : null;
            }
            return false;
        }
        void Apply()
        {
        if (Operation == FeatureOperation.NewBody || !ctx.SolidBodies.Any(Hidden)) { ctx.ApplyOperation(tool, Operation); return; }
        var seen = ctx.SolidBodies.Where(b => !Hidden(b) && ctx.Meets(b, tool)).Select(b => b.Key).ToList();
        if (seen.Count > 0) ctx.ApplyOperation(tool, Operation, seen);
        else if (Operation == FeatureOperation.Join) ctx.ApplyOperation(tool, FeatureOperation.NewBody);
        else ctx.Warning("Nothing to cut: the pipe does not touch any body that is on show.");
        }
    }

    /// <summary>How long the last working out took, in milliseconds: making the pipe's own solid, and adding it to or cutting it from the bodies. Shown in the dialog; not saved.</summary>
    public double SolidMs, ApplyMs;
}
