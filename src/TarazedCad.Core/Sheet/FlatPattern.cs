using TarazedCad.Core.Features;
using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Mathematics;

namespace TarazedCad.Core.Sheet;

/// <summary>A bend line of a flat pattern: the middle of the strip of sheet the bend is made from.</summary>
/// <param name="Up">True when the sheet is folded toward its top face there (the face the pattern is seen from).</param>
/// <param name="Angle">How far the bend turns, in radians.</param>
/// <param name="Radius">The inside radius.</param>
/// <param name="Allowance">The width of the strip: angle × (radius + K × thickness).</param>
public sealed record FlatBendLine(Vec2d A, Vec2d B, bool Up, double Angle, double Radius, double Allowance, string FeatureName)
{
    /// <summary>
    /// The stretches of the line that have sheet under them. One stretch, the whole line, unless cuts cross the bend
    /// (a slot over the bend leaves two; a notch at one end shortens it).
    /// </summary>
    public IReadOnlyList<(Vec2d A, Vec2d B)> Pieces { get; init; } = new[] { (A, B) };
    /// <summary>The length of the line that is really folded: its pieces added up.</summary>
    public double Length => Pieces.Sum(p => Vec2d.Distance(p.A, p.B));
}

/// <summary>
/// One piece of a flat pattern and how it came to lie there (Refold uses it to carry what was cut while the sheet
/// was flat back into the folded body). A plate: its outline in the pattern, and the move in space that laid the
/// folded plate flat. A bend: the strip it is made from, a point (s, a) of the bend (s along its axis from where
/// it begins, a the angle round it) lying at Origin + Along × s + Across × (a / angle × allowance).
/// </summary>
public sealed record FlatPart(int PlateId, int BendId, List<Region2d> Regions, Mat4d Move, Vec2d Origin, Vec2d Along, Vec2d Across);

/// <summary>
/// A sheet body laid flat: its outline with every hole, and its bend lines, in the two directions of the first
/// plate's frame, seen from the top face.
/// </summary>
public sealed record FlatPattern
{
    public required string BodyKey { get; init; }
    public required double Thickness { get; init; }
    public required double KFactor { get; init; }
    /// <summary>The outline: usually one region; each with its holes.</summary>
    public required List<Region2d> Regions { get; init; }
    public required List<FlatBendLine> Bends { get; init; }
    public required Box2d Bounds { get; init; }
    /// <summary>The first plate's frame in the body's own coordinates: where the pattern lies before it is placed.</summary>
    public required Frame3d RootFrame { get; init; }
    /// <summary>The flat body the Flat Pattern feature made from this pattern (its key), or empty.</summary>
    public string FlatBodyKey { get; init; } = "";
    /// <summary>
    /// Where the pattern lies on that flat body's top face, in the body's own (component) coordinates: a point (x, y)
    /// of the pattern is at <c>Placed.PointAt(x, y)</c>. The 3D view draws the bend lines there.
    /// </summary>
    public Frame3d Placed { get; init; }
    /// <summary>The area of sheet the pattern takes, exactly (round holes as circles, not as polygons).</summary>
    public double Area => ExactRegionBoolean.Area(Regions);
    /// <summary>What the pattern leaves out or shows differently from the folded body, in words (countersinks shown
    /// as their through holes, pockets that do not go through, bevelled outlines shown at their full extent).</summary>
    public List<string> Notes { get; init; } = new();
    /// <summary>The pattern piece by piece: each plate and each bend's strip, where it lies and how it got there.</summary>
    public List<FlatPart> Parts { get; init; } = new();

    /// <summary>The size and the bend table in words (the feature's report).</summary>
    public string Report()
    {
        var size = Bounds.Size;
        var lines = new List<string> { $"Flat size {size.X:0.###} x {size.Y:0.###} mm, {Thickness:0.###} mm thick, K-factor {KFactor:0.###}. {Bends.Count} bend{(Bends.Count == 1 ? "" : "s")}." };
        int n = 1;
        foreach (var b in Bends)
            lines.Add($"Bend {n++} ({b.FeatureName}): {(b.Up ? "up" : "down")} {b.Angle * 180 / Math.PI:0.###} deg, inside radius {b.Radius:0.###} mm, {b.Length:0.###} mm long{(b.Pieces.Count > 1 ? $" in {b.Pieces.Count} pieces" : "")}, allowance {b.Allowance:0.####} mm.");
        lines.AddRange(Notes);
        return string.Join("\n", lines);
    }
}

