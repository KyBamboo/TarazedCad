using TarazedCad.Core.Data;
using TarazedCad.Core.Eval;
using TarazedCad.Core.Features;
using TarazedCad.Core.Rna;
using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Mathematics;

namespace TarazedCad.Core.Sheet;

/// <summary>
/// What a feature asks of <see cref="SheetWalls.Build"/>: a bend and a flat wall folded from straight edges of a
/// plate. Edge Flange asks for any angle from 1 to 179 degrees; Hem asks for 180 (the wall then lies back over the
/// plate).
/// </summary>
internal sealed class WallAsk
{
    /// <summary>How far the wall is turned out of the plate's plane, in radians (up to and including a half turn).</summary>
    public required double Angle;
    /// <summary>The inside radius of the bend, from the body's rule.</summary>
    public required Func<SheetRuleValues, double> Radius;
    /// <summary>The length of the flat wall past the bend, from the rule and the radius (it refuses a height too small).</summary>
    public required Func<SheetRuleValues, double, double> Wall;
    /// <summary>How far the bend's beginning is set back from the old edge into the plate.</summary>
    public required Func<SheetRuleValues, double, double> Setback;
    public bool Flip;
    public SheetFlangeWidth WidthMode = SheetFlangeWidth.FullEdge;
    public Func<double> Width = () => 0, StartOffset = () => 0, EndOffset = () => 0;
    public double Gap;
    /// <summary>What the thing is called in messages: "flange" or "hem".</summary>
    public string Noun = "flange";
}

/// <summary>
/// Folds walls up from straight edges of a sheet body's plates: the code Edge Flange and Hem share. For each picked
/// edge the plate is cut back by what the bend takes (with relief beside a wall narrower than its edge and gaps at
/// corners), then the bend's arc and the wall, one cross-section swept along the edge, are joined on, and the
/// record gains the bend and the wall as a new plate.
/// </summary>
internal static class SheetWalls
{
    /// <summary>One picked edge, worked out: where its flange goes.</summary>
    private sealed class Place
    {
        public required SheetPlate Plate;
        /// <summary>Out of the plate, across the edge; out of the face the wall turns to; and along the edge (Out × Side).</summary>
        public Vec3d Out, Side, Axis;
        /// <summary>A point of the edge's line on the face the wall turns to, and the edge's two ends measured from
        /// it along <see cref="Axis"/>.</summary>
        public Vec3d Origin;
        public double T0, T1;
        /// <summary>Where the flange runs along the edge, after the width setting and the corner pull-in.</summary>
        public double A0, A1;
        public bool Pulled0, Pulled1;
        public bool Up;
        public Vec2d End0, End1;   // the edge's two ends in the plate's own two directions (to find shared corners)
    }

