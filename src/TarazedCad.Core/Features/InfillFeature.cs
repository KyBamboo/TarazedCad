using TarazedCad.Core.Data;
using TarazedCad.Core.Eval;
using TarazedCad.Core.Expressions;
using TarazedCad.Core.Rna;
using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Mathematics;

namespace TarazedCad.Core.Features;

/// <summary>The shape of one cell of a <see cref="InfillFeature"/>.</summary>
public enum InfillCell
{
    /// <summary>Round: a cone, its point towards the place aimed at. Flat: a narrow triangle.</summary>
    Triangle,
    /// <summary>Round: two cones base to base, twice as long as wide. Flat: a diamond twice as long as wide.</summary>
    Diamond,
    /// <summary>Round: an egg shape twice as long as wide (an ellipse turned about its long way). Flat: an oval.</summary>
    Oval,
    /// <summary>A ball. Flat: a round hole straight through the wall's middle.</summary>
    Ball,
    /// <summary>
    /// A teardrop: a ball with a pointed roof, at 45 degrees, towards Print Up. It does not point at the place aimed
    /// at; it is the cell whose roof prints without drooping at any size. Flat: a teardrop-shaped hole, its point
    /// as nearly towards Print Up as the wall allows.
    /// </summary>
    Drop,
    /// <summary>
    /// Not a cell but an emptied wall: the wall's core is taken out in bays and tied from skin to skin by slanted
    /// struts that all rise at 45 degrees or steeper towards Print Up. See <see cref="InfillFeature"/>, Trussed.
    /// </summary>
    Struts,
}

/// <summary>Which way is up when the part is printed.</summary>
public enum InfillUp { Z, MinusZ, X, MinusX, Y, MinusY }

/// <summary>Whether the cells of a <see cref="InfillFeature"/> are shapes in space or outlines cut straight through.</summary>
public enum InfillForm
{
    /// <summary>
    /// Each cell is a small shape of its own (cone, double cone, egg, ball) that points anywhere in space, straight
    /// at the place aimed at; a thick wall gets several layers of them.
    /// </summary>
    Round,
    /// <summary>
    /// Each cell is an outline cut straight through the wall from skin to skin, turned within the wall to point as
    /// nearly at the place as it can.
    /// </summary>
    Flat,
}

/// <summary>
/// Wall Infill: a pattern of small hollow cells inside a flat wall, for 3D printing.
///
/// A slicer fills a wall that is not printed solid with a pattern of its own, and offers only a few. This feature
/// makes the inside of the wall in the model instead: the part is then printed at 100 % infill and what is inside
/// the wall is what was made here. Each cell is a closed hollow between the wall's two skins, and the solid left
/// between the cells is what holds the wall together: it is nowhere thinner than the Web.
///
/// The cells point at a place: anywhere in space, given as x, y, z. With several places each cell points at the
/// one nearest to it. Near the place they point at the cells can be made smaller (down to Smallest Cell, growing
/// to Cell Size over the distance Shrink Within), and they are then packed as closely as the Web allows.
///
/// How it is made, for each picked face:
///  1. The face has to be flat. Its outline is taken as a sketch on the face (the kernel's FaceProfile).
///  2. How thick the wall behind the face is, is measured by looking straight in from the face to the first skin
///     met. The wall is the thinnest part found; a cell is put only where the body is exactly that thick all
///     under the cell, so nothing is cut where the face runs over a rib or over the next wall.
///  3. Places a cell could go are laid out in staggered rows, and (Round) in layers one behind the other, each
///     layer set into the hollows of the one before as oranges are stacked. Where all cells are one size the
///     places are a cell and a web apart and every one is used. Where the sizes change they are much closer
///     together, and are gone through from the place aimed at outwards: a cell is put at each one that is still a
///     web clear of every cell already put.
///  4. A cell lies wholly inside the ball of its size about its centre whichever way it is turned. That ball has
///     to be a web inside the face's outline and clear of its holes, between the two skins, and a web from every
///     other cell's ball.
///  5. Each cell is a small solid (Round: a cone, two cones, an ellipse turned about its long way, or a ball, its
///     long way towards the place; Flat: its outline pushed in from one skin's depth to the other's), and all of
///     them are cut out of the body in one go.
///  6. The body must then have exactly the faces it had and every cell's: a cell that cut into anything fails
///     the feature.
///
/// A wall that is not flat (a dome, a post) takes round cells only, and is filled another way: see Curved.
///
/// Printable: everything but the cells is solid, so the only thing the printer has to lay over nothing is each
/// cell's roof. Print Up says which way is up; the part of a cell's skin that faces up within 45 degrees of level
/// is its roof (steeper than that holds itself up), and a cell whose roof is wider than Longest Bridge fails the
/// feature. The Drop cell is a ball with a pointed roof at 45 degrees towards Print Up: no roof to bridge at all.
///
/// Cell: Struts is the other way about: the wall's core is emptied and what is left in it is a lattice of
/// slanted struts from skin to skin, every one rising at 45 degrees or steeper: see Trussed.
/// </summary>
[Feature("infill", "Wall Infill", Category = "Modify", Icon = "infill", Order = 32, Description = "Cut a pattern of small hollow cells inside a flat wall (for 3D printing), each cell pointing at a place you choose.")]
public sealed class InfillFeature : Feature
{
    [Prop("Wall Faces", Subtype = PropSubtype.TopoSelection, Description = "The outside (or inside) face of each wall to fill: flat, or round (a dome, a post) for round cells.")]
    public List<BodyTopoRef> Faces { get; set; } = new();
    [Prop("Cell")] public InfillCell Cell { get; set; } = InfillCell.Triangle;
    [Prop("Form", Description = "Round: each cell is a shape of its own (cone, double cone, egg, ball) that points anywhere in space. Flat: each cell is an outline cut straight through the wall, turned within the wall.")]
    public InfillForm Form { get; set; } = InfillForm.Round;
    [Prop("Cell Size", Subtype = PropSubtype.Distance, Description = "How long a cell is, the way it points. (A round cell is no longer than the wall has room for between its skins.) Struts: how far apart the struts stand along the wall; a bay is five times that.")]
    public Expr Size { get; set; } = "4 mm";
    [Prop("Smallest Cell", Subtype = PropSubtype.Distance, Description = "How small the cells get at the place they point at. 0 (or as much as Cell Size): all cells one size.")]
    public Expr Smallest { get; set; } = "0 mm";
    [Prop("Shrink Within", Subtype = PropSubtype.Distance, Description = "How far from the place they point at the cells are back to full size.")]
    public Expr Within { get; set; } = "30 mm";
    [Prop("Web", Subtype = PropSubtype.Distance, Description = "The least solid left between two cells, and between a cell and the edge of the face. Smaller: more compact. Struts: how thick a strut is, and the wall left between two bays.")]
    public Expr Web { get; set; } = "0.8 mm";
    [Prop("Skin", Subtype = PropSubtype.Distance, Description = "The solid left on each side of the wall, between the cells and the wall's two faces.")]
    public Expr Skin { get; set; } = "0.8 mm";
    [Prop("Aim At", Description = "Where the cells point: one place anywhere in space as \"x, y, z\" in mm, or several separated by \";\" (each cell then points at the nearest). Empty: all point along the face's own first direction.")]
    public string Aim { get; set; } = "";
    [Prop("Print Up", Description = "Which way is up when the part is printed. The roof of every cell is judged against it, and a Drop cell's point is towards it.")]
    public InfillUp PrintUp { get; set; } = InfillUp.Z;
    [Prop("Longest Bridge", Subtype = PropSubtype.Distance, Description = "The widest flat (or nearly flat, under 45 degrees) roof a cell may have, which the printer has to bridge with nothing under it. A cell with a wider one fails the feature. 0: not checked.")]
    public Expr Bridge { get; set; } = "5 mm";
    [Prop("Show Inside", ViewOnly = true, Description = "Draws the body see-through for as long as this is ticked, so the cells or struts inside its walls can be seen. Only how it is shown: the body itself, and what is exported, is the same.")]
    public bool ShowInside { get; set; }
    [Prop("Aim Points", Subtype = PropSubtype.PointSelection, Description = "Sketch points picked in the view to point the cells at, as well as (or instead of) the places typed under Aim At. Draw a point in a sketch on any plane and pick it.")]
    public List<SketchPointRef> AimPoints { get; set; } = new();

    /// <summary>More cells than this in one go are refused: each is a body to cut out.</summary>
    private const int Most = 6000;

    public override string? MissingInput() => Faces.Count == 0 ? "Select a face of a wall: a flat one, or the round face of a post or a dome." : null;

    public override bool InitFromSelection(Selection selection, EvalState state, Document doc)
    {
        Faces = selection.OfKind(SelKind.Face).Where(s => s.Topo != null).Select(s => new BodyTopoRef(s.Key, s.Topo!.Value)).ToList();
        // (Sketch points picked along with the face are where the cells point.)
        AimPoints = selection.OfKind(SelKind.SketchPoint).Select(s => new SketchPointRef(s.Key, s.Index)).ToList();
        return Faces.Count > 0;
    }