/// <summary>
/// Lays a sheet body flat.
/// </summary>
/// <remarks>
/// <para>
/// The lengths come from the formula, never from measuring triangles. Starting at the first plate, each plate
/// across a bend is turned back about the bend's axis by the bend's angle, which lays it in the plane of the plate
/// it hangs on with the bend shrunk to nothing, and is then moved outward by the bend allowance,
/// angle × (inside radius + K × thickness): the width of flat sheet the bend is made from.
/// </para>
/// <para>
/// The outline of each plate is read from the finished solid: the real face that lies on the plate, with every hole
/// and notch that later features cut, is carried through the same move. Then the plates and the strips of the
/// bends are stitched into one outline along the lines where they meet.
/// </para>
/// <para>
/// Before any of that every face of the solid is accounted for. A face must be the top or bottom of a plate, the
/// inside or outside of a bend, the end of a bend, or lie wholly within one plate's thickness (a plate's edge, a
/// hole's wall, and also whatever was cut only part way into the plate: a countersink's cone, a counterbore's
/// floor, a bevel or a round on an edge, a pocket's floor). Anything else (a lump joined on, something raised
/// above a plate) has no place in a flat sheet, and the body is refused with that face named.
/// </para>
/// <para>
/// CUTS ACROSS A BEND. A bend is a piece of a hollow cylinder, and laid flat it is a strip: along the bend's
/// axis nothing changes, and round the bend an angle a becomes the distance a / angle × allowance. A cut whose
/// walls are flat and stand square to the bend line (the two sides of a slot that runs from one plate over the
/// bend into the next; a notch at a bend's end) meets the bend's faces in arcs at one place along the axis:
/// laid flat, straight lines across the strip. A wall that runs along the bend line meets them in straight
/// lines at one angle: laid flat, a line along the strip. So what is left of the bend's two round faces is
/// read from the solid, each edge of it must be one of those two kinds, and the strip is the rectangles
/// between them (the metal that is there on the inside face or on the outside face, as for a plate). Any other
/// cut in a bend (a slanted wall, a round hole: their edges on the cylinder are not straight when laid flat) is
/// refused by name; the exact curve it would need is not worked out.
/// </para>
/// <para>
/// THE RULE for what was cut only part way: the flat pattern is what is cut THROUGH the sheet, so a plate's
/// outline in the pattern is the metal that is there on its top face or on its bottom face (the two faces'
/// outlines joined, exactly, by <see cref="ExactRegionBoolean"/>). A hole that is wider on one face (a
/// countersink, a counterbore) so shows as the hole that goes through; an outline that is smaller on one face
/// (a bevel or a round along an edge) shows at its full extent; a hollow on one face with metal under it (a
/// pocket) does not show. Each of these is counted and said in the report.
/// </para>
/// </remarks>
public static class SheetUnfold
{
    public static FlatPattern Unfold(IGeometryKernel kernel, Shape shape, ShapeMesh mesh, SheetRecord rec, string bodyKey, string bodyName)
    {
        if (!kernel.Capabilities.HasFlag(KernelCaps.ExactBrep) || !kernel.Capabilities.HasFlag(KernelCaps.FaceProfile))
            throw new FeatureException($"A flat pattern needs exact faces to read the outline from; the {kernel.Name} has triangles only.");
        if (rec.Plates.Count == 0) throw new FeatureException($"{bodyName} has no plate.");
        double T = rec.Thickness;
        double scale = Math.Max(1, mesh.Bounds().Diagonal);
        double tol = 1e-6 * scale, tolDir = 1e-7;
        string Cannot(string why) => $"{bodyName} cannot be laid flat: {why}";

        // ---- where each plate goes when the body is laid flat (a move in space; the first plate stays) ----
        var plates = rec.Plates.ToDictionary(p => p.Id);
        var move = new Dictionary<int, Mat4d> { [rec.Plates[0].Id] = Mat4d.Identity };
        foreach (var b in rec.Bends.OrderBy(b => b.Id))
        {
            if (!move.TryGetValue(b.PlateA, out var ua)) throw new FeatureException(Cannot($"the bend made by '{b.FeatureName}' hangs on a plate that is not joined to the first plate."));
            double ba = rec.Rule.BendAllowance(b.Angle, b.Radius);
            move[b.PlateB] = ua * Mat4d.Translate(b.Out * ba) * Mat4d.RotateAbout(b.Center, b.Axis, -b.Angle);
        }
        var root = rec.Plates[0].Frame;
        Vec2d Flat(Vec3d p) => root.ToLocal(p);

        // ---- the solid's faces: the points of each, and one point well inside each ----
        int faces = mesh.Faces.Count;
        var points = new HashSet<int>[faces];
        var trianglesOf = new List<int>[faces];
        var inside = new Vec3d[faces];
        var biggest = new double[faces];
        for (int t = 0; t < mesh.TriangleCount; t++)
        {
            int f = mesh.TriangleFace[t];
            if (f < 0 || f >= faces) continue;
            points[f] ??= new HashSet<int>();
            (trianglesOf[f] ??= new List<int>()).Add(t);
            for (int k = 0; k < 3; k++) points[f].Add(mesh.Indices[3 * t + k]);
            var (a, b2, c) = mesh.Triangle(t);
            var cross = Vec3d.Cross(b2 - a, c - a);
            double area = cross.Length;
            if (area > biggest[f]) { biggest[f] = area; inside[f] = (a + b2 + c) / 3; }
        }
        string Describe(int f)
        {
            var m = mesh.Faces[f];
            var at = points[f] is { Count: > 0 } ? inside[f] : m.Origin;
            string kind = m.Kind switch { SurfaceKind.Plane => "a flat face", SurfaceKind.Cylinder => $"a round face of radius {m.Radius:0.###} mm", SurfaceKind.Cone => "a cone face", SurfaceKind.Sphere => "a ball face", SurfaceKind.Torus => "a ring face", _ => "a curved face" };
            return $"{kind} at ({at.X:0.##}, {at.Y:0.##}, {at.Z:0.##}) (face {f + 1})";
        }

        // A point is in a plate's thickness when it is between the plate's two faces and within the outline the
        // plate was made with (taken as a box: enough to tell a plate's own walls from something elsewhere at the
        // same height).
        var outlineBox = rec.Plates.ToDictionary(p => p.Id, p => p.Outline.Bounds());
        bool InThickness(SheetPlate p, Vec3d v)
        {
            double z = Vec3d.Dot(v - p.Frame.Origin, p.Frame.ZDir);
            return z <= tol && z >= -T - tol && outlineBox[p.Id].Contains(p.Frame.ToLocal(v), tol);
        }
        // A point is on a section of a bend when it lies in the piece of ring the bend's section is, within the
        // bend's length. (At one of its two ends that is the bend's end face. Anywhere between, it is the wall of a
        // cut across the bend; the bend's own faces are read further down and say whether that cut can be laid flat.)
        bool OnBendEnd(SheetBend b, Vec3d v)
        {
            var d = v - b.Center;
            double s = Vec3d.Dot(d, b.Axis);
            if (s < -tol || s > b.Length + tol) return false;
            var radial = d - b.Axis * s;
            double r = radial.Length;
            if (r < b.Radius - tol || r > b.Radius + T + tol) return false;
            double angle = Round(b, Math.Atan2(Vec3d.Dot(radial, b.Out), -Vec3d.Dot(radial, b.Side)));
            return angle >= -1e-6 && angle <= b.Angle + 1e-6;
        }

        // The angle round a bend runs from 0 to the bend's angle. Atan2 answers between minus and plus a half turn, and
        // for a bend of a half turn (a hem) its far end comes out as plus or minus pi by the last bit of rounding:
        // an answer more than a half turn below the bend's middle is the same place one turn on.
        static double Round(SheetBend b, double angle) => angle < b.Angle / 2 - Math.PI ? angle + 2 * Math.PI : angle;

        var tops = rec.Plates.ToDictionary(p => p.Id, _ => new List<int>());
        var bottoms = rec.Plates.ToDictionary(p => p.Id, _ => new List<int>());
        var inner = rec.Bends.ToDictionary(b => b.Id, _ => new List<int>());
        var outer = rec.Bends.ToDictionary(b => b.Id, _ => new List<int>());
        for (int f = 0; f < faces; f++)
        {
            if (points[f] is not { Count: > 0 }) continue;
            var m = mesh.Faces[f];
            var pts = points[f].Select(i => mesh.Positions[i]).ToList();
            bool placed = false;
            if (m.Kind == SurfaceKind.Plane)
            {
                var n = m.Direction.Normalized();
                foreach (var p in rec.Plates)
                {
                    double along = Vec3d.Dot(n, p.Frame.ZDir);
                    if (Math.Abs(along) < 1 - tolDir || !p.Outline.Contains(p.Frame.ToLocal(inside[f]))) continue;
                    double level = along > 0 ? 0 : -T;
                    if (!pts.All(v => Math.Abs(Vec3d.Dot(v - p.Frame.Origin, p.Frame.ZDir) - level) < tol)) continue;
                    (along > 0 ? tops : bottoms)[p.Id].Add(f);
                    placed = true;
                    break;
                }
                // Wholly within one plate's thickness: an edge of the plate, or something cut part way into it (the
                // floor of a counterbore or a pocket, a bevel).
                placed = placed || rec.Plates.Any(p => pts.All(v => InThickness(p, v)));
                // Or a wall through the thickness, the end of a bend, or both in one face (a plate's edge, a bend's
                // end and the next plate's edge often lie in one plane and are one face of the solid).
                placed = placed || pts.All(v => rec.Plates.Any(p => Math.Abs(Vec3d.Dot(n, p.Frame.ZDir)) < tolDir && InThickness(p, v))
                                              || rec.Bends.Any(b => Math.Abs(Vec3d.Dot(n, b.Axis)) > 1 - tolDir && OnBendEnd(b, v)));
                // Or the wall of a cut that lies in a bend and runs along it (a slot that ends inside the bend).
                placed = placed || pts.All(v => rec.Bends.Any(b => OnBendEnd(b, v)) || rec.Plates.Any(p => InThickness(p, v)));
            }
            else if (m.Kind == SurfaceKind.Cylinder)
            {
                var axis = m.Direction.Normalized();
                foreach (var b in rec.Bends)
                {
                    if (Math.Abs(Vec3d.Dot(axis, b.Axis)) < 1 - tolDir) continue;
                    var off = m.Origin - b.Center;
                    if ((off - b.Axis * Vec3d.Dot(off, b.Axis)).Length > tol) continue;
                    // Two flanges on one edge have bends about the same line: the face belongs to the bend whose
                    // length it lies within.
                    if (!pts.All(v => { double along = Vec3d.Dot(v - b.Center, b.Axis); return along > -tol && along < b.Length + tol; })) continue;
                    if (Math.Abs(m.Radius - b.Radius) < tol) { inner[b.Id].Add(f); placed = true; break; }
                    if (Math.Abs(m.Radius - b.Radius - T) < tol) { outer[b.Id].Add(f); placed = true; break; }
                }
                // Or a round hole, a rounded corner of a plate's outline, a round along an edge: within one plate.
                placed = placed || rec.Plates.Any(p => pts.All(v => InThickness(p, v)));
            }
            else
            {
                // Any other face (an oval hole's wall, a curved outline, a countersink's cone): within one plate.
                placed = rec.Plates.Any(p => pts.All(v => InThickness(p, v)));
            }
            if (!placed && m.Kind != SurfaceKind.Plane && rec.Bends.FirstOrDefault(b => pts.Any(v => OnBendEnd(b, v))) is { } crossed)
                throw new FeatureException(Cannot($"{Describe(f)} cuts into the bend made by '{crossed.FeatureName}'. Only cuts with flat walls, square to the bend line or along it, " +
                    "are laid flat across a bend (a slot, a notch); a round hole or a curved cut on a bend is not. Move it onto a plate, or make it a slot with straight sides."));
            if (!placed)
                throw new FeatureException(Cannot($"{Describe(f)} is neither a plate, a bend, nor a cut within a plate's thickness. " +
                    "(Something joined on or raised above a plate, or a round or bevel on a bend, has no place in a flat sheet.)"));
        }

        // ---- the plates' outlines, read from the solid and carried to where the plate lies flat ----
        var pieces = new List<Region2d>();
        var parts = new List<FlatPart>();
        var notes = new List<string>();
        double pieceArea = 0;
        int dressed = 0, pockets = 0;
        static bool Same(Loop2d a, Loop2d b, double tol)
        {
            Box2d ba = a.Bounds(), bb = b.Bounds();
            return Vec2d.Distance(ba.Min, bb.Min) < tol && Vec2d.Distance(ba.Max, bb.Max) < tol && Math.Abs(Math.Abs(ExactRegionBoolean.SignedArea(a)) - Math.Abs(ExactRegionBoolean.SignedArea(b))) < tol * Math.Max(1, ba.Size.X + ba.Size.Y);
        }
        foreach (var p in rec.Plates)
        {
            string plate = $"the plate made by '{p.FeatureName}'";
            if (tops[p.Id].Count == 0 || bottoms[p.Id].Count == 0) throw new FeatureException(Cannot($"nothing is left of a face of {plate}."));
            var u = move[p.Id];
            List<Region2d> Read(List<int> list)
            {
                var keep = new List<Region2d>();
                foreach (int f in list)
                {
                    var prof = kernel.FaceProfile(shape, f);
                    foreach (var r in prof.Regions) keep.Add(r.Transformed(q => Flat(u.TransformPoint(prof.Plane.PointAt(q)))).Normalized());
                }
                return keep;
            }
            List<Region2d> top = Read(tops[p.Id]), bottom = Read(bottoms[p.Id]);
            // The metal that is there on either face: what is open on BOTH faces is what goes through.
            var through = ExactRegionBoolean.Union(top, bottom, tol);
            double outline = through.Sum(r => Math.Abs(ExactRegionBoolean.SignedArea(r.Outer)));
            if (Math.Abs(outline - top.Sum(r => Math.Abs(ExactRegionBoolean.SignedArea(r.Outer)))) > tol * scale || Math.Abs(outline - bottom.Sum(r => Math.Abs(ExactRegionBoolean.SignedArea(r.Outer)))) > tol * scale)
                notes.Add($"The outline of {plate} is bevelled, rounded or stepped on one face: shown at its full extent.");
            var topHoles = top.SelectMany(r => r.Holes).ToList();
            var bottomHoles = bottom.SelectMany(r => r.Holes).ToList();
            var throughHoles = through.SelectMany(r => r.Holes).ToList();
            dressed += throughHoles.Count(h => !(topHoles.Any(t => Same(t, h, tol)) && bottomHoles.Any(b => Same(b, h, tol))));
            // A hollow in one face with no through hole anywhere inside it is a pocket.
            pockets += topHoles.Concat(bottomHoles).Count(h => !throughHoles.Any(t => h.Bounds().Contains(t.Bounds().Center, tol)));
            pieces.AddRange(through);
            parts.Add(new FlatPart(p.Id, -1, through, u, Vec2d.Zero, Vec2d.Zero, Vec2d.Zero));
            pieceArea += ExactRegionBoolean.Area(through);
        }
        if (dressed > 0) notes.Add($"{dressed} hole{(dressed == 1 ? " is" : "s are")} wider on one face (countersunk, counterbored or bevelled): shown as {(dressed == 1 ? "its through hole" : "their through holes")}.");
        if (pockets > 0) notes.Add($"{pockets} pocket{(pockets == 1 ? " that does" : "s that do")} not go through {(pockets == 1 ? "is" : "are")} not shown.");

        // ---- the strip each bend is made from, read from the solid, and its middle line ----
        // On a bend's round face a point is (s, a): s along the axis from the bend's beginning, a the angle round
        // it. Laid flat that is s along the bend line and a / angle × allowance across the strip.
        var bendLines = new List<FlatBendLine>();
        int slanted = 0;
        foreach (var b in rec.Bends.OrderBy(b => b.Id))
        {
            string name = $"the bend made by '{b.FeatureName}'";
            if (inner[b.Id].Count + outer[b.Id].Count == 0) throw new FeatureException(Cannot($"{name} is no longer in the body."));
            (double S, double A) On(Vec3d v)
            {
                var d = v - b.Center;
                double along = Vec3d.Dot(d, b.Axis);
                var radial = d - b.Axis * along;
                return (along, Round(b, Math.Atan2(Vec3d.Dot(radial, b.Out), -Vec3d.Dot(radial, b.Side))));
            }
            // The places along the axis and the angles where an edge of the bend's faces lies: every edge must keep
            // to one of them (an arc round the bend at one place, or a straight line along it at one angle).
            double tolA = tol / b.Radius;
            var places = new List<double> { 0, b.Length };
            var angles = new List<double> { 0, b.Angle };
            foreach (int f in inner[b.Id].Concat(outer[b.Id]))
                foreach (var e in mesh.Edges.Where(e => !e.IsSeam && e.Points.Count >= 2 && (e.FaceA == f || e.FaceB == f)))
                {
                    var on = e.Points.Select(On).ToList();
                    bool onePlace = on.All(q => Math.Abs(q.S - on[0].S) < tol), oneAngle = on.All(q => Math.Abs(q.A - on[0].A) < tolA);
                    if (!onePlace && !oneAngle)
                        throw new FeatureException(Cannot($"a cut crosses {name} at a slant or along a curve. Only cuts with flat walls, square to the bend line or along it, are laid flat across a bend " +
                            "(a slot, a notch). Make the cut's sides square to the bend, or keep it on a plate."));
                    places.Add(on[0].S); places.Add(on[^1].S); angles.Add(on[0].A); angles.Add(on[^1].A);
                }
            static List<double> Distinct(List<double> values, double lo, double hi, double tol)
            {
                var keep = new List<double>();
                foreach (double v in values.Select(v => Math.Clamp(v, lo, hi)).OrderBy(v => v))
                    if (keep.Count == 0 || v - keep[^1] > tol) keep.Add(v);
                return keep;
            }
            places = Distinct(places, 0, b.Length, tol);
            angles = Distinct(angles, 0, b.Angle, tolA);
            // Which rectangles between those lines have metal: the middle of each is looked for among the face's
            // triangles (in the face's own two directions, where its edges are straight lines).
            bool[,] Filled(List<int> list)
            {
                var filled = new bool[places.Count - 1, angles.Count - 1];
                var corners = new List<(double S, double A)[]>();
                foreach (int f in list)
                    foreach (int t in trianglesOf[f] ?? new List<int>())
                    {
                        var (p0, p1, p2) = mesh.Triangle(t);
                        corners.Add(new[] { On(p0), On(p1), On(p2) });
                    }
                for (int i = 0; i < places.Count - 1; i++)
                    for (int j = 0; j < angles.Count - 1; j++)
                    {
                        double ps = (places[i] + places[i + 1]) / 2, pa = (angles[j] + angles[j + 1]) / 2;
                        foreach (var c in corners)
                        {
                            double Edge((double S, double A) u, (double S, double A) v) => (v.S - u.S) * (pa - u.A) - (v.A - u.A) * (ps - u.S);
                            double e0 = Edge(c[0], c[1]), e1 = Edge(c[1], c[2]), e2 = Edge(c[2], c[0]);
                            if ((e0 >= 0 && e1 >= 0 && e2 >= 0) || (e0 <= 0 && e1 <= 0 && e2 <= 0)) { filled[i, j] = true; break; }
                        }
                    }
                return filled;
            }
            bool[,] onInner = Filled(inner[b.Id]), onOuter = Filled(outer[b.Id]);
            bool differ = false;
            var metal = new bool[places.Count - 1, angles.Count - 1];
            for (int i = 0; i < places.Count - 1; i++)
                for (int j = 0; j < angles.Count - 1; j++)
                {
                    // The metal that is there on either face, as for a plate.
                    metal[i, j] = onInner[i, j] || onOuter[i, j];
                    differ |= onInner[i, j] != onOuter[i, j];
                }
            if (differ) slanted++;

            var ua = move[b.PlateA];
            double ba = rec.Rule.BendAllowance(b.Angle, b.Radius);
            // The line on plate A where the bend begins (on the face the bend turns to), in space, then flat.
            var start = b.Center - b.Side * b.Radius;
            Vec2d s0 = Flat(ua.TransformPoint(start)), s1 = Flat(ua.TransformPoint(start + b.Axis * b.Length));
            Vec2d o = (Flat(ua.TransformPoint(start + b.Out)) - s0).Normalized();
            Vec2d along2 = (s1 - s0).Normalized();
            Vec2d At(double place, double angle) => s0 + along2 * place + o * (angle / b.Angle * ba);
            var strips = new List<Region2d>();
            parts.Add(new FlatPart(-1, b.Id, strips, Mat4d.Identity, s0, along2, o));
            // One rectangle for each run of metal along the axis, row by row round the bend.
            for (int j = 0; j < angles.Count - 1; j++)
                for (int i = 0; i < places.Count - 1; i++)
                {
                    if (!metal[i, j]) continue;
                    int k = i;
                    while (k + 1 < places.Count - 1 && metal[k + 1, j]) k++;
                    Vec2d c0 = At(places[i], angles[j]), c1 = At(places[k + 1], angles[j]), c2 = At(places[k + 1], angles[j + 1]), c3 = At(places[i], angles[j + 1]);
                    var strip = new Loop2d(new LineSeg2d(c0, c1), new LineSeg2d(c1, c2), new LineSeg2d(c2, c3), new LineSeg2d(c3, c0));
                    if (!strip.IsCounterClockwise) strip = strip.Reversed();
                    pieces.Add(new Region2d(strip));
                    strips.Add(new Region2d(strip));
                    pieceArea += (places[k + 1] - places[i]) * (angles[j + 1] - angles[j]) / b.Angle * ba;
                    i = k;
                }
            // The bend line: the middle of the strip, where there is metal under it.
            int mid = Math.Max(0, angles.FindLastIndex(a => a <= b.Angle / 2 + tolA / 2));
            mid = Math.Min(mid, angles.Count - 2);
            var linePieces = new List<(Vec2d A, Vec2d B)>();
            for (int i = 0; i < places.Count - 1; i++)
            {
                if (!metal[i, mid]) continue;
                int k = i;
                while (k + 1 < places.Count - 1 && metal[k + 1, mid]) k++;
                linePieces.Add((At(places[i], b.Angle / 2), At(places[k + 1], b.Angle / 2)));
                i = k;
            }
            bendLines.Add(new FlatBendLine(s0 + o * (ba / 2), s1 + o * (ba / 2), b.Up, b.Angle, b.Radius, ba, b.FeatureName) { Pieces = linePieces });
        }
        if (slanted > 0) notes.Add($"{slanted} bend{(slanted == 1 ? " has" : "s have")} a cut that is not square through the sheet: shown at {(slanted == 1 ? "its" : "their")} full extent.");

        // ---- one outline: the plates and the strips side by side, the lines where they meet taken out ----
        var regionsOut = ExactRegionBoolean.Union(pieces, tol);
        double flatArea = ExactRegionBoolean.Area(regionsOut);
        if (Math.Abs(flatArea - pieceArea) > 1e-6 * Math.Max(1, pieceArea))
            throw new FeatureException(Cannot($"laid flat it would overlap itself (by {pieceArea - flatArea:0.###} mm²), so it cannot be cut from one sheet as it is."));
        var box = Box2d.Empty;
        foreach (var r in regionsOut) box.Add(r.Bounds());
        return new FlatPattern { BodyKey = bodyKey, Thickness = T, KFactor = rec.Rule.KFactor, Regions = regionsOut, Bends = bendLines, Bounds = box, RootFrame = root, Notes = notes, Parts = parts };
    }
}
