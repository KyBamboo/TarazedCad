// Hollowing a body that has walls too thin to hollow (stage 3, after Retarget).
//
// A shell is the body less a copy of itself with every face moved in by the wall's thickness. Moving faces in works
// while the body keeps its make-up, and it does not where a part of the body is no more than twice the thickness
// through: a tube with a 2 mm wall, shelled 2 mm, has its outer skin and its bore moved through each other. What
// should come of it is plain enough, and is what any CAD system's user expects: the thin part has no room for a
// hollow and stays solid, and the rest is hollowed as if the thin part were not in the way. A box on the end of a
// thin tube becomes a hollow box on the end of the same tube.
//
// That is done here, when the plain way has refused:
//
// 1. The thin faces are found. From points all over each face a probe is sent straight in, twice the thickness
//    long; a face any of whose probes comes out through the body's skin again is thin (somewhere, at least).
// 2. The inside copy is made with the other faces moved in and the thin ones left where they are. Its make-up is the
//    body's, so this is the ordinary moving of faces. It still has the thin parts in it, whole.
// 3. From the inside copy the layer under each thin face is cut away: everything within the thickness of that face,
//    measured straight in from it, which is what moving the face in would have removed had there been room. For
//    a flat face the layer is the face's outline pushed in; for the skin of a tube it is a ring. A thin wall goes
//    altogether, between the layers of its two sides.
// 4. What is left of the inside copy is looked at piece by piece: a piece any corner of whose mesh is nearer to the
//    body's skin than the thickness (a splinter left where two thin faces meet, or a place whose layer could not be
//    made) is not cut from the body. So whatever this does, no wall comes out thinner than was asked for; at
//    worst a place that could have been hollow stays solid.
// 5. The rest is cut from the body.
//
// Where step 2 cannot be done (the faces that are not thin cannot be moved in together while the thin ones stay: a
// block too narrow to hollow, run into a post that is not) no face is moved at all, and every face gets a layer.
//
// A layer is made for flat faces and for faces on round cylinders (a tube's skin, inside or out). A thin face of
// another kind is left without one, and step 4 then decides: if the layers that were made did not clear its wall away, the
// pieces there are kept solid, and if nothing is left to cut, the shell is refused as before.

using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace TarazedCad.Kernel.Brep;

internal static class ThinWalls
{
    private const string TooThick = "TarazedCad.Shell.TooThick";
    /// <summary>Whether a refusal says that the body has no part thick enough for a hollow at the wall asked for (a fact about the body, whoever is asked), not that this kernel cannot hollow it yet.</summary>
    public static bool NothingToHollow(KernelException refusal) => refusal.Data.Contains(TooThick);

    /// <summary>
    /// The shell of a body with thin parts: the body less its inside, the thin parts left solid. Throws a
    /// <see cref="KernelException"/> where the body has no thin faces (so that is not why the plain way refused), or
    /// where there is nothing left to hollow.
    /// </summary>
    /// <param name="from">
    /// The body the hollow is cut from, when that is not <paramref name="body"/> itself: the body as it was given,
    /// where <paramref name="body"/> is that body with the rounds narrower than the wall taken out of it (see
    /// BrepKernel.Shell: the hollow is the same for both, and the wall keeps its rounds).
    /// </param>
    public static BrepShape Shell(BrepKernel k, BrepShape body, IReadOnlyList<Face> open, double thickness, BrepShape? from = null)
    {
        var (hollow, everyFace) = Hollow(k, body, open, thickness, null);
        // 5. The body less its inside.
        var made = (BrepShape)k.Boolean(BooleanOp.Subtract, from ?? body, new[] { hollow });
        // (With every face layered the hollow is what many cuts side by side have left, and on a body with walls a
        // few hundredths thick, a shell already, it has come out as a body the kernel's own check passes and the
        // display mesh shows open along 46 edges. A result that does not draw closed is not given.)
        // (And without: an igloo whose entrance is too narrow to hollow, the layers under the entrance's rounded
        // faces cut from the post's inside, came out 13,313 mm³ too solid and open along 73 edges of its mesh.)
        if (!DrawsClosed(k.MeshToJudge(made, TessellationOptions.Default)))
            throw new KernelException($"The Tarazed kernel cannot make this shell yet: {(everyFace ? "with every face given a layer" : "with its thin walls left solid")}, the body did not come out closed.");
        return made;
    }