    public static void Build(EvalContext ctx, Feature self, IReadOnlyList<BodyTopoRef> edges, WallAsk ask)
    {
        double angle = ask.Angle, gap = ask.Gap;
        foreach (var group in edges.GroupBy(e => e.BodyKey))
        {
            var body = ctx.Body(group.Key);
            if (body.Shape == null) throw new FeatureException($"{ctx.BodyName(body)} is a reference body and cannot be modified.");
            if (!ctx.State.Sheets.TryGetValue(body.Key, out var rec))
                throw new FeatureException($"{ctx.BodyName(body)} is not a sheet metal body. (A sheet metal body starts with Flange. A body that was mirrored or scaled afterwards is no longer one.)");
            var rule = rec.Rule;
            double t = rule.Thickness;
            double r = ask.Radius(rule);
            if (!(r > 0)) throw new FeatureException("The bend radius must be more than 0.");
            // The flat wall past the bend, and how far the bend's beginning is set back from the old edge into the plate.
            double wall = ask.Wall(rule, r);
            double setback = ask.Setback(rule, r);
            // How far the flange reaches out past the bend's beginning (for corners that turn inward).
            double reach = Math.Max(Math.Max(angle >= Math.PI / 2 ? r + t : (r + t) * Math.Sin(angle), (r + t) * Math.Sin(angle) + wall * Math.Cos(angle)), r * Math.Sin(angle) + wall * Math.Cos(angle));

            var mesh = ctx.MeshOf(body);
            double tol = 1e-6 * Math.Max(1, mesh.Bounds().Diagonal);
            var places = new List<Place>();
            foreach (var e in group) places.Add(Resolve(ctx, body, mesh, rec, e.Topo, tol, ask.Flip, ask.Noun));

            // ---- how much of its edge each flange takes ----
            foreach (var p in places)
            {
                double len = p.T1 - p.T0;
                switch (ask.WidthMode)
                {
                    case SheetFlangeWidth.Centered:
                        {
                            double w = ask.Width();
                            if (!(w > 0) || w > len + tol) throw new FeatureException($"A width of {w:0.###} mm does not fit the edge ({len:0.###} mm long).");
                            p.A0 = p.T0 + (len - w) / 2; p.A1 = p.A0 + w;
                            break;
                        }
                    case SheetFlangeWidth.Offsets:
                        {
                            double o0 = ask.StartOffset(), o1 = ask.EndOffset();
                            if (o0 < 0 || o1 < 0 || o0 + o1 > len - tol) throw new FeatureException($"The offsets ({o0:0.###} and {o1:0.###} mm) leave nothing of the edge ({len:0.###} mm long).");
                            p.A0 = p.T0 + o0; p.A1 = p.T1 - o1;
                            break;
                        }
                    default: p.A0 = p.T0; p.A1 = p.T1; break;
                }
            }
            // ---- corners: where two flanged edges of one plate meet, each stops short of the other ----
            foreach (var p in places)
                foreach (var q in places)
                {
                    if (ReferenceEquals(p, q) || p.Plate.Id != q.Plate.Id) continue;
                    foreach (bool atStart in new[] { true, false })
                    {
                        var corner = atStart ? p.End0 : p.End1;
                        if (Vec2d.Distance(corner, q.End0) > tol && Vec2d.Distance(corner, q.End1) > tol) continue;
                        // Along this edge, away from the corner; and whether the other edge's outward side lies that way
                        // (the corner turns inward) or the other way (an outward corner, as on a rectangle).
                        var along = p.Axis * (atStart ? 1 : -1);
                        double inward = Vec3d.Dot(q.Out, along);
                        double sine = Vec3d.Cross(p.Axis, q.Axis).Length;
                        if (sine < 1e-6) sine = 1;   // two stretches of one straight edge: only the gap
                        double pull = (inward > 1e-9 ? Math.Max(0, reach - setback) : inward < -1e-9 ? setback : 0) / sine + gap;
                        if (atStart) { p.A0 = Math.Max(p.A0, p.T0 + pull); p.Pulled0 = true; } else { p.A1 = Math.Min(p.A1, p.T1 - pull); p.Pulled1 = true; }
                    }
                }
            // An end that sits on the end of a bend made earlier (the corner an earlier flange left) stops a gap short too.
            foreach (var p in places)
                foreach (var b in rec.Bends.Where(b => b.PlateA == p.Plate.Id))
                {
                    var s0 = p.Plate.Frame.ToLocal(b.Center); var s1 = p.Plate.Frame.ToLocal(b.Center + b.Axis * b.Length);
                    if (!p.Pulled0 && (Vec2d.Distance(p.End0, s0) < tol || Vec2d.Distance(p.End0, s1) < tol)) { p.A0 = Math.Max(p.A0, p.T0 + gap); p.Pulled0 = true; }
                    if (!p.Pulled1 && (Vec2d.Distance(p.End1, s0) < tol || Vec2d.Distance(p.End1, s1) < tol)) { p.A1 = Math.Min(p.A1, p.T1 - gap); p.Pulled1 = true; }
                }
            foreach (var p in places)
                if (p.A1 - p.A0 < Math.Max(tol, 1e-3)) throw new FeatureException($"Nothing is left of a {ask.Noun} between its corners: the edge is too short for the corner gap and the neighbouring flanges.");

            // ---- build: cut the plate back, then join each flange on ----
            var shape = body.Shape!;
            var plateList = rec.Plates.ToList();
            var bendList = rec.Bends.ToList();
            foreach (var p in places)
            {
                var k = ctx.Kernel;
                Vec3d At(double u, double v, double s) => p.Origin + p.Out * u + p.Side * v + p.Axis * s;
                if (setback > 1e-12)
                {
                    // The band of plate the bend takes the place of; and beside a flange narrower than its edge, the
                    // relief: a notch (or a slit) that frees the bend from the plate left standing next to it.
                    double margin = Math.Min(t, 1.0) * 0.25;
                    var cuts = new List<Shape>();
                    double most = 0;
                    void Cut(double s0, double s1, double depth)
                    {
                        if (s1 - s0 < 1e-9 || depth < 1e-12) return;
                        most += (s1 - s0) * depth * t;
                        cuts.Add(k.Box(new Frame3d(At(-depth, -t - margin, s0), p.Out, p.Side), depth + margin, t + 2 * margin, s1 - s0));
                    }
                    Cut(p.A0, p.A1, setback);
                    foreach (bool atStart in new[] { true, false })
                    {
                        double edgeEnd = atStart ? p.T0 : p.T1, flangeEnd = atStart ? p.A0 : p.A1;
                        double left = Math.Abs(flangeEnd - edgeEnd);
                        if (left < 1e-9) continue;
                        bool pulled = atStart ? p.Pulled0 : p.Pulled1;
                        // At a corner the whole stretch up to the corner goes (as deep as the bend); elsewhere the relief.
                        double width = pulled ? left : Math.Min(left, rule.Relief == BendReliefKind.Tear ? rule.TearWidth : rule.ReliefWidth);
                        double depth = pulled || rule.Relief == BendReliefKind.Tear ? setback : Math.Max(setback, rule.ReliefDepth);
                        if (atStart) Cut(flangeEnd - width, flangeEnd, depth); else Cut(flangeEnd, flangeEnd + width, depth);
                    }
                    double whole = k.MassProperties(shape).Volume;
                    shape = k.Boolean(BooleanOp.Subtract, shape, cuts);
                    // The cut takes plate only (the boxes reach past the plate's faces into air): it cannot take more
                    // metal than the boxes hold of the plate's thickness. More than that is a cut gone wrong, and a
                    // body made from it would look sound and not be the part.
                    double taken = whole - k.MassProperties(shape).Volume;
                    double cutSlack = (k.Capabilities.HasFlag(KernelCaps.ExactBrep) ? 1e-6 : 2e-3) * Math.Max(1, whole);
                    if (taken > most + cutSlack || taken < -cutSlack)
                        throw new FeatureException($"Cutting the plate back for the bend went wrong: {taken:0.###} mm³ came off where at most {most:0.###} mm³ could. (The {k.Name} could not make this cut; the body is left as it was.)");
                }
                // The flange: the bend's arc and the wall as one outline in the plane square to the edge (u outward, v to
                // the side the wall turns), swept along the edge. The bend's centre is at (0, r); its inside arc runs from
                // straight below the centre round by the angle.
                var c = new Vec2d(0, r);
                Vec2d Arc(double radius) => c + new Vec2d(Math.Sin(angle), -Math.Cos(angle)) * radius;
                var dir = new Vec2d(Math.Cos(angle), Math.Sin(angle));
                Vec2d o1 = Arc(r + t), i1 = Arc(r);
                var outline = new List<Curve2d> { new ArcSeg2d(c, r + t, -Math.PI / 2, angle) };
                outline.Add(new LineSeg2d(o1, o1 + dir * wall));
                outline.Add(new LineSeg2d(o1 + dir * wall, i1 + dir * wall));
                outline.Add(new LineSeg2d(i1 + dir * wall, i1));
                outline.Add(new ArcSeg2d(c, r, -Math.PI / 2 + angle, -angle));
                outline.Add(new LineSeg2d(new Vec2d(0, 0), new Vec2d(0, -t)));
                var start = At(-setback, 0, p.A0);
                var tool = k.Extrude(new PlanarProfile(new Frame3d(start, p.Out, p.Side), new Region2d(new Loop2d(outline))), 0, p.A1 - p.A0);
                double before = k.MassProperties(shape).Volume, added = k.MassProperties(tool).Volume;
                shape = k.Boolean(BooleanOp.Union, shape, new[] { tool });
                double after = k.MassProperties(shape).Volume;
                // Joined metal is the sum of the two: less means the flange ran into the part.
                double slack = ctx.Kernel.Capabilities.HasFlag(KernelCaps.ExactBrep) ? 1e-6 : 2e-3;
                if (before + added - after > slack * Math.Max(1, before + added))
                    throw new FeatureException($"The {ask.Noun} runs into the part ({before + added - after:0.###} mm³ of it would lie inside metal that is already there). Make it lower or narrower, or turn it to the other side.");
                if (k.Solids(shape).Count != 1) throw new FeatureException($"The {ask.Noun} did not join the plate into one body.");

                // ---- the record: the bend, and the wall as a new plate whose top carries on from this plate's top ----
                int plateId = plateList.Max(x => x.Id) + 1, bendId = bendList.Count == 0 ? 0 : bendList.Max(x => x.Id) + 1;
                var centre = start + p.Side * r;
                bendList.Add(new SheetBend(bendId, p.Plate.Id, plateId, centre, p.Axis, p.Out, p.Side, r, angle, p.A1 - p.A0, p.Up, self.Id, self.Name));
                // In the section's two directions: the wall runs along (cos, sin); its inside face looks back at the bend's
                // centre. A bend toward the top makes the wall's INSIDE face its top; a bend toward the bottom, its outside.
                Vec3d wallDir = p.Out * Math.Cos(angle) + p.Side * Math.Sin(angle), inFace = p.Out * -Math.Sin(angle) + p.Side * Math.Cos(angle);
                Vec3d topNormal = p.Up ? inFace : inFace * -1;
                var origin = centre + (p.Out * Math.Sin(angle) - p.Side * Math.Cos(angle)) * (p.Up ? r : r + t);
                var y = Vec3d.Cross(topNormal, wallDir);
                double along = Vec3d.Dot(y, p.Axis) * (p.A1 - p.A0);   // the wall's extent along its second direction: plus or minus the flange's length
                var region = new Region2d(Loop2d.Rectangle(new Vec2d(0, Math.Min(0, along)), new Vec2d(wall, Math.Max(0, along))));
                plateList.Add(new SheetPlate(plateId, new Frame3d(origin, wallDir, y), region, self.Id, self.Name));
            }
            ctx.ReplaceBody(body, shape);
            ctx.State.Sheets[body.Key] = new SheetRecord(rule, plateList, bendList);
        }
    }