    /// <summary>The places aimed at, read from the Aim text.</summary>
    public static List<Vec3d> Places(string aim)
    {
        var places = new List<Vec3d>();
        foreach (var part in aim.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var numbers = part.Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries);
            var xyz = new double[3];
            if (numbers.Length != 3 || !numbers.Select((n, i) => double.TryParse(n, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out xyz[i])).All(ok => ok))
                throw new FeatureException($"Aim At: \"{part}\" is not a place. Write three numbers in mm, as in \"10, 0, 25\"; several places are separated by \";\".");
            places.Add(new Vec3d(xyz[0], xyz[1], xyz[2]));
        }
        return places;
    }

    /// <summary>
    /// The outline of one flat cell about a centre, turned to point along a direction (a unit vector on the face).
    /// Every point of it is within half the size of the centre.
    /// </summary>
    public static Loop2d Outline(InfillCell cell, Vec2d c, Vec2d along, double size)
    {
        double h = 0.5 * size;
        var across = new Vec2d(-along.Y, along.X);
        switch (cell)
        {
            case InfillCell.Triangle:
            {
                // The point on the circle, straight ahead; the two back corners on the circle too, 0.3 of the size
                // either side of the middle line (a point of about 37 degrees).
                double w = 0.3 * size, back = Math.Sqrt(h * h - w * w);
                Vec2d tip = c + along * h, left = c - along * back + across * w, right = c - along * back - across * w;
                return new Loop2d(new LineSeg2d(tip, left), new LineSeg2d(left, right), new LineSeg2d(right, tip));
            }
            case InfillCell.Diamond:
            {
                Vec2d front = c + along * h, rear = c - along * h, left = c + across * (0.5 * h), right = c - across * (0.5 * h);
                return new Loop2d(new LineSeg2d(front, left), new LineSeg2d(left, rear), new LineSeg2d(rear, right), new LineSeg2d(right, front));
            }
            case InfillCell.Oval:
                return new Loop2d(new EllipseSeg2d(c, h, 0.5 * h, Math.Atan2(along.Y, along.X)));
            case InfillCell.Drop:
            {
                // A circle with two straight sides at 45 degrees meeting in a point ahead of it; the whole just
                // fits the cell's circle (the circle's radius is the size over 1 + root 2).
                double round = size / (1 + Math.Sqrt(2)), side = round / Math.Sqrt(2);
                Vec2d middle = c - along * (h - round), tip = c + along * h, left = middle + along * side + across * side, right = middle + along * side - across * side;
                return new Loop2d(new LineSeg2d(tip, left), new EllipseSeg2d(middle, round, round, Math.Atan2(along.Y, along.X), Math.PI / 4, 1.5 * Math.PI), new LineSeg2d(right, tip));
            }
            default:
                return Loop2d.Circle(c, h);
        }
    }

    /// <summary>
    /// One round cell about a centre, its long way along a direction in space. It is the flat cell's outline turned
    /// about its middle line, so every point of it is within half the size of the centre:
    /// a cone (base 0.6 of the size across, set 0.4 of the size behind the centre, its point half the size ahead),
    /// two cones base to base (half as wide as long), an ellipse turned about its long way, or a ball.
    /// </summary>
    public static Shape Round(IGeometryKernel kernel, InfillCell cell, Vec3d c, Vec3d along, double size)
    {
        double h = 0.5 * size;
        // (A flat frame through the centre with the long way as its first direction: what is turned is drawn on it.)
        Frame3d Half() { var across = Frame3d.FromNormal(c, along).XDir; return new Frame3d(c, along, across); }
        switch (cell)
        {
            case InfillCell.Triangle:
                return kernel.Cone(Frame3d.FromNormal(c - along * (0.8 * h), along), 0.6 * h, 0, 1.8 * h);
            case InfillCell.Diamond:
            {
                Vec2d rear = new(-h, 0), front = new(h, 0), side = new(0, 0.5 * h);
                var half = new Region2d(new Loop2d(new LineSeg2d(rear, front), new LineSeg2d(front, side), new LineSeg2d(side, rear)));
                return kernel.Revolve(new PlanarProfile(Half(), half), new Axis3d(c, along), 2 * Math.PI);
            }
            case InfillCell.Oval:
            {
                var half = new Region2d(new Loop2d(new EllipseSeg2d(Vec2d.Zero, h, 0.5 * h, 0, 0, Math.PI), new LineSeg2d(new Vec2d(-h, 0), new Vec2d(h, 0))));
                return kernel.Revolve(new PlanarProfile(Half(), half), new Axis3d(c, along), 2 * Math.PI);
            }
            case InfillCell.Drop:
            {
                // A ball with a cone on it that leaves it at 45 degrees: half its outline (from the lowest point up
                // the middle line to the point, down the straight side, and round the ball) turned about the
                // middle line. Here "along" is the way up when printing.
                double round = size / (1 + Math.Sqrt(2)), side = round / Math.Sqrt(2), low = -(h - round);
                var half = new Region2d(new Loop2d(new LineSeg2d(new Vec2d(low - round, 0), new Vec2d(h, 0)), new LineSeg2d(new Vec2d(h, 0), new Vec2d(low + side, side)),
                    new EllipseSeg2d(new Vec2d(low, 0), round, round, 0, Math.PI / 4, 0.75 * Math.PI)));
                return kernel.Revolve(new PlanarProfile(Half(), half), new Axis3d(c, along), 2 * Math.PI);
            }
            default:
                return kernel.Sphere(c, h);
        }
    }

    /// <summary>The way up when printing, as a direction.</summary>
    private Vec3d Up() => PrintUp switch
    {
        InfillUp.MinusZ => -Vec3d.UnitZ, InfillUp.X => Vec3d.UnitX, InfillUp.MinusX => -Vec3d.UnitX, InfillUp.Y => Vec3d.UnitY, InfillUp.MinusY => -Vec3d.UnitY, _ => Vec3d.UnitZ,
    };

    /// <summary>
    /// How wide the roof of a cell is that the printer has to bridge: the part of the cell's skin that faces up
    /// within 45 degrees of level (the solid above it there has nothing under it; steeper than that holds itself
    /// up), measured the short way across, which is the way a printer bridges it. Worked out from the shape:
    ///  - a ball: the cap of it nearer level than 45 degrees, 0.707 of the ball across;
    ///  - a Drop: none, its roof is at 45 degrees and its point is up;
    ///  - a cone (Triangle): its flat base, 0.6 of the size, where that faces up; and, where the cone leans, the
    ///    strip along its upper side that is nearer level than 45 degrees, at its widest at the base;
    ///  - two cones (Diamond): the same strip on either, at its widest where they join;
    ///  - an egg (Oval): no more than its width's cap, 0.354 of the size, however it lies;
    ///  - a flat cell in a wall that lies nearer level than 45 degrees: the whole outline is roof, as wide as the
    ///    outline is the short way; in a wall that stands steeper: a round hole's top, 0.707 of it; a Drop's, none
    ///    (its point is turned up); the others, taken as the whole depth of the cell or its size, whichever is less.
    /// </summary>
    /// <param name="axis">Round: the way the cell points. Flat: the way through the wall.</param>
    /// <param name="depth">Flat: how deep the cell is, from skin to skin.</param>
    public static double Roof(InfillCell cell, bool round, double size, Vec3d axis, Vec3d up, double depth)
    {
        const double level = 0.70710678;
        double c = Math.Clamp(Vec3d.Dot(axis.Normalized(), up), -1, 1), lean = Math.Sqrt(1 - c * c);
        // The strip along the upper side of a cone that is nearer level than 45 degrees, across the cone where it
        // is a given radius: the cone's side stands off its middle line by an angle, towards the point (+1) or away (-1).
        double Strip(double angle, double radius, int towards)
        {
            double most = Math.Cos(angle) * lean + towards * Math.Sin(angle) * c;
            if (most <= level || lean < 1e-12) return 0;
            double half = Math.Clamp((level - towards * Math.Sin(angle) * c) / (Math.Cos(angle) * lean), -1, 1);
            return half <= 0 ? 2 * radius : 2 * radius * Math.Sqrt(1 - half * half);
        }
        if (!round)
        {
            if (Math.Abs(c) > level) return cell switch { InfillCell.Triangle => 0.6 * size, InfillCell.Diamond => 0.5 * size, InfillCell.Oval => 0.5 * size, InfillCell.Drop => 2 * size / (1 + Math.Sqrt(2)), _ => size };
            return cell switch { InfillCell.Ball => level * size, InfillCell.Drop => 0, _ => Math.Min(depth, size) };
        }
        return cell switch
        {
            InfillCell.Ball => level * size,
            InfillCell.Drop => 0,
            InfillCell.Triangle => Math.Max(Strip(Math.Atan(1.0 / 3), 0.3 * size, 1), -c > level ? 0.6 * size : 0),
            InfillCell.Diamond => Math.Max(Strip(Math.Atan(0.5), 0.25 * size, 1), Strip(Math.Atan(0.5), 0.25 * size, -1)),
            _ => 0.25 * size * 2 * level,
        };
    }

    /// <summary>
    /// The places for cells in the wall of a round post or of a ball, worked out from the face's own figures (its
    /// middle line or middle point and its radius) and already chosen so that no two are nearer than a web: what
    /// comes back needs only to be held against the body. Nothing here depends on a mesh but which side of the face
    /// the wall is on and how far along the face goes, and those only bound the search.
    ///
    /// Cells all one size. A post: in each layer, rings a row apart along the middle line (counted from the face's
    /// own origin, not from where the face happens to start), each ring with as many cells as fit a cell and a web
    /// apart measured straight across, every other ring turned half a step: every cell is then a cell and a web
    /// from all the others of its layer without asking. A ball: rings about the upright through its middle; rings
    /// of different sizes do not nest, so the rings are set five times closer than the cells, every place on them
    /// is a candidate, and they are gone through from the top ring down and round, a cell put at each place still
    /// clear of the cells before it. Layers likewise, one against the other.
    /// Cells that shrink: the same rings a quarter of the smallest step apart, every place on them a candidate,
    /// gone through from the place aimed at outwards.
    /// </summary>
    private static List<(Vec3d At, Vec3d In, double Depth)> Ringed(MeshFace face, bool post, Vec3d outward, Vec3d onFace, Box3d box, double wall, int layers, double apart, double step,
        bool graded, double smallest, double web, double skin, double near, Func<Vec3d, double> sizeAt, Func<Vec3d, Vec3d?> place)
    {
        var origin = face.Origin;
        var axis = post ? face.Direction.Normalized() : Vec3d.UnitZ;
        var frame = Frame3d.FromNormal(origin, axis);
        // Which side the wall is on: the face looks away from its middle (the wall is inside it) or towards it.
        var from = onFace - origin;
        if (post) from -= axis * Vec3d.Dot(from, axis);
        double inwards = Vec3d.Dot(from, outward) > 0 ? -1 : 1;
        // (A ball's rings are of different sizes and do not nest, so there too every place on closely set rings is a
        // candidate, gone through from the top ring down and round: each ring settles into the gaps of the one before.)
        bool close = graded || !post;
        double pitch = graded ? 0.25 * (smallest + web) : post ? step : 0.2 * step, row = close ? pitch : step * Math.Sqrt(3) / 2;
        // How far along the middle line the face goes (a post), from its box; a ball is gone all the way round.
        double low = double.MaxValue, high = double.MinValue;
        foreach (var corner in new[] { box.Min, box.Max, new Vec3d(box.Min.X, box.Min.Y, box.Max.Z), new Vec3d(box.Min.X, box.Max.Y, box.Min.Z), new Vec3d(box.Max.X, box.Min.Y, box.Min.Z),
            new Vec3d(box.Min.X, box.Max.Y, box.Max.Z), new Vec3d(box.Max.X, box.Min.Y, box.Max.Z), new Vec3d(box.Max.X, box.Max.Y, box.Min.Z) })
        {
            double along = Vec3d.Dot(corner - origin, axis);
            low = Math.Min(low, along); high = Math.Max(high, along);
        }
        var found = new List<(Vec3d At, Vec3d In, double Depth)>();
        for (int layer = 0; layer < layers; layer++)
        {
            double depth = 0.5 * wall + (layer - 0.5 * (layers - 1)) * apart, radius = face.Radius + inwards * depth;
            if (!(radius > 0)) continue;
            if (post)
            {
                for (int ring = (int)Math.Ceiling(low / row); ring * row <= high; ring++)
                {
                    if (pitch >= 2 * radius) continue;
                    int count = (int)Math.Floor(Math.PI / Math.Asin(pitch / (2 * radius)));
                    for (int i = 0; i < count; i++)
                    {
                        double angle = (i + (ring % 2 != 0 ? 0.5 : 0)) * 2 * Math.PI / count;
                        var away = frame.XDir * Math.Cos(angle) + frame.YDir * Math.Sin(angle);
                        // (Where the cell's middle is, and the place on the face straight out from it.)
                        found.Add((origin + axis * (ring * row) + away * face.Radius, away * inwards, depth));
                    }
                }
            }
            else
            {
                for (int ring = 0; ring * row / radius <= Math.PI; ring++)
                {
                    double tilt = ring * row / radius, across = radius * Math.Sin(tilt);
                    int count = ring == 0 ? 1 : (int)Math.Floor(2 * Math.PI * across / pitch);
                    for (int i = 0; i < count; i++)
                    {
                        double angle = (i + (ring % 2 != 0 ? 0.5 : 0)) * 2 * Math.PI / count;
                        var away = (frame.XDir * Math.Cos(angle) + frame.YDir * Math.Sin(angle)) * Math.Sin(tilt) + axis * Math.Cos(tilt);
                        found.Add((origin + away * face.Radius, away * inwards, depth));
                    }
                }
            }
            if (found.Count > 4000000) throw new FeatureException("Wall Infill: the cells are too small for this wall; make them (or the smallest of them) larger.");
        }
        if (graded) found = found.OrderBy(x => Vec3d.Distance(place(x.At + x.In * x.Depth)!.Value, x.At + x.In * x.Depth)).ToList();
        // No two nearer than a web: each held against the ones chosen before it (only the ones in the boxes round it).
        double bin = step + web;
        var kept = new Dictionary<(int, int, int), List<(Vec3d C, double R)>>();
        var chosen = new List<(Vec3d At, Vec3d In, double Depth)>();
        foreach (var spot in found)
        {
            var centre = spot.At + spot.In * spot.Depth;
            double r = 0.5 * sizeAt(centre);
            if (spot.Depth - r < skin - near || spot.Depth + r > wall - skin + near) continue;
            var home = ((int)Math.Floor(centre.X / bin), (int)Math.Floor(centre.Y / bin), (int)Math.Floor(centre.Z / bin));
            bool free = true;
            for (int i = -1; i <= 1 && free; i++)
                for (int j = -1; j <= 1 && free; j++)
                    for (int k = -1; k <= 1 && free; k++)
                        if (kept.TryGetValue((home.Item1 + i, home.Item2 + j, home.Item3 + k), out var there))
                            free = there.All(x => Vec3d.Distance(x.C, centre) >= x.R + r + web - near);
            if (!free) continue;
            if (!kept.TryGetValue(home, out var list)) kept[home] = list = new();
            list.Add((centre, r));
            chosen.Add(spot);
        }
        return chosen;
    }

    /// <summary>
    /// Round cells behind a face that is not flat (a dome's or a post's wall), added to <paramref name="cells"/>.
    ///
    /// A flat wall is laid out on its face. A curved one has no such sketch to lay cells out on, so the cells are
    /// laid out in space instead and kept where they are in the wall:
    ///  1. The body is meshed finely (to 0.01 mm) and the mesh split into the picked face and the rest of the skin.
    ///  2. The wall's thickness is the least distance found looking straight in from the face (from a few hundred
    ///     of its triangles) to the rest of the skin.
    ///  3. Places for cells are points all over the face, five times closer together than the cells, each set
    ///     straight in to the depth of a layer. They are gone through from the bottom of the face upwards and
    ///     round it. A place is used if
    ///     - the cell's ball is between the skins and a web clear of every cell already put;
    ///     - it is a skin clear of the picked face and of all the rest of the skin (the far side of the wall, the
    ///       wall's ends, anything that stands in it);
    ///     - straight on in the body is as thick as the wall (within what the mesh is out), so that nothing is
    ///       put where the face runs over something thicker.
    /// Sizes that shrink towards the place aimed at are packed from there outwards, as on a flat wall.
    /// </summary>
    private void Curved(EvalContext ctx, Shape shape, int face, List<Shape> cells, List<Vec3d> places, double size, double least, double within, double web, double skin, double span,
        Dictionary<(int, int, int), List<(Vec3d C, double R)>> put, Func<Vec3d, (int, int, int)> Bin, double[] roof, List<(Vec3d C, double R, int Face)> bays, double bridge)
    {
        var fine = TessellationOptions.Fine;
        var mesh = ctx.Kernel.Tessellate(shape, fine);
        double off = fine.LinearDeflection, near = 1e-6 * (1 + span);
        var onFace = new ProximitySet(); var rest = new ProximitySet();
        var normals = new Dictionary<int, Vec3d>();
        var box = Box3d.Empty;
        for (int t = 0; t < mesh.TriangleCount; t++)
        {
            var (a, b, c) = mesh.Triangle(t);
            if (mesh.TriangleFace[t] != face) { rest.AddTriangle(a, b, c, t); continue; }
            var n = Vec3d.Cross(b - a, c - a);
            if (!(n.Length > 0)) continue;
            onFace.AddTriangle(a, b, c, t); normals[t] = n.Normalized();
            box.Add(a); box.Add(b); box.Add(c);
        }
        if (onFace.Count == 0 || rest.Count == 0) throw new FeatureException("Wall Infill: the picked face could not be measured.");

        // The wall: the least the body is thick, straight in from the face.
        var tags = normals.Keys.ToList();
        double wall = double.MaxValue;
        int across = -1;
        for (int i = 0; i < tags.Count; i += Math.Max(1, tags.Count / 400))
        {
            var (a, b, c) = mesh.Triangle(tags[i]);
            var inward = -normals[tags[i]];
            if (mesh.Raycast(new Ray3d((a + b + c) / 3 + inward * near, inward), out double t, out int hit) && mesh.TriangleFace[hit] != face && t + near < wall) { wall = t + near; across = mesh.TriangleFace[hit]; }
        }
        if (wall == double.MaxValue) throw new FeatureException("Wall Infill: the body could not be measured behind the picked face.");
        // A round post's wall or a ball's (the mesh says which faces are which, with their middle lines and radii):
        // the cells are then laid out from those figures alone, not from the mesh, which is not the same to the
        // last digit on every machine. And where the wall's other side is the same kind of face about the same
        // middle, the wall is exactly the difference of the two radii.
        var own = face >= 0 && face < mesh.Faces.Count ? mesh.Faces[face] : null;
        bool post = own is { Kind: SurfaceKind.Cylinder, Radius: > 0 } && own.Direction.Length > 0, ball = own is { Kind: SurfaceKind.Sphere, Radius: > 0 };
        if ((post || ball) && across >= 0 && across < mesh.Faces.Count && mesh.Faces[across] is { } opposite && opposite.Kind == own!.Kind && opposite.Radius > 0)
        {
            bool same = ball
                ? Vec3d.Distance(opposite.Origin, own.Origin) <= near
                : Vec3d.Cross(opposite.Direction.Normalized(), own.Direction.Normalized()).Length <= 1e-9 && Vec3d.Cross(opposite.Origin - own.Origin, own.Direction.Normalized()).Length <= near;
            if (same && Math.Abs(Math.Abs(opposite.Radius - own.Radius) - wall) <= 4 * off + near) wall = Math.Abs(opposite.Radius - own.Radius);
        }
        double room = wall - 2 * skin;
        if (!(room > 1e-3)) throw new FeatureException($"Wall Infill: the wall behind the face is {wall:0.###} mm thick, which leaves no room between two skins of {skin:0.###} mm.");

        if (Cell == InfillCell.Struts)
        {
            if (!post && !ball) throw new FeatureException("Wall Infill: struts are made in flat walls, round posts and balls so far. On another curved wall use a cell (the Drop prints at any size).");
            TrussedRound(ctx, own!, ball, face, across, mesh, tags, normals, onFace, rest, wall, size, web, skin, near, 4 * off + near, bridge, cells, bays, roof);
            return;
        }

        double largest = Math.Min(size, room), smallest = Math.Min(Math.Min(least, size), largest);
        Vec3d? Place(Vec3d p) => places.Count == 0 ? null : places.OrderBy(x => Vec3d.Distance(x, p)).First();
        bool graded = places.Count > 0 && smallest < largest - near && within > 0;
        double SizeAt(Vec3d p) => graded ? smallest + (largest - smallest) * Math.Min(1, Vec3d.Distance(Place(p)!.Value, p) / within) : largest;

        // The places a cell could go: points all over the face, much closer together than the cells will be, each
        // set straight in from the face to the depth of a layer (the layers as far apart as stacked balls are).
        // They are gone through from the bottom of the face upwards and round it, a cell put at each one that is
        // still clear of the cells already put: rings of cells, each ring settling into the gaps of the one below.
        // (Sizes that shrink are gone through from the place aimed at outwards instead.)
        double step = graded ? 0.5 * (smallest + web) : largest + web, apart = step * Math.Sqrt(2.0 / 3), fineness = step / 5;
        double least_ = graded ? smallest : largest;
        int layers = graded ? 2 * (int)Math.Floor(0.5 * (room - least_) / apart + 1e-9) + 1 : (int)Math.Floor((room - least_) / apart + 1e-9) + 1;
        var spots = new List<(Vec3d At, Vec3d In, double Depth)>();
        foreach (int tag in post || ball ? new List<int>() : tags)
        {
            var (a, b, c) = mesh.Triangle(tag);
            var inward = -normals[tag];
            int n = Math.Max(1, (int)Math.Ceiling(Math.Max(Vec3d.Distance(a, b), Math.Max(Vec3d.Distance(b, c), Vec3d.Distance(c, a))) / fineness));
            for (int u = 0; u < n; u++)
                for (int v = 0; u + v < n; v++)
                {
                    // (The middle of each small triangle that points the same way as the whole one.)
                    var on = a + (b - a) * ((u + 1.0 / 3) / n) + (c - a) * ((v + 1.0 / 3) / n);
                    for (int layer = 0; layer < layers; layer++)
                        spots.Add((on, inward, 0.5 * wall + (layer - 0.5 * (layers - 1)) * apart));
                }
            if (spots.Count > 4000000) throw new FeatureException("Wall Infill: the cells are too small for this wall; make them (or the smallest of them) larger.");
        }
        var middle = box.Center;
        if (post || ball) spots = Ringed(own!, post, normals[tags[0]], mesh.Triangle(tags[0]).A, box, wall, layers, apart, step, graded, smallest, web, skin, near, SizeAt, Place);
        else spots = graded
            ? spots.OrderBy(x => Vec3d.Distance(Place(x.At + x.In * x.Depth)!.Value, x.At + x.In * x.Depth)).ToList()
            : spots.OrderBy(x => Math.Floor((x.At + x.In * x.Depth).Z / fineness)).ThenBy(x => Math.Atan2(x.At.Y - middle.Y, x.At.X - middle.X)).ToList();

        double even = 4 * off + near;
        foreach (var (on, inward, depth) in spots)
        {
            var centre = on + inward * depth;
            double s = SizeAt(centre), r = 0.5 * s;
            // Between the skins.
            if (depth - r < skin - near || depth + r > wall - skin + even) continue;
            // A web clear of the cells already put.
            var home = Bin(centre);
            bool free = true;
            for (int i = -1; i <= 1 && free; i++)
                for (int j = -1; j <= 1 && free; j++)
                    for (int k = -1; k <= 1 && free; k++)
                        if (put.TryGetValue((home.Item1 + i, home.Item2 + j, home.Item3 + k), out var there))
                            free = there.All(x => Vec3d.Distance(x.C, centre) >= x.R + r + web - near);
            if (!free) continue;
            // A skin clear of the picked face wherever it bends round to, and of all the rest of the skin.
            if (onFace.Closest(centre)!.Value.Distance < r + skin - even || rest.Closest(centre)!.Value.Distance < r + skin) continue;
            // As thick as the wall there, straight on in. Looked at along three lines a little to the side of the
            // cell's middle (a fiftieth of its size), two of which have to agree, and not along the middle line
            // itself: at the top of a dome, and wherever a cell sits on a seam of the mesh, the middle line runs
            // exactly through a corner or along an edge of the mesh's triangles, and whether that counts as a hit
            // is decided by the last digit, which is not the same on every machine. (v84 as first built: 962
            // balls in the igloo on Linux and 961 on Windows, the one missing being the ball at the very top.)
            var square = Frame3d.FromNormal(centre, inward);
            int agree = 0;
            for (int k = 0; k < 3; k++)
            {
                double turn = 0.7 + k * 2 * Math.PI / 3;
                var from = centre + (square.XDir * Math.Cos(turn) + square.YDir * Math.Sin(turn)) * (0.02 * s);
                if (mesh.Raycast(new Ray3d(from, inward), out double further, out int far) && mesh.TriangleFace[far] != face && Math.Abs(depth + further - wall) <= even) agree++;
            }
            if (agree < 2) continue;
            if (!put.TryGetValue(home, out var list)) put[home] = list = new();
            list.Add((centre, r));
            var to = (Place(centre) ?? centre) - centre;
            // (No place to point at: along the wall, square to the way in.)
            Vec3d along = Cell == InfillCell.Drop ? Up() : to.Length > 1e-9 * (1 + span) ? to.Normalized() : Frame3d.FromNormal(centre, inward).XDir;
            cells.Add(Round(ctx.Kernel, Cell, centre, along, s));
            roof[0] = Math.Max(roof[0], Roof(Cell, true, s, along, Up(), 0));
            if (cells.Count > Most) throw new FeatureException($"Wall Infill: that would be more than {Most} cells in one go. Make the cells (or the smallest of them) larger, or the web wider.");
        }
    }

    /// <summary>
    /// Cell: Struts in a round wall: an upright post's, or a ball's (a dome's). The same idea as <see cref="Trussed"/>,
    /// turned about the wall's middle line.
    ///
    /// Everything is drawn on the flat that stands up through the wall from its middle line (out from the middle
    /// line is X, Print Up is Y): the two skins are two upright lines there (a post) or two arcs (a ball), and a
    /// strut's side is a straight line from a place on the near skin to a place on the far one, each place given as
    /// how far up the wall it is, measured along the middle of the wall. A bay is the piece of the core between
    /// two such lines, turned through part of a turn; a bar is the piece between a strut's two lines, turned
    /// through only as much as makes it a web wide; a rib is the same turned as far as the bay.
    ///
    /// What makes it print is worked out line by line, because on a ball the wall leans more the higher it goes:
    ///  - every line is leant as near 45 degrees within the wall as still leaves it rising at 45 degrees or steeper
    ///    from level where it is (<c>Lean</c>). Where the wall leans so that a strut one way cannot do that at any
    ///    sensible length (a little below half way up a dome), the struts there all go the other way, side by side.
    ///  - a ball is cut level at half way up to its top (45 degrees): below, the wall stands, the struts are bars
    ///    and nothing is bridged; above, the skin on top is a roof, the struts are ribs running round, and they
    ///    are set close enough that no bridge from rib to rib is longer than Longest Bridge. The very top, where
    ///    a ring of bays would be less than two Cell Sizes across, is left solid.
    ///  - a post is done only standing upright as printed; lying on its side its wall is roof at the top and floor
    ///    at the bottom, which this does not do, and it says so.
    ///
    /// Whether a bay may go where it is wanted is asked of the mesh, at places all over the bay's two flat-ish
    /// sides no further apart than half a Cell Size: the picked face has to be straight out from each by just a
    /// skin (or the wall less a skin), and no other face nearer than a skin. A bay that fails is cut in two round
    /// the wall and each half tried again, so the bays get narrower beside a doorway.
    /// </summary>
    private void TrussedRound(EvalContext ctx, MeshFace own, bool ball, int face, int across, ShapeMesh mesh, List<int> tags, Dictionary<int, Vec3d> normals, ProximitySet onFace, ProximitySet rest,
        double wall, double size, double web, double skin, double near, double even, double bridge, List<Shape> cells, List<(Vec3d C, double R, int Face)> bays, double[] roof)
    {
        const double level = 0.70710678;
        // (The wall's other face was picked too and has been done from there.)
        if (bays.Any(x => x.R < 0 && x.Face == face)) return;
        if (size < 2 * web) throw new FeatureException("Wall Infill: struts a web thick need to stand at least two webs apart (Cell Size).");
        Vec3d up = Up(), middle = own.Origin;
        if (!ball && Vec3d.Cross(own.Direction.Normalized(), up).Length > 1e-6)
            throw new FeatureException("Wall Infill: struts in a round post are made only where the post stands upright as it is printed (Print Up along its middle line). Turn Print Up, or use a cell.");

        // Which side of the wall was picked, and the two skins.
        var first = mesh.Triangle(tags[0]).A - middle;
        bool outside = Vec3d.Dot(normals[tags[0]], ball ? first : first - up * Vec3d.Dot(first, up)) > 0;
        double core = wall - 2 * skin, nearR = own.Radius + (outside ? -skin : skin), farR = own.Radius + (outside ? -(wall - skin) : wall - skin), midR = 0.5 * (nearR + farR);
        if (Math.Min(nearR, farR) <= 2 * size) throw new FeatureException("Wall Infill: the wall is too tightly round for struts. Use a cell.");

        // A place: how far up the wall (along its middle) and how far through the core (0 the near skin, 1 the far).
        Vec2d M(double s, double part)
        {
            double r = nearR + (farR - nearR) * part;
            return ball ? new Vec2d(r * Math.Cos(s / midR), r * Math.Sin(s / midR)) : new Vec2d(r, s);
        }
        double Up1(Vec3d p) { var d = p - middle; double h = Vec3d.Dot(d, up); return ball ? midR * Math.Asin(Math.Clamp(h / d.Length, -1, 1)) : h; }
        double lo = double.MaxValue, hi = double.MinValue;
        foreach (int t in tags)
        {
            var (a, b, c) = mesh.Triangle(t);
            foreach (var p in new[] { a, b, c }) { double s = Up1(p); lo = Math.Min(lo, s); hi = Math.Max(hi, s); }
        }
        lo += skin; hi -= skin;
        Vec3d out0 = Frame3d.FromNormal(middle, up).XDir, round0 = Vec3d.Cross(up, out0);
        Vec3d Out(double turn) => out0 * Math.Cos(turn) + round0 * Math.Sin(turn);
        Vec3d InSpace(Vec2d p, double turn) => middle + Out(turn) * p.X + up * p.Y;

        // A line: where it meets the near skin and where the far. One "going in" is higher on the far skin, one
        // "coming back" higher on the near.
        (double N, double F) Line(bool back, double low, double lean) => back ? (low + lean, low) : (low, low + lean);
        double Steep((double N, double F) l) { var d = M(l.F, 1) - M(l.N, 0); return Math.Abs(d.Y) / d.Length; }
        double Lean(bool back, double low, double wanted, double most)
        {
            double best = double.NaN;
            for (int i = 0; i <= 160; i++)
            {
                double a = i * core / 40;
                if (a > most + 1e-12) break;
                if (Steep(Line(back, low, a)) < level - 1e-9) continue;
                if (double.IsNaN(best) || Math.Abs(a - wanted) < Math.Abs(best - wanted) - 1e-12) best = a;
            }
            return best;
        }
        double Foot(double lean) => web * Math.Sqrt(core * core + lean * lean) / core;

        // The outlines, on the standing flat.
        IEnumerable<Curve2d> Skin(double part, double s0, double s1)
        {
            if (Math.Abs(s1 - s0) < 1e-9) yield break;
            if (ball) yield return ArcSeg2d.FromCenterStartEnd(new Vec2d(0, 0), M(s0, part), M(s1, part), s1 > s0);
            else yield return new LineSeg2d(M(s0, part), M(s1, part));
        }
        static double Twice(Vec2d[] c) { double sum = 0; for (int i = 0; i < c.Length; i++) sum += c[i].X * c[(i + 1) % c.Length].Y - c[(i + 1) % c.Length].X * c[i].Y; return sum; }
        Region2d Between((double N, double F) p, (double N, double F) q)
        {
            var c = new[] { M(p.N, 0), M(q.N, 0), M(q.F, 1), M(p.F, 1) };
            var curves = new List<Curve2d>();
            if (Twice(c) > 0) { curves.AddRange(Skin(0, p.N, q.N)); curves.Add(new LineSeg2d(c[1], c[2])); curves.AddRange(Skin(1, q.F, p.F)); curves.Add(new LineSeg2d(c[3], c[0])); }
            else { curves.Add(new LineSeg2d(c[0], c[3])); curves.AddRange(Skin(1, p.F, q.F)); curves.Add(new LineSeg2d(c[2], c[1])); curves.AddRange(Skin(0, q.N, p.N)); }
            return new Region2d(new Loop2d(curves));
        }
        // (A bar is drawn a quarter longer at either end than the core is thick, to go cleanly through both skins of its bay.)
        Region2d Bar((double N, double F) low, (double N, double F) high)
        {
            Vec2d E((double N, double F) l, double t) => M(l.N, 0) + (M(l.F, 1) - M(l.N, 0)) * t;
            var c = new[] { E(low, -0.25), E(high, -0.25), E(high, 1.25), E(low, 1.25) };
            if (Twice(c) < 0) Array.Reverse(c);
            return new Region2d(new Loop2d(c.Select((x, i) => (Curve2d)new LineSeg2d(x, c[(i + 1) % c.Length])).ToList()));
        }
        Shape Turned(Region2d outline, double from, double by) => ctx.Kernel.Revolve(new PlanarProfile(new Frame3d(middle, Out(from), up), outline), new Axis3d(middle, up), by);

        // The stretches of wall, bottom to top, that are done alike: a post is one; a ball is cut at half way up
        // to the top and half way down to the bottom, and stopped short of both.
        var stretches = new List<(double From, double To, bool Lying)>();
        if (!ball) stretches.Add((lo, hi, false));
        else
        {
            double pole = midR * Math.Acos(Math.Min(1, 2 * size / Math.Min(nearR, farR))), half = midR * Math.PI / 4;
            lo = Math.Max(lo, -pole); hi = Math.Min(hi, pole);
            // (The middle stretch ends exactly half way up, where a line straight through the wall is itself at 45
            // degrees and so may be its roof; the stretch above starts a web higher, with a floor straight through.
            // So the wall left between the two is a web thick and no more.)
            foreach (var (a, b, lying) in new[] { (-pole, -half - web, true), (-half, half, false), (half + web, pole, true) })
                if (Math.Min(b, hi) - Math.Max(a, lo) > 0) stretches.Add((Math.Max(a, lo), Math.Min(b, hi), lying));
        }

        foreach (var (from, to, lying) in stretches)
        {
            double most = lying && bridge > 0 ? Math.Max(0, 0.5 * (bridge - web)) : double.MaxValue, wanted = Math.Min(core, most);
            // An end of a bay: a line going in if one may be had there, else one coming back. Given by its lower end.
            ((double N, double F) L, bool Back, double Lean)? End(double low)
            {
                foreach (bool back in new[] { false, true })
                    if (Lean(back, low, wanted, most) is var a && !double.IsNaN(a)) return (Line(back, low, a), back, a);
                return null;
            }
            // The next strut above a line, a gap clear of it on both skins: its two sides.
            ((double N, double F) Low, (double N, double F) High, bool Back)? Next((double N, double F) p, bool pBack, double gap, (double N, double F) top, bool topBack)
            {
                foreach (bool back in new[] { !pBack, pBack })
                {
                    // (Side by side with the last one, or with the bay's top, it stands off by the core as well: no slits.)
                    double g = back == pBack ? gap + core : gap, a = wanted, low = 0;
                    for (int i = 0; i < 3 && !double.IsNaN(a); i++)
                    {
                        low = back ? Math.Max(p.F + g, p.N + g - a) : Math.Max(p.N + g, p.F + g - a);
                        a = Lean(back, low, wanted, most);
                    }
                    if (double.IsNaN(a)) continue;
                    var l = Line(back, low, a);
                    var h = (N: l.N + Foot(a), F: l.F + Foot(a));
                    double clear = back == topBack ? gap + core : gap;
                    if (h.N + clear > top.N + near || h.F + clear > top.F + near) continue;
                    return (l, h, back);
                }
                return null;
            }
            List<((double N, double F) Low, (double N, double F) High, bool Back)> Struts((double N, double F) bottom, bool bottomBack, (double N, double F) top, bool topBack, double gap)
            {
                var found = new List<((double N, double F) Low, (double N, double F) High, bool Back)>();
                var p = bottom; bool pBack = bottomBack;
                while (found.Count < 200 && Next(p, pBack, gap, top, topBack) is { } next) { found.Add(next); p = next.High; pBack = next.Back; }
                return found;
            }

            // Rows of bays up the stretch: about three turns of the zigzag high, or five Cell Sizes if that is more.
            double usual = Math.Max(5 * size, 3 * (2 * wanted + Foot(wanted) + 2 * web) + 2 * Foot(wanted));
            // The floor of the lowest row of a stretch goes straight through the wall: nothing has to hold a floor
            // up, and a sloping one would leave a wedge of solid under it for nothing.
            var start = (L: (N: from, F: from), Back: false, Lean: 0.0);
            // (The top of the last row: its upper end is at the top of the stretch.)
            double last = to;
            for (int i = 0; i < 3; i++) if (End(last) is { } e) last = to - e.Lean;
            if (!(last - from > 2 * web + Foot(wanted))) continue;
            int rows = Math.Max(1, (int)Math.Round((last - from) / (usual + Foot(wanted))));
            var bottom = start.L; bool bottomBack = start.Back;
            for (int row = 0; row < rows; row++)
            {
                if (End(from + (row + 1) * (last - from) / rows) is not { } end) break;
                var top = end.L; bool topBack = end.Back;
                var struts = Struts(bottom, bottomBack, top, topBack, web);
                if (struts.Count > 0 && !lying)
                {
                    // Standing: the gaps stretched as far as the same number of struts still goes in.
                    double g0 = web, g1 = web + (top.N - bottom.N);
                    for (int i = 0; i < 30; i++)
                    {
                        double g = 0.5 * (g0 + g1);
                        if (Struts(bottom, bottomBack, top, topBack, g).Count == struts.Count) g0 = g; else g1 = g;
                    }
                    struts = Struts(bottom, bottomBack, top, topBack, g0);
                }
                else if (struts.Count > 0)
                {
                    // Lying: a gap is part of a bridge and stays a web; the bay's top is brought down to a gap above its last rib.
                    var above = struts[^1].High;
                    foreach (bool back in new[] { !struts[^1].Back, struts[^1].Back })
                    {
                        double a = wanted, low = 0;
                        for (int i = 0; i < 3 && !double.IsNaN(a); i++)
                        {
                            low = back ? Math.Max(above.F + web, above.N + web - a) : Math.Max(above.N + web, above.F + web - a);
                            a = Lean(back, low, wanted, most);
                        }
                        if (double.IsNaN(a)) continue;
                        var l = Line(back, low, a);
                        if (l.N <= top.N + near && l.F <= top.F + near) { top = l; topBack = back; end = (l, back, a); }
                        break;
                    }
                }
                var rowBottom = bottom; bool rowBottomBack = bottomBack;
                // The next row starts a web (measured square to the slope) above this one's top.
                bottom = (top.N + Foot(end.Lean), top.F + Foot(end.Lean)); bottomBack = topBack;
                if (struts.Count == 0) continue;
                List<((double N, double F) Low, (double N, double F) High, bool Back)> set = struts;

                // Round the wall: bays about five Cell Sizes long with a web between, measured where the row is narrowest.
                var corners = new[] { M(rowBottom.N, 0), M(rowBottom.F, 1), M(top.N, 0), M(top.F, 1) };
                double narrow = corners.Min(c => c.X), wide = corners.Max(c => c.X);
                int around = Math.Max(2, (int)Math.Round(2 * Math.PI * 0.5 * (narrow + wide) / (5 * size + web)));
                double whole = 2 * Math.PI / around - web / narrow;
                if (whole * narrow < 3 * web) continue;
                if (lying)
                {
                    // (The roof is the skin further out if this is above the middle of the ball, else the one further in.)
                    bool farOnTop = (farR > nearR) == (M(0.5 * (rowBottom.N + top.N), 0).Y > 0);
                    var p = rowBottom;
                    void Bridged((double N, double F) q) => roof[0] = Math.Max(roof[0], (farOnTop ? (q.F - p.F) * farR : (q.N - p.N) * nearR) / midR);
                    foreach (var (low, high, _) in set) { Bridged(low); p = high; }
                    Bridged(top);
                }

                var made = new Dictionary<long, List<Shape>>();
                List<Shape> Bay(double angle)
                {
                    long key = (long)Math.Round(angle * 1e9);
                    if (made.TryGetValue(key, out var have)) return have;
                    var hollows = new List<Shape>();
                    if (!lying)
                    {
                        var bars = new List<Shape>();
                        double pitch = size / narrow;
                        int columns = (int)Math.Floor((angle * narrow - 3 * web) / size + 1e-9) + 1;
                        for (int j = 0; j < columns; j++)
                            foreach (var (low, high, _) in set)
                            {
                                // (A web wide at the middle of the bar.)
                                double width = web / (0.5 * (M(low.N, 0).X + M(low.F, 1).X));
                                bars.Add(Turned(Bar(low, high), 0.5 * angle + (j - 0.5 * (columns - 1)) * pitch - 0.5 * width, width));
                            }
                        if (bars.Count > 0)
                        {
                            var cut = ctx.Kernel.Boolean(BooleanOp.Subtract, Turned(Between(rowBottom, top), 0, angle), bars);
                            if (ctx.Kernel.FaceCount(cut) != 6 + 4 * bars.Count) throw new FeatureException("Wall Infill: a bay of struts could not be made in the round wall.");
                            hollows.Add(cut);
                        }
                    }
                    else
                    {
                        var p = rowBottom;
                        foreach (var (low, high, _) in set) { hollows.Add(Turned(Between(p, low), 0, angle)); p = high; }
                        hollows.Add(Turned(Between(p, top), 0, angle));
                    }
                    return made[key] = hollows;
                }
                bool Fits(double turn, double angle)
                {
                    foreach (var (part, s0, s1, depth) in new[] { (0.0, rowBottom.N, top.N, skin), (1.0, rowBottom.F, top.F, wall - skin) })
                    {
                        int nu = Math.Max(1, (int)Math.Ceiling((s1 - s0) / (0.5 * size))), nv = Math.Max(1, (int)Math.Ceiling(angle * wide / (0.5 * size)));
                        for (int i = 0; i <= nu; i++)
                            for (int j = 0; j <= nv; j++)
                            {
                                var q = InSpace(M(s0 + (s1 - s0) * i / nu, part), turn + angle * j / nv);
                                if (Math.Abs(onFace.Closest(q)!.Value.Distance - depth) > even || rest.Closest(q)!.Value.Distance < skin - even) return false;
                            }
                    }
                    return true;
                }
                void Try(double turn, double angle, int cut)
                {
                    if (angle * narrow < 3 * web) return;
                    if (!Fits(turn, angle))
                    {
                        if (cut >= 3) return;
                        double halfWay = 0.5 * (angle - web / narrow);
                        Try(turn, halfWay, cut + 1); Try(turn + halfWay + web / narrow, halfWay, cut + 1);
                        return;
                    }
                    var move = Mat4d.RotateAbout(middle, up, turn);
                    foreach (var hollow in Bay(angle)) cells.Add(ctx.Kernel.Transform(hollow, move));
                    if (cells.Count > Most) throw new FeatureException($"Wall Infill: that would be more than {Most} hollows in one go. Make the Cell Size larger.");
                }
                for (int k = 0; k < around; k++) Try(k * 2 * Math.PI / around, whole, 0);
            }
        }
        // (So that the wall's other face, if it was picked as well, is not done again.)
        if (across >= 0) bays.Add((default, -1, across));
    }

    /// <summary>
    /// Cell: Struts. The core of a flat wall emptied and tied from skin to skin by slanted struts, added to
    /// <paramref name="cells"/> as the hollows to cut.
    ///
    /// Seen from the side (up the page is up the wall, the two skins left and right) one column of struts is a
    /// zigzag: a strut from the far skin up to the near one, a gap, a strut from the near skin up to the far one,
    /// and so on. The struts do not touch one another: where two meet a skin they stand a web or more apart, and
    /// the skin is what joins them. Columns stand a Cell Size apart along the wall.
    ///
    /// Printable is the rule everything here is worked out from. With Print Up given:
    ///  - How far each strut leans is chosen so that it rises at 45 degrees or steeper from level: as near 45
    ///    degrees within the wall as that allows (in an upright wall, exactly 45).
    ///  - The core is not emptied in one piece but in bays, with a web left between two bays. A bay's top and bottom
    ///    slope as the first kind of strut does, so the top of a bay is a 45 degree roof and not a flat one.
    ///    Its two ends are upright.
    ///  - A wall that stands (45 degrees off level or steeper): the skins hold themselves up, the struts are bars
    ///    a web square, and nothing at all has to be bridged.
    ///  - A wall that lies (nearer level than 45 degrees): the skin on top is a roof. Bars would hold it up only at
    ///    points, and a printer cannot lay a roof on points; so there the struts run the whole length of the bay as
    ///    slanted ribs, the roof is bridged from rib to rib, and the ribs are stood steep enough that no bridge is
    ///    longer than Longest Bridge. What is cut is then the channels between the ribs.
    ///
    /// Where bays go: the face's outline is boxed, up the wall and along it, and the box cut into bays about five
    /// Cell Sizes long and three turns of the zigzag high. A bay is used where it is a skin inside the outline and clear of its holes, and the body
    /// is exactly as thick as the wall all under it; one that is not is cut into four and each quarter tried again
    /// (three times at most), so the bays get smaller towards a slanting or round edge.
    ///
    /// One bay of each size is made (a slanted box; for bars, with each bar cut out of it, so that the bar is left
    /// standing when the bay is cut out of the wall) and moved to each place it is used.
    /// </summary>
    private void Trussed(EvalContext ctx, Frame3d plane, Region2d region, List<(Vec2d A, Vec2d B)> edges, Func<Vec2d, double?> thick, int face, double wall, double size, double web, double skin,
        double near, double bridge, List<Shape> cells, List<(Vec3d C, double R, int Face)> bays, double[] roof)
    {
        const double level = 0.70710678;
        Vec3d inward = -plane.ZDir, up = Up();
        double core = wall - 2 * skin;
        if (size < 2 * web) throw new FeatureException("Wall Infill: struts a web thick need to stand at least two webs apart (Cell Size).");
        // Up the wall: the way up, as nearly as the wall has it. (A wall lying dead level has none: its own first direction then.)
        double through = Vec3d.Dot(inward, up);
        var slope = up - inward * through;
        Vec3d rising = slope.Length > 1e-6 ? slope.Normalized() : plane.XDir, along = Vec3d.Cross(rising, inward);
        double climb = Vec3d.Dot(rising, up);
        bool lying = Math.Abs(through) > level + 1e-9;
        Vec2d rising2 = new(Vec3d.Dot(rising, plane.XDir), Vec3d.Dot(rising, plane.YDir)), along2 = new(Vec3d.Dot(along, plane.XDir), Vec3d.Dot(along, plane.YDir));

        // The outline in the wall's own up and along, and how far up the wall it goes.
        Vec2d Own(Vec2d p) => new(Vec2d.Dot(p, rising2), Vec2d.Dot(p, along2));
        var outline = edges.Select(e => (A: Own(e.A), B: Own(e.B))).ToList();
        double height = outline.Max(e => e.A.X) - outline.Min(e => e.A.X) - 2 * skin;

        // How far up the wall a strut goes while it crosses the core: the nearest to what is wanted at which it
        // still rises at 45 degrees. (way +1: from the picked face's skin to the far one; -1: back.)
        double Lean(int way, double wanted, double most)
        {
            double best = double.NaN;
            for (int i = 0; i <= 160; i++)
            {
                double a = i * core / 40;
                if (a > most + 1e-12) break;
                if (Math.Abs(way * core * through + a * climb) < level * Math.Sqrt(core * core + a * a) - 1e-9 * core) continue;
                if (double.IsNaN(best) || Math.Abs(a - wanted) < Math.Abs(best - wanted) - 1e-12) best = a;
            }
            return best;
        }
        // (Lying: the ribs lean no further than the bridge between two of them allows, which is a web of gap and
        // the two leans. Upright ribs are always allowed there, so the bridge can be brought down to a web.)
        double most = lying && bridge > 0 ? Math.Max(0, 0.5 * (bridge - web)) : double.MaxValue, wanted = Math.Min(core, most);
        double lean1 = Lean(1, wanted, most), lean2 = Lean(-1, wanted, most);
        if (lying && !double.IsNaN(lean1) && !double.IsNaN(lean2))
        {
            // Lying, the gaps cannot be stretched to make the ribs come out even with the wall (a gap is part of
            // a bridge), but the ribs can be stood a little steeper: of all the leans allowed, the one that
            // leaves the most of the core empty over the face's whole height, worked out as the bays will be.
            double best = -1;
            for (int i = 0; i <= 200; i++)
            {
                double a = i * core / 200;
                if (a > most + 1e-12) break;
                if (Math.Abs(core * through + a * climb) < level * Math.Sqrt(core * core + a * a) - 1e-9 * core || Math.Abs(-core * through + a * climb) < level * Math.Sqrt(core * core + a * a) - 1e-9 * core) continue;
                double foot = web * Math.Sqrt(core * core + a * a) / core, back = 2 * a + foot, turn = back + foot + 2 * web;
                // (Rows in a lying wall are one turn high: see below.)
                double room = height - a, usual = back + 2 * web;
                if (room <= 0) continue;
                int count = Math.Max(1, (int)Math.Round((room + foot) / (usual + foot)));
                double bay = (room - (count - 1) * foot) / count;
                int strokes = (int)Math.Floor((bay + foot + near) / turn);
                double empty = strokes < 1 ? 0 : count * strokes * (2 * a + 2 * web);
                if (empty > best + 1e-9) { best = empty; lean1 = lean2 = a; }
            }
        }
        if (double.IsNaN(lean1) || double.IsNaN(lean2))
            throw new FeatureException("Wall Infill: in a wall that leans like this one (a little steeper than 45 degrees off level) struts cannot all rise at 45 degrees without being many times longer than the wall is thick. Turn the part (Print Up), or use a cell.");
        // A strut a web thick, measured square to itself, stands on a skin for this much.
        double foot1 = web * Math.Sqrt(core * core + lean1 * lean1) / core, foot2 = web * Math.Sqrt(core * core + lean2 * lean2) / core;
        double margin = web;

        // A bay is drawn on the flat that stands up through the wall: X up the wall, Y in through it, and pushed
        // out along the wall (Z). A place in it is given as how far up the wall it would be on the near skin (so
        // that the bay, which slopes, is a plain box in these figures) and how far through the core, 0 to 1.
        var side = new Frame3d(plane.Origin, rising, inward);
        Vec2d P(double at, double part) => new(at + lean1 * part, skin + core * part);
        Region2d Shape4(params Vec2d[] p)
        {
            var corners = new List<Vec2d>();
            foreach (var x in p) if (corners.Count == 0 || (Vec2d.Distance(corners[^1], x) > 1e-9 && Vec2d.Distance(corners[0], x) > 1e-9)) corners.Add(x);
            return new Region2d(new Loop2d(corners.Select((x, i) => (Curve2d)new LineSeg2d(x, corners[(i + 1) % corners.Count])).ToList()));
        }
        // One column: which way each strut goes and where it starts, in a bay this long on the near skin.
        // The bay's own two ends slope the way a strut going in does, so they are the zigzag's first and last
        // strokes: after the bottom end comes a strut coming back, then one going in, one coming back, and so
        // on, ending with one coming back before the top end. (A strut going in right beside an end would only
        // leave a slit between the two.) Standing, the gaps are stretched so that the zigzag takes up the whole
        // bay; lying, a gap is part of a bridge and stays a web, and the bay is made no longer than its ribs take.
        (List<(bool Back, double At)> Struts, double Used) Column(double room)
        {
            var found = new List<(bool Back, double At)>();
            double back = lean1 + lean2 + foot2;
            int strokes = (int)Math.Floor((room + foot1 + near) / (back + foot1 + 2 * web));
            if (strokes >= 1)
            {
                double gap = lying ? web : (room - strokes * back - (strokes - 1) * foot1) / (2 * strokes), x = 0;
                for (int i = 0; i < strokes; i++)
                {
                    if (i > 0) { found.Add((false, x)); x += foot1; }
                    found.Add((true, x + gap));
                    x += gap + back + gap;
                }
                return (found, lying ? x : room);
            }
            // Too short for a strut that comes back: struts that go in, evenly set (lying: as many as keep every
            // bridge within the limit).
            int count = 1;
            if (lying && bridge > 0) while (count < 100 && (room - count * foot1) / (count + 1) > bridge + near) count++;
            double space = (room - count * foot1) / (count + 1);
            if (space < web - near) return (found, 0);
            for (int i = 0; i < count; i++) found.Add((false, space + i * (foot1 + space)));
            return (found, room);
        }
        // The two sides of a strut, on the near skin (part 0) and on the far one (part 1) and beyond.
        double Left(bool back, double at, double part) => back ? at + (lean1 + lean2) * (1 - part) : at;
        double Foot(bool back) => back ? foot2 : foot1;

        // A bay's two ends slope as a strut going in does, but for the floor of the lowest row, which is level:
        // nothing has to hold a floor up, and a sloping one would leave a wedge of solid at the foot of the wall
        // for nothing. In a wall that lies the top of the highest row is level too (both ends are just walls there).
        // A level end adds the wedge to the bay: on the far skin at the bottom, on the near skin at the top.
        Dictionary<(long, long, bool, bool), (List<Shape> Hollows, double Roof, double Used)> made = new();
        (List<Shape> Hollows, double Roof, double Used) Bay(double room, double length, bool levelFloor, bool levelTop)
        {
            var key = ((long)Math.Round(room * 1e6), (long)Math.Round(length * 1e6), levelFloor, levelTop);
            if (made.TryGetValue(key, out var have)) return have;
            double floorFar = levelFloor ? -lean1 : 0;
            var hollows = new List<Shape>();
            double widest = 0, used = room;
            if (!lying)
            {
                // Bars: the whole bay, with every bar cut out of it. (Each bar is drawn a quarter longer at either
                // end than the core is thick, so that it goes cleanly through the bay's two flat sides.)
                var bars = new List<Shape>();
                int columns = (int)Math.Floor((length - 2 * margin - web) / size + 1e-9) + 1;
                double first = 0.5 * (length - ((columns - 1) * size + web));
                for (int j = 0; j < columns; j++)
                {
                    foreach (var (back, at) in Column(room).Struts)
                    {
                        double f = Foot(back);
                        bars.Add(ctx.Kernel.Extrude(new PlanarProfile(side, Shape4(P(Left(back, at, -0.25), -0.25), P(Left(back, at, -0.25) + f, -0.25), P(Left(back, at, 1.25) + f, 1.25), P(Left(back, at, 1.25), 1.25))),
                            first + j * size, first + j * size + web));
                    }
                }
                if (bars.Count > 0)
                {
                    var whole = ctx.Kernel.Extrude(new PlanarProfile(side, Shape4(P(0, 0), P(levelTop ? room + lean1 : room, 0), P(room, 1), P(floorFar, 1))), 0, length);
                    var cut = ctx.Kernel.Boolean(BooleanOp.Subtract, whole, bars);
                    // (Every bar has to have come out as a hole right through the bay: four more faces each.)
                    if (ctx.Kernel.FaceCount(cut) != 6 + 4 * bars.Count) throw new FeatureException("Wall Infill: a bay of struts could not be made.");
                    hollows.Add(cut);
                }
            }
            else
            {
                // Ribs: the channels between them, each a slanted bar of nothing the length of the bay. The bay is
                // made only as long up the wall as its ribs take, so that the channel at either end is no wider
                // than the others.
                var (ribs, end) = Column(room);
                if (ribs.Count > 0)
                {
                    used = end;
                    double near0 = 0, far0 = floorFar;
                    void Channel(double nearTo, double farTo)
                    {
                        hollows.Add(ctx.Kernel.Extrude(new PlanarProfile(side, Shape4(P(near0, 0), P(nearTo, 0), P(farTo, 1), P(far0, 1))), 0, length));
                        // (The roof is the skin on top: the far one if in through the wall is up.)
                        widest = Math.Max(widest, through > 0 ? farTo - far0 : nearTo - near0);
                    }
                    foreach (var (back, at) in ribs)
                    {
                        Channel(Left(back, at, 0), Left(back, at, 1));
                        near0 = Left(back, at, 0) + Foot(back); far0 = Left(back, at, 1) + Foot(back);
                    }
                    Channel(levelTop ? used + lean1 : used, used);
                }
            }
            return made[key] = (hollows, widest, used);
        }

        // How far a piece of the outline is from a bay's box (0: it touches or crosses it), in the wall's own
        // up and along.
        static double Cross2(Vec2d a, Vec2d b) => a.X * b.Y - a.Y * b.X;
        static double ToPiece(Vec2d p, Vec2d a, Vec2d b)
        {
            Vec2d d = b - a, to = p - a;
            double t = d.LengthSquared > 0 ? Math.Clamp(Vec2d.Dot(to, d) / d.LengthSquared, 0, 1) : 0;
            return (to - d * t).Length;
        }
        static double Apart(Vec2d a, Vec2d b, Vec2d c, Vec2d d)
        {
            double d1 = Cross2(b - a, c - a), d2 = Cross2(b - a, d - a), d3 = Cross2(d - c, a - c), d4 = Cross2(d - c, b - c);
            if (d1 * d2 < 0 && d3 * d4 < 0) return 0;
            return Math.Min(Math.Min(ToPiece(a, c, d), ToPiece(b, c, d)), Math.Min(ToPiece(c, a, b), ToPiece(d, a, b)));
        }
        Vec2d OnFace(double u, double v) => rising2 * u + along2 * v;
        Vec3d InSpace(Vec2d p, double depth) => plane.Origin + plane.XDir * p.X + plane.YDir * p.Y + inward * depth;

        bool Fits(double u0, double u1, double v0, double v1)
        {
            if (!region.Contains(OnFace(0.5 * (u0 + u1), 0.5 * (v0 + v1)))) return false;
            Vec2d a = new(u0, v0), b = new(u1, v0), c = new(u1, v1), d = new(u0, v1);
            foreach (var e in outline)
            {
                bool inside = (e.A.X > u0 && e.A.X < u1 && e.A.Y > v0 && e.A.Y < v1) || (e.B.X > u0 && e.B.X < u1 && e.B.Y > v0 && e.B.Y < v1);
                if (inside) return false;
                if (Math.Min(Math.Min(Apart(e.A, e.B, a, b), Apart(e.A, e.B, b, c)), Math.Min(Apart(e.A, e.B, c, d), Apart(e.A, e.B, d, a))) < skin - near) return false;
            }
            // Even all under it: looked at no further apart than half a strut's spacing.
            int nu = (int)Math.Ceiling((u1 - u0) / (0.5 * size)), nv = (int)Math.Ceiling((v1 - v0) / (0.5 * size));
            for (int i = 0; i <= nu; i++)
                for (int j = 0; j <= nv; j++)
                    if (!(thick(OnFace(u0 + (u1 - u0) * i / nu, v0 + (v1 - v0) * j / nv)) is { } t && Math.Abs(t - wall) <= near)) return false;
            return true;
        }

        // A bay's place is given as where it is on the near skin (u0 to u1) and along the wall (v0 to v1); on the
        // far skin it is a lean further up, so what it covers of the face is u0 to u1 and a lean. The wall left
        // between a row and the one above is a web thick measured square to its slope.
        double leastUp = 2 * margin + foot1 + near, leastAlong = 2 * margin + web + near;
        double uMin = outline.Min(e => e.A.X) + skin, uMax = uMin + height - lean1, vMin = outline.Min(e => e.A.Y) + skin, vMax = outline.Max(e => e.A.Y) - skin;
        // A row is three turns of the zigzag high, or as high as a bay is long if that is more. In a wall that lies
        // it is one turn: the slanted wall between two rows is as good as a rib there, so short rows cost nothing,
        // and they follow a round or slanting outline much more closely. A bay is about five struts' spacings long.
        double oneTurn = lean1 + lean2 + foot2 + 2 * web, nominal = 5 * size, nominalUp = lying ? oneTurn : Math.Max(nominal, 3 * oneTurn + 2 * foot1);
        if (uMax - uMin < leastUp || vMax - vMin < leastAlong) return;

        void Put(double u0, double u1, double v0, double v1, bool levelFloor, bool levelTop)
        {
            var bay = Bay(u1 - u0, v1 - v0, levelFloor, levelTop);
            if (bay.Hollows.Count == 0) return;
            // (A bay of ribs may be shorter than its place: it is set in the middle of it.)
            double start = u0 + 0.5 * ((u1 - u0) - bay.Used);
            var corner = OnFace(start, v0);
            var middle = InSpace(OnFace(0.5 * (u0 + u1 + lean1), 0.5 * (v0 + v1)), 0.5 * wall);
            double r = 0.5 * Math.Sqrt((u1 - u0 + lean1) * (u1 - u0 + lean1) + (v1 - v0) * (v1 - v0) + core * core);
            // (Not where another picked face of the same wall has put a bay already.)
            if (bays.Any(x => x.R >= 0 && x.Face != face && Vec3d.Distance(x.C, middle) < x.R + r)) return;
            bays.Add((middle, r, face));
            var move = Mat4d.Translate(plane.XDir * corner.X + plane.YDir * corner.Y);
            foreach (var hollow in bay.Hollows) cells.Add(ctx.Kernel.Transform(hollow, move));
            roof[0] = Math.Max(roof[0], bay.Roof);
            if (cells.Count > Most) throw new FeatureException($"Wall Infill: that would be more than {Most} hollows in one go. Make the Cell Size larger.");
        }
        // Where the wall may be emptied at all. A plain wall (the whole of it good at one asking) is filled from edge
        // to edge. Any other is asked about square by square, a quarter of a Cell Size each (larger on a very large
        // face): the rows start at the lowest good square and stop at the highest (the wall of a hollowed box is not
        // a wall where the floor runs into it), and along a row the bays go where every square under it is good.
        bool plain = Fits(uMin, uMax + lean1, vMin, vMax);
        double square = Math.Max(0.25 * size, Math.Max(uMax + lean1 - uMin, vMax - vMin) / 250), low = uMin, high = uMax + lean1;
        bool[,] good = new bool[0, 0];
        if (!plain)
        {
            int nu = (int)Math.Floor((uMax + lean1 - uMin) / square + 1e-9), nv = (int)Math.Floor((vMax - vMin) / square + 1e-9);
            good = new bool[nu, nv];
            int first = -1, last = -1;
            for (int a = 0; a < nu; a++)
                for (int b = 0; b < nv; b++)
                    if (good[a, b] = Fits(uMin + a * square, uMin + (a + 1) * square, vMin + b * square, vMin + (b + 1) * square)) { if (first < 0) first = a; last = a; }
            if (first < 0) return;
            low = uMin + first * square; high = uMin + (last + 1) * square;
        }
        // One row: the stretches along it that may be emptied, each cut into equal bays. A row that can be filled
        // over less than three fifths of its length (the outline is slanting or round there) is cut in two up the
        // wall, twice at most, and each half done the same way.
        void Row(double u0, double u1, bool levelFloor, bool levelTop, int cut)
        {
            if (u1 - u0 < leastUp) return;
            var runs = new List<(double From, double To)>();
            if (plain) runs.Add((vMin, vMax));
            else
            {
                int a0 = (int)Math.Floor((u0 - uMin) / square + 1e-9), a1 = (int)Math.Ceiling((u1 + lean1 - uMin) / square - 1e-9) - 1, nv = good.GetLength(1);
                double from = double.NaN;
                for (int b = 0; b <= nv; b++)
                {
                    bool all = b < nv && a0 >= 0 && a1 < good.GetLength(0);
                    for (int a = a0; all && a <= a1; a++) all = good[a, b];
                    if (all && double.IsNaN(from)) from = vMin + b * square;
                    if (!all && !double.IsNaN(from)) { runs.Add((from, vMin + b * square)); from = double.NaN; }
                }
                double half = 0.5 * (u1 - u0 - foot1);
                if (cut < 2 && runs.Sum(x => x.To - x.From) < 0.6 * (vMax - vMin) && half >= 2 * leastUp)
                {
                    Row(u0, u0 + half, levelFloor, false, cut + 1);
                    Row(u1 - half, u1, false, levelTop, cut + 1);
                    return;
                }
            }
            foreach (var (from, to) in runs)
            {
                if (to - from < leastAlong) continue;
                int n = Math.Max(1, (int)Math.Round((to - from + web) / (nominal + web)));
                double each = (to - from - (n - 1) * web) / n;
                for (int k = 0; k < n; k++) Put(u0, u1, from + k * (each + web), from + k * (each + web) + each, levelFloor, levelTop);
            }
        }
        double top = high - lean1;
        if (top - low < leastUp) return;
        int rows = Math.Max(1, (int)Math.Round((top - low + foot1) / (nominalUp + foot1)));
        double rowUp = (top - low - (rows - 1) * foot1) / rows;
        for (int i = 0; i < rows; i++)
            Row(low + i * (rowUp + foot1), low + i * (rowUp + foot1) + rowUp, i == 0, lying && i == rows - 1, 0);
    }

    /// <summary>The hollows are all inside the wall: shown see-through while the dialog is open.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public override bool WorksInside => true;
    /// <summary>Show Inside: the bodies whose faces were picked stay see-through after the dialog is closed.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public override IEnumerable<string> SeeThrough => ShowInside ? Faces.Select(f => f.BodyKey).Distinct() : Array.Empty<string>();

    public override void Evaluate(EvalContext ctx)
    {
        double size = ctx.Length(Size, "Cell Size"), least = ctx.Length(Smallest, "Smallest Cell"), within = ctx.Length(Within, "Shrink Within");
        double web = ctx.Length(Web, "Web"), skin = ctx.Length(Skin, "Skin");
        if (!(size > 0)) throw new FeatureException("The cell size must be positive.");
        if (least < 0) throw new FeatureException("The smallest cell cannot be less than nothing.");
        // (None given: all cells one size.)
        if (!(least > 0) || least > size) least = size;
        if (!(web > 0)) throw new FeatureException("The web between cells must be positive.");
        if (!(skin > 0)) throw new FeatureException("The skin must be positive.");
        var places = Places(Aim);
        foreach (var point in AimPoints)
        {
            var sketch = ctx.Sketch(point.SketchId);
            if (!sketch.Model.Exists(point.PointId)) throw new FeatureException("Wall Infill: a sketch point the cells were aimed at was deleted.");
            places.Add(sketch.Frame.PointAt(sketch.Model.Point(point.PointId).Position));
        }
        bool round = Form == InfillForm.Round;

        foreach (var key in Faces.Select(f => f.BodyKey).Distinct())
        {
            var body = ctx.Body(key);
            if (body.Shape == null) throw new FeatureException("Reference bodies cannot be given an infill.");
            var shape = body.Shape;
            var faces = ctx.ResolveTopos(key, Faces.Where(f => f.BodyKey == key).Select(f => f.Topo));
            // (The body as it is before any cell is cut: every wall is measured against that.)
            var skinMesh = ctx.Kernel.Tessellate(shape, ctx.Tessellation);
            double span = ctx.Kernel.Bounds(shape).Diagonal, near = 1e-6 * (1 + span);
            var cells = new List<Shape>();
            // The cells put so far in this body, whichever face they were put from (two faces of one wall would
            // otherwise each fill it), kept by where they are in boxes a largest cell and a web wide, so that only
            // the ones near a place are asked about.
            double bin = size + web;
            // (The widest roof of any cell, see Roof.)
            var roof = new double[1];
            var put = new Dictionary<(int, int, int), List<(Vec3d C, double R)>>();
            // (The bays of struts put so far: where each is, the ball it lies in, and the face it was put from.)
            var bays = new List<(Vec3d C, double R, int Face)>();
            (int, int, int) Bin(Vec3d p) => ((int)Math.Floor(p.X / bin), (int)Math.Floor(p.Y / bin), (int)Math.Floor(p.Z / bin));
            foreach (int face in faces)
            {
                PlanarProfile profile;
                try { profile = ctx.Kernel.FaceProfile(shape, face); }
                catch (KernelException)
                {
                    // Not flat: a round wall (a dome, a post), filled along the wall's own bend.
                    if (!round) throw new FeatureException("Wall Infill: flat cells are cut straight through, which needs a flat wall. On a curved wall use Form: Round.");
                    Curved(ctx, shape, face, cells, places, size, least, within, web, skin, span, put, Bin, roof, bays, ctx.Length(Bridge, "Longest Bridge"));
                    continue;
                }
                var plane = profile.Plane;
                Vec3d inward = -plane.ZDir;
                Vec3d At(Vec2d p, double depth = 0) => plane.Origin + plane.XDir * p.X + plane.YDir * p.Y + inward * depth;
                // How thick the body is behind a point of the face: straight in to the first skin met.
                double? Thick(Vec2d p) => skinMesh.Raycast(new Ray3d(At(p, near), inward), out double t, out _) ? t + near : null;
                // How far a point in space is from the place it would point at (the nearest of them).
                Vec3d? Place(Vec3d p) => places.Count == 0 ? null : places.OrderBy(x => Vec3d.Distance(x, p)).First();

                foreach (var region in profile.Regions)
                {
                    // The outline as straight pieces, close enough to tell how far a cell is from it.
                    var edges = new List<(Vec2d A, Vec2d B)>();
                    foreach (var loop in region.Holes.Prepend(region.Outer))
                    {
                        var polygon = loop.ToPolygon(Math.Min(0.005, 0.01 * web));
                        for (int i = 0; i < polygon.Count; i++) edges.Add((polygon[i], polygon[(i + 1) % polygon.Count]));
                    }
                    double Clear(Vec2d p) => edges.Min(e =>
                    {
                        Vec2d d = e.B - e.A, to = p - e.A;
                        double along = d.LengthSquared > 0 ? Math.Clamp(Vec2d.Dot(to, d) / d.LengthSquared, 0, 1) : 0;
                        return (to - d * along).Length;
                    });
                    var box = region.Bounds();
                    // The places of one layer: staggered rows a given step apart, centred on the outline's box (so a
                    // face that is the same left and right gets a pattern that is too), shifted as a whole by a part
                    // of a step.
                    IEnumerable<Vec2d> Rows(double step, Vec2d shift)
                    {
                        double rise = step * Math.Sqrt(3) / 2;
                        int rows = (int)Math.Floor((box.Max.Y - box.Min.Y) / rise) + 1, columns = (int)Math.Floor((box.Max.X - box.Min.X) / step) + 2;
                        if ((long)rows * columns > 400000) throw new FeatureException("Wall Infill: the cells are too small for this face; make them (or the smallest of them) larger.");
                        double y0 = 0.5 * (box.Min.Y + box.Max.Y) - 0.5 * (rows - 1) * rise, x0 = 0.5 * (box.Min.X + box.Max.X) - 0.5 * (columns - 1) * step;
                        for (int r = 0; r < rows; r++)
                            for (int k = 0; k < columns; k++)
                                yield return new Vec2d(x0 + k * step + (r % 2 == 1 ? 0.5 * step : 0), y0 + r * rise) + shift;
                    }

                    // The wall: the thinnest the body is behind the face, looked for a small cell and a web apart.
                    double low = Math.Min(least, size);
                    var depths = Rows(low + web, Vec2d.Zero).Where(c => region.Contains(c) && Clear(c) >= 0.5 * low + web).Select(c => Thick(c)).ToList();
                    if (depths.Count == 0) continue;
                    if (depths.Any(d => d == null)) throw new FeatureException("Wall Infill: the body could not be measured behind the picked face.");
                    double wall = depths.Min(d => d!.Value), room = wall - 2 * skin;
                    if (!(room > 1e-3)) throw new FeatureException($"Wall Infill: the wall behind the face is {wall:0.###} mm thick, which leaves no room between two skins of {skin:0.###} mm.");

                    if (Cell == InfillCell.Struts)
                    {
                        Trussed(ctx, plane, region, edges, Thick, face, wall, size, web, skin, near, ctx.Length(Bridge, "Longest Bridge"), cells, bays, roof);
                        continue;
                    }

                    // The sizes: a round cell has to fit between the skins whichever way it points.
                    double largest = round ? Math.Min(size, room) : size, smallest = Math.Min(low, largest);
                    bool graded = places.Count > 0 && smallest < largest - near && within > 0;
                    double SizeAt(Vec3d p) => graded ? smallest + (largest - smallest) * Math.Min(1, Vec3d.Distance(Place(p)!.Value, p) / within) : largest;
                    double least_ = graded ? smallest : largest;

                    // Where a cell could go. One size: a cell and a web apart, each layer in the hollows of the one
                    // before. Several sizes: four times as many each way, to choose among.
                    double step = graded ? 0.5 * (smallest + web) : largest + web, apart = step * Math.Sqrt(2.0 / 3);
                    // (Of several sizes the largest may only fit half way through the wall: an odd number of layers
                    // then, so that one of them is there.)
                    int layers = !round ? 1 : graded ? 2 * (int)Math.Floor(0.5 * (room - least_) / apart + 1e-9) + 1 : (int)Math.Floor((room - least_) / apart + 1e-9) + 1;
                    var spots = new List<(Vec2d On, double Depth)>();
                    for (int layer = 0; layer < layers; layer++)
                    {
                        double depth = 0.5 * wall + (layer - 0.5 * (layers - 1)) * apart;
                        var shift = layer % 2 == 1 ? new Vec2d(0.5 * step, step * Math.Sqrt(3) / 6) : Vec2d.Zero;
                        foreach (var c in Rows(step, shift))
                            if (region.Contains(c) && Clear(c) >= 0.5 * least_ + web) spots.Add((c, depth));
                        if (spots.Count > 2000000) throw new FeatureException("Wall Infill: the cells are too small for this wall; make them (or the smallest of them) larger.");
                    }
                    // (From the place aimed at outwards: the small cells first, the larger fitted round them.)
                    if (graded) spots = spots.OrderBy(x => Vec3d.Distance(Place(At(x.On, x.Depth))!.Value, At(x.On, x.Depth))).ToList();

                    foreach (var (on, depth) in spots)
                    {
                        // (A flat cell is kept apart from the others by its place on the face alone.)
                        var centre = At(on, round ? depth : 0.5 * wall);
                        double s = SizeAt(centre), r = 0.5 * s;
                        if (round && (depth - r < skin - near || depth + r > wall - skin + near)) continue;
                        if (Clear(on) < r + web - near) continue;
                        var home = Bin(centre);
                        bool free = true;
                        for (int i = -1; i <= 1 && free; i++)
                            for (int j = -1; j <= 1 && free; j++)
                                for (int k = -1; k <= 1 && free; k++)
                                    if (put.TryGetValue((home.Item1 + i, home.Item2 + j, home.Item3 + k), out var there))
                                        free = there.All(x => Vec3d.Distance(x.C, centre) >= x.R + r + web - near);
                        if (!free) continue;
                        // Even all under the cell: at its centre, at six places round its circle and at six half
                        // way out, between those.
                        bool even = Thick(on) is { } middle && Math.Abs(middle - wall) <= near;
                        for (int j = 0; j < 12 && even; j++)
                        {
                            double a = j * Math.PI / 6;
                            even = Thick(on + new Vec2d(Math.Cos(a), Math.Sin(a)) * (j % 2 == 0 ? r : 0.5 * r)) is { } d && Math.Abs(d - wall) <= near;
                        }
                        if (!even) continue;
                        if (!put.TryGetValue(home, out var list)) put[home] = list = new();
                        list.Add((centre, r));

                        // Which way it points: at the nearest of the places. A round cell straight at it, wherever
                        // in space it is; a flat one as nearly as it can within the wall.
                        var to = (Place(centre) ?? centre) - centre;
                        // (A Drop points up, the way the part is printed, not at the place.)
                        if (Cell == InfillCell.Drop) to = Up();
                        if (round)
                        {
                            var along = to.Length > 1e-9 * (1 + span) ? to.Normalized() : plane.XDir;
                            cells.Add(Round(ctx.Kernel, Cell, centre, along, s));
                            roof[0] = Math.Max(roof[0], Roof(Cell, true, s, along, Up(), 0));
                        }
                        else
                        {
                            var flat = new Vec2d(Vec3d.Dot(to, plane.XDir), Vec3d.Dot(to, plane.YDir));
                            var along = flat.Length > 1e-9 * (1 + span) ? flat / flat.Length : new Vec2d(1, 0);
                            cells.Add(ctx.Kernel.Extrude(new PlanarProfile(plane, new Region2d(Outline(Cell, on, along, s))), -(wall - skin), -skin));
                            roof[0] = Math.Max(roof[0], Roof(Cell, false, s, plane.ZDir, Up(), room));
                        }
                        if (cells.Count > Most) throw new FeatureException($"Wall Infill: that would be more than {Most} cells in one go. Make the cells (or the smallest of them) larger, or the web wider.");
                    }
                }
            }
            if (cells.Count == 0) throw new FeatureException("Wall Infill: no cell fits. The cells may be too large for the face, or the wall behind it not even anywhere.");
            // Printable: no cell's roof wider than the printer can bridge.
            double bridge = ctx.Length(Bridge, "Longest Bridge");
            if (bridge > 0)
            {
                double widest = roof[0];
                if (widest > bridge + 1e-6)
                    throw new FeatureException(Cell == InfillCell.Struts
                        ? $"Wall Infill: printed with {PrintUp} up, the skin over the emptied wall has to be bridged for {widest:0.##} mm, which is more than the Longest Bridge of {bridge:0.##} mm and would droop. Raise the limit (0: not checked), or print the wall standing."
                        : $"Wall Infill: printed with {PrintUp} up, a cell's roof is flat or nearly flat for {widest:0.##} mm, which is more than the Longest Bridge of {bridge:0.##} mm and would droop. Use smaller cells, or the Drop cell (its roof is pointed and prints at any size), or raise the limit (0: not checked).");
            }
            var made = ctx.Kernel.Boolean(BooleanOp.Subtract, shape, cells);
            // Every cell has to have come out as a closed hollow of its own, touching nothing: the body then has
            // all the faces it had and all of every cell's, no more and no fewer. (The wall was measured at
            // thirteen places under each cell; a small hole or pocket between those places would be cut into.)
            if (ctx.Kernel.FaceCount(made) != ctx.Kernel.FaceCount(shape) + cells.Sum(c => ctx.Kernel.FaceCount(c)))
                throw new FeatureException("Wall Infill: a cell would break into something inside the wall (a hole or a pocket the cells do not clear). Use smaller cells or a thicker skin.");
            ctx.ReplaceBody(body, made);
        }
    }
}