    /// <summary>
    /// Steps 1 to 4: what is to be cut from the body, and whether it was made by giving every face a layer.
    /// </summary>
    /// <param name="outBy">How far a face to be opened is moved outward, where that is not the thickness (see BrepKernel.Inside).</param>
    public static (BrepShape Hollow, bool EveryFace) Hollow(BrepKernel k, BrepShape body, IReadOnlyList<Face> open, double thickness, Func<Face, double>? outBy)
    {
        var faces = body.Faces.ToList();
        var opened = new HashSet<Face>(open, ReferenceEqualityComparer.Instance);
        var mesh = k.MeshToJudge(body, TessellationOptions.Default);
        double size = 1 + mesh.Bounds().Diagonal;

        // The body's skin as it is drawn, and the same without the faces to be opened (which the inside is to pass through).
        var skin = new ProximitySet(); var kept = new ProximitySet();
        var samples = new List<(Vec3d At, Vec3d Out)>[faces.Count];
        for (int f = 0; f < faces.Count; f++) samples[f] = new();
        for (int t = 0; t < mesh.TriangleCount; t++)
        {
            int f = mesh.TriangleFace[t];
            var (a, b, c) = mesh.Triangle(t);
            skin.AddTriangle(a, b, c, f);
            if (f < 0 || f >= faces.Count) continue;
            if (!opened.Contains(faces[f])) kept.AddTriangle(a, b, c, f);
            var across = Vec3d.Cross(b - a, c - a);
            if (across.Length > 1e-12 * size * size) samples[f].Add(((a + b + c) / 3, across.Normalized()));
        }

        // 1. Thin faces. The probe starts a hair under the face, so as not to meet the face it starts from, and is
        // a little longer than twice the thickness: a face called thin that is not quite is still done rightly, one
        // not called thin that is would stop the faces being moved.
        double reach = 2 * thickness * 1.02 + 1e-6 * size, hair = 1e-5 * size;
        var thin = new HashSet<Face>(ReferenceEqualityComparer.Instance);
        for (int f = 0; f < faces.Count; f++)
        {
            if (opened.Contains(faces[f])) continue;
            int step = Math.Max(1, samples[f].Count / 300);
            for (int i = 0; i < samples[f].Count; i += step)
            {
                var (at, outward) = samples[f][i];
                var probe = new ProximitySet();
                probe.AddSegment(at - outward * hair, at - outward * reach);
                if (ProximitySet.Closest(probe, skin) is { Distance: 0 }) { thin.Add(faces[f]); break; }
            }
        }
        if (thin.Count == 0) throw new KernelException("The Tarazed kernel cannot make this shell yet: the body has no thin walls, and its faces cannot be moved in as they are.");

        // 2. The inside, with the thin faces left where they are.
        BrepShape inside;
        bool everyFace = false;
        try
        {
            var moved = new Dictionary<Face, Surface>(ReferenceEqualityComparer.Instance);
            foreach (var f in faces)
                if (!thin.Contains(f)) moved[f] = Retarget.Grown(f, (opened.Contains(f) ? outBy?.Invoke(f) ?? thickness : -thickness) * (f.Sense ? 1 : -1));
            inside = moved.Count == 0 ? body : Retarget.Run(k, body, moved);
        }
        catch (KernelException)
        {
            // The other faces cannot be moved in together either: a block too narrow to hollow, run into a post that
            // is not. The post's side moved in would leave the block's sides, which stay, with nothing to end on.
            // Then no face is moved, and every face that stays is given its layer as the thin ones are. A layer is
            // what lies within the thickness straight in from its face and no more, so the wall cannot come out
            // too thin this way; what it can do is leave solid a place that had room (under where the block is
            // joined on, the post's wall is as if the block were not there; between the layers of two flat faces
            // that meet in an inside corner a ridge is left that reaches the skin, and step 4 then keeps that
            // piece solid).
            inside = body;
            everyFace = true;
            foreach (var f in faces)
                if (!opened.Contains(f)) thin.Add(f);
        }

        // 3. The layer under each thin face, cut from the inside.
        var insideFaces = inside.Faces.ToList();
        Shape left = inside;
        for (int f = 0; f < faces.Count; f++)
        {
            if (!thin.Contains(faces[f])) continue;
            if (Layer(k, inside, f, insideFaces[f], thickness) is not { } layer) continue;
            // (A cut that leaves nothing is an error to the Boolean; here it is an answer: the body is thin all over.)
            try { left = k.Boolean(BooleanOp.Subtract, left, new[] { layer }); }
            catch (KernelException e) when (e.Message.Contains("got nothing out of")) { left = new BrepShape(k, Array.Empty<Solid>()); }
            if (((BrepShape)left).Solids.Count == 0) break;
        }

        // 4. Only pieces that keep the thickness from the body's skin everywhere are cut out.
        double fineness = TessellationOptions.Default.LinearDeflection;
        double atLeast = thickness - 4 * fineness - 1e-6 * size;
        var hollow = new List<Solid>();
        foreach (var piece in ((BrepShape)left).Solids)
        {
            var drawn = k.MeshToJudge(new BrepShape(k, new[] { piece }), TessellationOptions.Default);
            bool clear = drawn.Positions.Count > 0;
            foreach (var p in drawn.Positions)
                if (kept.Count > 0 && kept.Closest(p)!.Value.Distance < atLeast) { clear = false; break; }
            if (clear) hollow.Add(piece);
        }
        if (hollow.Count == 0)
        {
            // Nothing to cut out. That the body is too thin all over is said only when it is so: if a point can be
            // found that is in the body and further than the thickness from every face that stays, there is room
            // for a hollow, and it is this way of making it that came up empty (a post 101 across with a domed top
            // and a block run into it, wall 27: with every face given its layer no piece was left that keeps the
            // wall everywhere). The point is looked for straight in from the middle of the skin's triangles, a
            // little more than a wall deep (and a tenth and three tenths more), with nothing of the skin between
            // it and its triangle.
            for (int f = 0; f < faces.Count; f++)
            {
                if (opened.Contains(faces[f]) || kept.Count == 0) continue;
                int step = Math.Max(1, samples[f].Count / 300);
                for (int i = 0; i < samples[f].Count; i += step)
                {
                    var (at, outward) = samples[f][i];
                    foreach (double times in new[] { 1.01, 1.1, 1.3 })
                    {
                        var deep = at - outward * (times * thickness);
                        if (kept.Closest(deep)!.Value.Distance < 1.005 * thickness + 4 * fineness) continue;
                        var probe = new ProximitySet();
                        probe.AddSegment(at - outward * hair, deep);
                        if (ProximitySet.Closest(probe, skin) is { Distance: 0 }) continue;
                        throw new KernelException("The Tarazed kernel cannot make this shell yet: the body has room for a hollow at this thickness, but the hollow's faces could not be made.");
                    }
                }
            }
            var solid = new KernelException("Shell: no part of this body is more than twice the thickness through, so there is nothing to hollow.");
            solid.Data[TooThick] = true;
            throw solid;
        }

        return (new BrepShape(k, hollow), everyFace);
    }