    /// <summary>Finds the plate a picked edge belongs to and lays out the directions of its flange.</summary>
    private static Place Resolve(EvalContext ctx, EvalBody body, ShapeMesh mesh, SheetRecord rec, TopoRef topo, double tol, bool flip, string noun)
    {
        var (_, _, index) = ctx.ResolveTopo(body.Key, topo);
        var edge = mesh.Edges[index];
        if (edge.Kind != CurveKind.Line || edge.Points.Count < 2) throw new FeatureException(noun == "hem" ? "A hem needs a straight edge." : "An edge flange needs a straight edge. (Flanges on curved edges are not done yet.)");
        Vec3d e0 = edge.Points[0], e1 = edge.Points[^1];
        if (edge.FaceA < 0 || edge.FaceB < 0) throw new FeatureException("That edge has only one face.");
        double t = rec.Thickness;
        foreach (var (big, side) in new[] { (edge.FaceA, edge.FaceB), (edge.FaceB, edge.FaceA) })
        {
            var fb = mesh.Faces[big];
            if (fb.Kind != SurfaceKind.Plane) continue;
            var n = fb.Direction.Normalized();
            foreach (var plate in rec.Plates)
            {
                var z = plate.Frame.ZDir;
                double facing = Vec3d.Dot(n, z);
                if (Math.Abs(facing) < 1 - 1e-7) continue;
                double level = facing > 0 ? 0 : -t;
                if (Math.Abs(Vec3d.Dot(e0 - plate.Frame.Origin, z) - level) > tol || Math.Abs(Vec3d.Dot(e1 - plate.Frame.Origin, z) - level) > tol) continue;
                if (!plate.Outline.Bounds().Contains(plate.Frame.ToLocal((e0 + e1) * 0.5), tol)) continue;
                // The other face of the edge is the plate's side there; it must stand square to the plate.
                var fs = mesh.Faces[side];
                if (fs.Kind == SurfaceKind.Cylinder) throw new FeatureException("That edge is where a bend begins, not a free edge of the plate.");
                if (fs.Kind != SurfaceKind.Plane || Math.Abs(Vec3d.Dot(fs.Direction.Normalized(), z)) > 1e-7)
                    throw new FeatureException("The plate's side is not square to its face along that edge (it is bevelled or rounded). Pick an edge with a square side.");
                var outward = fs.Direction.Normalized();
                bool up = (facing > 0) != flip;
                var sideDir = up ? z : z * -1;
                var axis = Vec3d.Cross(outward, sideDir).Normalized();
                // The edge's line on the face the wall turns to (the picked face, or the opposite one when flipped).
                var shift = z * ((up ? 0 : -t) - level);
                Vec3d a = e0 + shift, b = e1 + shift;
                double sa = Vec3d.Dot(a - a, axis), sb = Vec3d.Dot(b - a, axis);
                var p = new Place { Plate = plate, Out = outward, Side = sideDir, Axis = axis, Origin = a, T0 = Math.Min(sa, sb), T1 = Math.Max(sa, sb), Up = up };
                p.End0 = plate.Frame.ToLocal(a + axis * p.T0); p.End1 = plate.Frame.ToLocal(a + axis * p.T1);
                return p;
            }
        }
        throw new FeatureException("Pick an edge where a plate's big face meets its side (not an edge across the thickness, and not an edge of something joined on).");
    }
}