    /// <summary>
    /// Whether a body's display mesh is closed: every side of every triangle is matched by just one side of another
    /// triangle, running the other way (corners within 1e-7 of each other counted as one).
    /// </summary>
    internal static bool DrawsClosed(ShapeMesh mesh)
    {
        var ids = new Dictionary<(long, long, long), int>();
        int Id(Vec3d p)
        {
            var key = ((long)Math.Round(p.X * 1e7), (long)Math.Round(p.Y * 1e7), (long)Math.Round(p.Z * 1e7));
            return ids.TryGetValue(key, out int i) ? i : ids[key] = ids.Count;
        }
        var sides = new Dictionary<(int, int), int>();
        for (int t = 0; t < mesh.TriangleCount; t++)
        {
            var (p, q, r) = mesh.Triangle(t);
            int a = Id(p), b = Id(q), c = Id(r);
            if (a == b || b == c || a == c) continue;
            foreach (var side in new[] { (a, b), (b, c), (c, a) }) sides[side] = sides.GetValueOrDefault(side) + 1;
        }
        return sides.Count > 0 && sides.All(x => x.Value == 1 && sides.GetValueOrDefault((x.Key.Item2, x.Key.Item1)) == 1);
    }

    /// <summary>
    /// The layer under a thin face of the inside copy: all that lies within the thickness of it, straight in. It
    /// reaches a little way out of the face too, which is outside the body and costs nothing, so that the cut does
    /// not have to end exactly on the face. Null for a face no layer is made for.
    /// </summary>
    private static Shape? Layer(BrepKernel k, BrepShape inside, int index, Face face, double thickness)
    {
        double over = 0.25 * thickness;
        try
        {
            if (face.Surface is PlaneSurface)
                // The outline pushed in (the profile's frame looks out of the body).
                return k.Extrude(k.FaceProfile(inside, index), -thickness, over);
            if (face.Surface is CylinderSurface c && c.TryRound(out var axis, out double radius))
            {
                // A ring, or a length of one: a rectangle in a plane through the axis, from the skin in by the
                // thickness (and out a little), turned about the axis. It spans what the face spans round the
                // cylinder and along it. Where the face has a piece missing within that span (the window where a
                // box is joined on to a tube's side), the layer goes under the missing piece too, and what is in
                // the way there is left solid: the tube stays a whole tube inside the box.
                var outline = face.Loops.SelectMany(PlaneSplit.Polygon).ToList();
                double uLo = outline.Min(x => x.A.X), uHi = outline.Max(x => x.A.X), vLo = outline.Min(x => x.A.Y), vHi = outline.Max(x => x.A.Y);
                bool whole = uHi - uLo > 2 * Math.PI - 1e-9;
                double length = c.C.Length, low = vLo * length, high = vHi * length;
                // Which side the body is on: the face's outward normal against the direction away from the axis.
                c.Eval(0.5 * (uLo + uHi), 0.5 * (vLo + vHi), out var p, out var su, out var sv);
                var outward = Vec3d.Cross(su, sv) * (face.Sense ? 1 : -1);
                bool outer = Vec3d.Dot(outward, p - c.O - axis * Vec3d.Dot(p - c.O, axis)) > 0;
                // (Out of the face a little only where the face fills its span: under a missing piece, "out of the
                // face" is inside the body, and the layer must end where the face would have been.)
                double filled = Math.Abs(outline.Sum(x => x.A.X * x.B.Y - x.B.X * x.A.Y)) / 2;
                if (filled < 0.999 * (uHi - uLo) * (vHi - vLo)) over = 0;
                double from = outer ? radius - thickness : radius - over, to = outer ? radius + over : radius + thickness;
                var across = (c.A * Math.Cos(uLo) + c.B * Math.Sin(uLo)).Normalized();
                if (whole && from <= 1e-9 * radius)
                    // (In to the axis and beyond, all the way round: a solid rod.)
                    return k.Cylinder(new Frame3d(c.O + axis * low, across, Vec3d.Cross(axis, across)), to, high - low);
                from = Math.Max(from, 1e-9 * radius);
                var frame = new Frame3d(c.O, across, axis);
                var ring = new Loop2d(new Curve2d[]
                {
                    new LineSeg2d(new Vec2d(from, low), new Vec2d(to, low)), new LineSeg2d(new Vec2d(to, low), new Vec2d(to, high)),
                    new LineSeg2d(new Vec2d(to, high), new Vec2d(from, high)), new LineSeg2d(new Vec2d(from, high), new Vec2d(from, low)),
                });
                // (u grows from A towards B, which is a turn about A x B: the axis as it is, or backwards.)
                var about = new Axis3d(c.O, Vec3d.Cross(c.A, c.B));
                return k.Revolve(new PlanarProfile(frame, new Region2d(ring).Normalized()), about, whole ? 2 * Math.PI : uHi - uLo);
            }
        }
        catch (KernelException) { }
        return null;
    }
}
