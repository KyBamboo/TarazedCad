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
    /// <summary>Where the picked edges lie on their plates, as noted when they were picked (none for designs saved
    /// before v193): an edge with a note is found on its plate's side, the others by where they were.</summary>
    public IReadOnlyList<SheetEdgeSide>? Sides;
    /// <summary>How two of these walls meet at a corner. Open (the corner from before) unless an Edge Flange says otherwise.</summary>
    public SheetCornerType Corner = SheetCornerType.Open;
    /// <summary>Butt: swap which wall of each corner runs through (by default the wall on the longer edge does).</summary>
    public bool FlipOverlap;
    /// <summary>The corner relief: its kind and how far it reaches, from the rule unless the feature gives its own.</summary>
    public Func<SheetRuleValues, (CornerReliefKind Kind, double Reach)> Relief = rule => (rule.CornerRelief, rule.CornerReliefSize);
    /// <summary>Told what the corners came to (for the dialog's note): how many corners were closed to the gap, how many kept
    /// the corner from before, the bend radius, and the corner relief used.</summary>
    public Action<int, int, double, CornerReliefKind, double>? Corners;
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
        /// <summary>The order it was picked in (at a Butt corner between edges of one length, the one picked first runs through).</summary>
        public int Index;
        /// <summary>Whether the flange, before the corners, runs all the way to the start / the end of its edge.</summary>
        public bool Reaches0, Reaches1;
        /// <summary>The closed corner (Butt or Mitre) at its start and at its end, or null.</summary>
        public CornerEnd? Corner0, Corner1;
        /// <summary>Its wall's inside face (a point on it at the edge's start, and the normal pointing out of the metal
        /// toward the bend's centre), and its outside face (normal pointing outward).</summary>
        public Vec3d InPoint, InNormal, OutPoint, OutNormal;
        /// <summary>How far its wall reaches along the edge (after the corners cut it), from the edge's start.</summary>
        public double S0, S1;
    }

    /// <summary>
    /// One end of a flange whose wall meets another wall at a closed corner (Butt or Mitre): the other wall's two
    /// faces, how the two meet, the plane the wall is cut on there, and where the corner relief goes.
    /// </summary>
    private sealed class CornerEnd
    {
        /// <summary>The other flange of this feature, or null when the other wall was made by an earlier flange.</summary>
        public Place? Partner;
        public Vec3d OtherIn, OtherInNormal, OtherOut, OtherOutNormal;
        /// <summary>Butt: this wall runs to the corner (true) or stops the gap short of the other (false).</summary>
        public bool Running;
        public bool Mitre;
        /// <summary>The wall is cut away on the far side of this plane (a point on it, and the normal pointing to the side cut away).</summary>
        public Vec3d CutPoint, CutNormal;
        /// <summary>The corner point (where the two bends' starting lines cross) and the two directions from it into the
        /// plate along those lines, in the plate's own two directions. The relief is cut there, once per corner.</summary>
        public Vec2d C, EP, EQ;
        public bool Relief;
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
            foreach (var e in group)
            {
                var place = Resolve(ctx, body, mesh, rec, e.Topo, ask.Sides?.FirstOrDefault(x => x.Edge == e), tol, ask.Flip, ask.Noun);
                place.Index = places.Count;
                places.Add(place);
            }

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
                            double off0 = ask.StartOffset(), off1 = ask.EndOffset();
                            if (off0 < 0 || off1 < 0 || off0 + off1 > len - tol) throw new FeatureException($"The offsets ({off0:0.###} and {off1:0.###} mm) leave nothing of the edge ({len:0.###} mm long).");
                            p.A0 = p.T0 + off0; p.A1 = p.T1 - off1;
                            break;
                        }
                    default: p.A0 = p.T0; p.A1 = p.T1; break;
                }
                p.Reaches0 = p.A0 - p.T0 < tol; p.Reaches1 = p.T1 - p.A1 < tol;
            }

            // The flange's section, in the plane square to its edge (u outward, v to the side the wall turns): the bend's
            // centre is at (0, r); its inside arc runs from straight below the centre round by the angle; the wall
            // starts where the arcs end and runs on along (cos, sin).
            var c = new Vec2d(0, r);
            Vec2d Arc(double radius) => c + new Vec2d(Math.Sin(angle), -Math.Cos(angle)) * radius;
            var dir = new Vec2d(Math.Cos(angle), Math.Sin(angle));
            Vec2d o1 = Arc(r + t), i1 = Arc(r);
            // Each wall's two faces, in space: the other wall of a corner is cut against them.
            foreach (var p in places)
            {
                Vec3d AtStart(Vec2d q) => p.Origin + p.Out * (q.X - setback) + p.Side * q.Y;
                var inFace = p.Out * -Math.Sin(angle) + p.Side * Math.Cos(angle);
                p.InPoint = AtStart(i1); p.InNormal = inFace;
                p.OutPoint = AtStart(o1); p.OutNormal = inFace * -1;
            }

            // ---- corners ----
            // Closed (Butt, Mitre): where two of these flanges meet at an outward corner of the plate (the corner of a
            // rectangle, at any angle) and both run to it, each bend stops where the other bend begins, less the
            // corner relief (so that the bends never touch), and the walls are carried on past their bends to stand
            // exactly the corner gap apart. Open (the corner from before, and every corner a closed one does not
            // cover: an inward corner of the plate, a flange that stops short of the corner): each flange stops short
            // of the other and its wall ends with its bend.
            bool closing = ask.Corner != SheetCornerType.Open;
            var (reliefKind, reliefReach) = ask.Relief(rule);
            if (closing && !(reliefReach > 0)) throw new FeatureException("The corner relief size must be more than 0.");
            // How far a bend stops short of where the other bend begins at a closed corner.
            double bendPull = reliefKind == CornerReliefKind.Tear ? rule.TearWidth : reliefReach;
            int closed = 0, kept = 0;
            foreach (var p in places)
                foreach (var q in places)
                {
                    if (ReferenceEquals(p, q) || p.Plate.Id != q.Plate.Id) continue;
                    foreach (bool atStart in new[] { true, false })
                    {
                        var corner = atStart ? p.End0 : p.End1;
                        bool qAtStart;
                        if (Vec2d.Distance(corner, q.End0) <= tol) qAtStart = true;
                        else if (Vec2d.Distance(corner, q.End1) <= tol) qAtStart = false;
                        else continue;
                        // Along this edge, away from the corner; and whether the other edge's outward side lies that way
                        // (the corner turns inward) or the other way (an outward corner, as on a rectangle).
                        var along = p.Axis * (atStart ? 1 : -1);
                        double inward = Vec3d.Dot(q.Out, along);
                        double sine = Vec3d.Cross(p.Axis, q.Axis).Length;
                        bool straight = sine < 1e-6;
                        if (straight) sine = 1;   // two stretches of one straight edge: only the gap
                        bool closes = closing && !straight && inward < -1e-9 && (atStart ? p.Reaches0 : p.Reaches1) && (qAtStart ? q.Reaches0 : q.Reaches1);
                        double pull;
                        if (closes)
                        {
                            pull = setback / sine + bendPull;
                            double lp = p.T1 - p.T0, lq = q.T1 - q.T0;
                            bool first = lp > lq + tol || (Math.Abs(lp - lq) <= tol && p.Index < q.Index);
                            var ce = new CornerEnd
                            {
                                Partner = q, OtherIn = q.InPoint, OtherInNormal = q.InNormal, OtherOut = q.OutPoint, OtherOutNormal = q.OutNormal,
                                Mitre = ask.Corner == SheetCornerType.Mitre, Running = first != ask.FlipOverlap, Relief = p.Index < q.Index,
                            };
                            // The corner point: where the two bends' starting lines cross on the plate.
                            var pp = p.Plate.Frame;
                            Vec2d P0 = pp.ToLocal(p.Origin - p.Out * setback), Q0 = pp.ToLocal(q.Origin - q.Out * setback);
                            Vec2d dp = pp.ToLocal(p.Origin - p.Out * setback + p.Axis) - P0, dq = pp.ToLocal(q.Origin - q.Out * setback + q.Axis) - Q0;
                            ce.C = Cross2(P0, dp, Q0, dq);
                            ce.EP = dp * (atStart ? 1 : -1); ce.EQ = dq * (qAtStart ? 1 : -1);
                            if (atStart) p.Corner0 = ce; else p.Corner1 = ce;
                            if (ce.Relief) closed++;
                        }
                        else
                        {
                            pull = (inward > 1e-9 ? Math.Max(0, reach - setback) : inward < -1e-9 ? setback : 0) / sine + gap;
                            if (closing && !straight && p.Index < q.Index) kept++;
                        }
                        if (atStart) { p.A0 = Math.Max(p.A0, p.T0 + pull); p.Pulled0 = true; } else { p.A1 = Math.Min(p.A1, p.T1 - pull); p.Pulled1 = true; }
                    }
                }
            // An end that sits on the end of a bend made earlier (the corner an earlier flange left): with the corner from
            // before it stops a gap short; closed, its bend stops the relief short of the earlier bend and its wall
            // stops the gap short of the earlier wall, which already runs to the corner (a Butt corner; a Mitre would
            // have to cut the earlier flange's wall).
            foreach (var p in places)
                foreach (var b in rec.Bends.Where(b => b.PlateA == p.Plate.Id))
                {
                    var s0 = p.Plate.Frame.ToLocal(b.Center); var s1 = p.Plate.Frame.ToLocal(b.Center + b.Axis * b.Length);
                    foreach (bool atStart in new[] { true, false })
                    {
                        if (atStart ? p.Pulled0 : p.Pulled1) continue;
                        var end = atStart ? p.End0 : p.End1;
                        if (Vec2d.Distance(end, s0) >= tol && Vec2d.Distance(end, s1) >= tol) continue;
                        var wallPlate = rec.Plates.FirstOrDefault(x => x.Id == b.PlateB);
                        bool closes = closing && wallPlate != null && (atStart ? p.Reaches0 : p.Reaches1) && Vec3d.Cross(p.Axis, b.Axis).Length > 1e-6;
                        double pull = gap;
                        if (closes)
                        {
                            pull = bendPull;
                            var z = wallPlate!.Frame.ZDir;
                            // A bend toward the plate's top makes the wall's inside face its top (see the record below).
                            var inN = b.Up ? z : z * -1;
                            var ce = new CornerEnd
                            {
                                OtherIn = wallPlate.Frame.Origin + z * (b.Up ? 0 : -t), OtherInNormal = inN,
                                OtherOut = wallPlate.Frame.Origin + z * (b.Up ? -t : 0), OtherOutNormal = inN * -1,
                                Running = false, Mitre = false, Relief = true,
                            };
                            var pp = p.Plate.Frame;
                            Vec2d P0 = pp.ToLocal(p.Origin - p.Out * setback), dp = pp.ToLocal(p.Origin - p.Out * setback + p.Axis) - P0;
                            Vec2d B0 = s0, db = (s1 - s0).Normalized();
                            ce.C = Cross2(P0, dp, B0, db);
                            ce.EP = dp * (atStart ? 1 : -1);
                            // Along the earlier bend's starting line, the way into the plate (away from this edge).
                            var outward2 = pp.ToLocal(p.Origin + p.Out) - pp.ToLocal(p.Origin);
                            ce.EQ = Vec2d.Dot(db, outward2) < 0 ? db : db * -1;
                            if (atStart) p.Corner0 = ce; else p.Corner1 = ce;
                            closed++;
                        }
                        if (atStart) { p.A0 = Math.Max(p.A0, p.T0 + pull); p.Pulled0 = true; } else { p.A1 = Math.Min(p.A1, p.T1 - pull); p.Pulled1 = true; }
                    }
                }

            // ---- closed corners: the plane each wall is cut on, and how far the wall reaches ----
            // The wall's four long edges (its section's corners carried along the edge) meet the plane at some place along
            // the edge; the wall reaches to the furthest of them, and its bend may not run on past the nearest (a wall
            // cut back further than its bend would leave the bend standing with nothing on it).
            Vec2d[] wallSection = { o1, o1 + dir * wall, i1 + dir * wall, i1 };
            double minSine = 1;
            foreach (var p in places)
            {
                p.S0 = p.A0; p.S1 = p.A1;
                foreach (bool atStart in new[] { true, false })
                {
                    var ce = atStart ? p.Corner0 : p.Corner1;
                    if (ce == null) continue;
                    // A point of this wall at its other end: it must be on the side that is kept.
                    var far = p.OutPoint + p.Axis * (atStart ? p.T1 : p.T0);
                    if (ce.Mitre)
                    {
                        var m = (p.OutNormal - ce.OtherOutNormal).Normalized();
                        var x0 = OnBoth(p.OutPoint, p.OutNormal, ce.OtherOut, ce.OtherOutNormal);
                        if (Vec3d.Dot(far - x0, m) < 0) m = m * -1;
                        ce.CutPoint = x0 + m * (gap / 2); ce.CutNormal = m * -1;
                    }
                    else if (ce.Running) { ce.CutPoint = ce.OtherOut; ce.CutNormal = ce.OtherOutNormal; }
                    else { ce.CutPoint = ce.OtherIn + ce.OtherInNormal * gap; ce.CutNormal = ce.OtherInNormal * -1; }
                    if (Vec3d.Dot(far - ce.CutPoint, ce.CutNormal) > -tol)
                        throw new FeatureException($"A {ask.Noun} cannot be closed to the corner gap at this corner (its wall would be cut away along its whole length). Choose Corner Type Open, or a smaller corner gap.");
                    double nearest = double.PositiveInfinity, furthest = double.NegativeInfinity;
                    foreach (var q in wallSection)
                    {
                        var line = p.Origin + p.Out * (q.X - setback) + p.Side * q.Y;
                        double dAx = Vec3d.Dot(p.Axis, ce.CutNormal);
                        if (Math.Abs(dAx) < 1e-9) throw new FeatureException($"A {ask.Noun}'s wall lies along the other wall at a corner and cannot be closed to it. Choose Corner Type Open.");
                        double sCut = Vec3d.Dot(ce.CutPoint - line, ce.CutNormal) / dAx;
                        nearest = Math.Min(nearest, atStart ? -sCut : sCut); furthest = Math.Max(furthest, atStart ? -sCut : sCut);
                    }
                    if (atStart) { p.S0 = -furthest; p.A0 = Math.Max(p.A0, -nearest); }
                    else { p.S1 = furthest; p.A1 = Math.Min(p.A1, nearest); }
                    if (ce.Partner is { } q2) minSine = Math.Min(minSine, Math.Max(0.05, Vec3d.Cross(p.Axis, q2.Axis).Length));
                }
            }
            foreach (var p in places)
                if (p.A1 - p.A0 < Math.Max(tol, 1e-3)) throw new FeatureException($"Nothing is left of a {ask.Noun} between its corners: the edge is too short for the corner gap, the corner relief and the neighbouring flanges.");
            ask.Corners?.Invoke(closed, kept, r, reliefKind, reliefReach);

            var shape = body.Shape!;
            var plateList = rec.Plates.ToList();
            var bendList = rec.Bends.ToList();
            var k = ctx.Kernel;

            // The band of plate a bend takes the place of; and beside a flange narrower than its edge, the relief: a
            // notch (or a slit) that frees the bend from the plate left standing next to it.
            void CutPlate(Place p)
            {
                if (!(setback > 1e-12)) return;
                Vec3d At(double u, double v, double s) => p.Origin + p.Out * u + p.Side * v + p.Axis * s;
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

            // The flange: the bend's arc and the wall as one outline in the plane square to the edge, swept along the edge
            // (the corner from before); or, at a closed corner, the bend swept along its own stretch and the wall
            // along its longer one, cut on the corner's plane.
            Shape Tool(Place p)
            {
                Vec3d At(double u, double v, double s) => p.Origin + p.Out * u + p.Side * v + p.Axis * s;
                if (p.Corner0 == null && p.Corner1 == null)
                {
                    var outline = new List<Curve2d> { new ArcSeg2d(c, r + t, -Math.PI / 2, angle) };
                    outline.Add(new LineSeg2d(o1, o1 + dir * wall));
                    outline.Add(new LineSeg2d(o1 + dir * wall, i1 + dir * wall));
                    outline.Add(new LineSeg2d(i1 + dir * wall, i1));
                    outline.Add(new ArcSeg2d(c, r, -Math.PI / 2 + angle, -angle));
                    outline.Add(new LineSeg2d(new Vec2d(0, 0), new Vec2d(0, -t)));
                    return k.Extrude(new PlanarProfile(new Frame3d(At(-setback, 0, p.A0), p.Out, p.Side), new Region2d(new Loop2d(outline))), 0, p.A1 - p.A0);
                }
                var bendOutline = new List<Curve2d>
                {
                    new ArcSeg2d(c, r + t, -Math.PI / 2, angle), new LineSeg2d(o1, i1),
                    new ArcSeg2d(c, r, -Math.PI / 2 + angle, -angle), new LineSeg2d(new Vec2d(0, 0), new Vec2d(0, -t)),
                };
                var bend = k.Extrude(new PlanarProfile(new Frame3d(At(-setback, 0, p.A0), p.Out, p.Side), new Region2d(new Loop2d(bendOutline))), 0, p.A1 - p.A0);
                // The wall, swept well past each closed corner and then cut on its plane.
                double past = 4 * (r + t + wall + gap + setback + reliefReach + 1) / minSine;
                double w0 = p.Corner0 != null ? p.T0 - past : p.A0, w1 = p.Corner1 != null ? p.T1 + past : p.A1;
                var wallLoop = new Loop2d(new LineSeg2d(o1, o1 + dir * wall), new LineSeg2d(o1 + dir * wall, i1 + dir * wall), new LineSeg2d(i1 + dir * wall, i1), new LineSeg2d(i1, o1));
                var slab = k.Extrude(new PlanarProfile(new Frame3d(At(-setback, 0, w0), p.Out, p.Side), new Region2d(wallLoop)), 0, w1 - w0);
                double size = 8 * (past + (w1 - w0) + wall + r + t);
                var away = new List<Shape>();
                foreach (var ce in new[] { p.Corner0, p.Corner1 })
                    if (ce != null) away.Add(HalfSpace(k, ce.CutPoint, ce.CutNormal, size));
                slab = k.Boolean(BooleanOp.Subtract, slab, away);
                if (k.Solids(slab).Count != 1) throw new FeatureException($"Cutting a {ask.Noun}'s wall at its corner went wrong (the {k.Name} did not leave one piece). Choose Corner Type Open.");
                var tool = k.Boolean(BooleanOp.Union, bend, new[] { slab });
                if (k.Solids(tool).Count != 1) throw new FeatureException($"A {ask.Noun}'s wall did not join its bend at a corner. Choose Corner Type Open.");
                return tool;
            }

            // The flange joined on, and the record: the bend, and the wall as a new plate whose top carries on from this
            // plate's top.
            void Join(Place p, Shape tool, bool atCorner)
            {
                double before = k.MassProperties(shape).Volume, added = k.MassProperties(tool).Volume;
                shape = k.Boolean(BooleanOp.Union, shape, new[] { tool });
                double after = k.MassProperties(shape).Volume;
                // Joined metal is the sum of the two: less means the flange ran into the part.
                double slack = ctx.Kernel.Capabilities.HasFlag(KernelCaps.ExactBrep) ? 1e-6 : 2e-3;
                if (before + added - after > slack * Math.Max(1, before + added))
                    throw new FeatureException($"The {ask.Noun} runs into the part ({before + added - after:0.###} mm³ of it would lie inside metal that is already there). Make it lower or narrower, or turn it to the other side." +
                        (atCorner ? " (At a closed corner its wall is carried on to the corner: Corner Type Open keeps it to its bend.)" : ""));
                if (k.Solids(shape).Count != 1) throw new FeatureException($"The {ask.Noun} did not join the plate into one body.");

                Vec3d At(double u, double v, double s) => p.Origin + p.Out * u + p.Side * v + p.Axis * s;
                int plateId = plateList.Max(x => x.Id) + 1, bendId = bendList.Count == 0 ? 0 : bendList.Max(x => x.Id) + 1;
                var start = At(-setback, 0, p.A0);
                var centre = start + p.Side * r;
                bendList.Add(new SheetBend(bendId, p.Plate.Id, plateId, centre, p.Axis, p.Out, p.Side, r, angle, p.A1 - p.A0, p.Up, self.Id, self.Name));
                // In the section's two directions: the wall runs along (cos, sin); its inside face looks back at the bend's
                // centre. A bend toward the top makes the wall's INSIDE face its top; a bend toward the bottom, its outside.
                Vec3d wallDir = p.Out * Math.Cos(angle) + p.Side * Math.Sin(angle), inFace = p.Out * -Math.Sin(angle) + p.Side * Math.Cos(angle);
                Vec3d topNormal = p.Up ? inFace : inFace * -1;
                var origin = centre + (p.Out * Math.Sin(angle) - p.Side * Math.Cos(angle)) * (p.Up ? r : r + t);
                var y = Vec3d.Cross(topNormal, wallDir);
                // The wall's extent along its second direction, from where its bend begins: plus or minus its length (at a
                // closed corner the wall runs on past its bend).
                double sign = Vec3d.Dot(y, p.Axis), from = sign * (p.S0 - p.A0), to = sign * (p.S1 - p.A0);
                var region = new Region2d(Loop2d.Rectangle(new Vec2d(0, Math.Min(from, to)), new Vec2d(wall, Math.Max(from, to))));
                plateList.Add(new SheetPlate(plateId, new Frame3d(origin, wallDir, y), region, self.Id, self.Name));
            }

            if (places.All(p => p.Corner0 == null && p.Corner1 == null))
            {
                // The corner from before: each plate cut back and its flange joined on, one edge after another.
                foreach (var p in places) { CutPlate(p); Join(p, Tool(p), false); }
            }
            else
            {
                // Closed corners: the walls reach past their bends, so every plate is cut back first (a cut must not
                // nick a wall already joined on), then the corner reliefs, then the flanges, which must not run into
                // one another.
                var tools = places.Select(Tool).ToList();
                double sum = tools.Sum(x => k.MassProperties(x).Volume);
                double together = tools.Count == 1 ? sum : k.MassProperties(k.Boolean(BooleanOp.Union, tools[0], tools.Skip(1).ToList())).Volume;
                double slack = (k.Capabilities.HasFlag(KernelCaps.ExactBrep) ? 1e-6 : 2e-3) * Math.Max(1, sum);
                if (sum - together > slack)
                    throw new FeatureException($"At a corner the {ask.Noun}s' walls would run into each other ({sum - together:0.###} mm³) at this angle with Corner Type {ask.Corner}. Choose Corner Type Open, or a larger corner gap.");
                foreach (var p in places) CutPlate(p);
                if (reliefKind != CornerReliefKind.Tear)
                    foreach (var p in places)
                        foreach (var ce in new[] { p.Corner0, p.Corner1 })
                            if (ce is { Relief: true }) CutRelief(p.Plate, ce);
                for (int i = 0; i < places.Count; i++) Join(places[i], tools[i], places[i].Corner0 != null || places[i].Corner1 != null);
            }

            // The corner relief: a bite through the plate at the corner point, on the plate's side of the two bends'
            // starting lines (the bends stop short of it, so it never cuts a bend).
            void CutRelief(SheetPlate plate, CornerEnd ce)
            {
                var fr = plate.Frame;
                double rho = reliefReach;
                Vec2d eP = ce.EP.Normalized(), eQ = ce.EQ.Normalized();
                Loop2d loop;
                if (reliefKind == CornerReliefKind.Round)
                {
                    double a0 = Math.Atan2(eP.Y, eP.X), sweep = Math.Atan2(eQ.Y, eQ.X) - a0;
                    while (sweep > Math.PI) sweep -= 2 * Math.PI;
                    while (sweep <= -Math.PI) sweep += 2 * Math.PI;
                    loop = new Loop2d(new LineSeg2d(ce.C, ce.C + eP * rho), new ArcSeg2d(ce.C, rho, a0, sweep), new LineSeg2d(ce.C + eQ * rho, ce.C));
                }
                else if (reliefKind == CornerReliefKind.TearDrop)
                {
                    // A tear-drop: from the corner point along each bend's starting line to where that bend stops
                    // (rho), then round the far side of the circle that touches both lines there. With the angle
                    // theta between the two lines, the circle's centre lies rho / cos(theta / 2) from the corner point
                    // on the line halfway between them, its radius rho × tan(theta / 2); the round end runs the long
                    // way round, pi + theta, away from the corner point. It stays on the plate's side of both lines,
                    // so it never cuts a bend.
                    double theta = Math.Acos(Math.Clamp(eP.X * eQ.X + eP.Y * eQ.Y, -1, 1));
                    var mid = (eP + eQ).Normalized();
                    var centre = ce.C + mid * (rho / Math.Cos(theta / 2));
                    double radius = rho * Math.Tan(theta / 2);
                    Vec2d tP = ce.C + eP * rho, tQ = ce.C + eQ * rho;
                    // From the touching point on the line eP, round the far side to the one on eQ: the direction of
                    // the sweep is the one whose middle points away from the corner point.
                    double aP = Math.Atan2(tP.Y - centre.Y, tP.X - centre.X), aQ = Math.Atan2(tQ.Y - centre.Y, tQ.X - centre.X);
                    double minor = aQ - aP;
                    while (minor > Math.PI) minor -= 2 * Math.PI;
                    while (minor <= -Math.PI) minor += 2 * Math.PI;
                    double major = minor > 0 ? minor - 2 * Math.PI : minor + 2 * Math.PI;
                    loop = new Loop2d(new LineSeg2d(ce.C, tP), new ArcSeg2d(centre, radius, aP, major), new LineSeg2d(tQ, ce.C));
                }
                else
                {
                    Vec2d a = ce.C, b = ce.C + eP * rho, d = ce.C + (eP + eQ) * rho, e = ce.C + eQ * rho;
                    loop = new Loop2d(new LineSeg2d(a, b), new LineSeg2d(b, d), new LineSeg2d(d, e), new LineSeg2d(e, a));
                }
                if (!loop.IsCounterClockwise) loop = loop.Reversed();
                var region = new Region2d(loop);
                double margin = Math.Min(Math.Min(t, 1.0) * 0.25, r * 0.25);
                var prism = k.Extrude(new PlanarProfile(new Frame3d(fr.Origin + fr.ZDir * (-t - margin), fr.XDir, fr.YDir), region), 0, t + 2 * margin);
                double whole = k.MassProperties(shape).Volume;
                shape = k.Boolean(BooleanOp.Subtract, shape, new[] { prism });
                double taken = whole - k.MassProperties(shape).Volume, most = ExactRegionBoolean.Area(new List<Region2d> { region }) * t;
                double cutSlack = (k.Capabilities.HasFlag(KernelCaps.ExactBrep) ? 1e-6 : 2e-3) * Math.Max(1, whole);
                if (taken > most + cutSlack || taken < -cutSlack)
                    throw new FeatureException($"Cutting the corner relief went wrong: {taken:0.###} mm³ came off where at most {most:0.###} mm³ could. (The body is left as it was.)");
            }

            ctx.ReplaceBody(body, shape);
            ctx.State.Sheets[body.Key] = new SheetRecord(rule, plateList, bendList);
        }
    }

    /// <summary>Where two lines of the plate cross: P + dp × λ and Q + dq × μ.</summary>
    private static Vec2d Cross2(Vec2d P, Vec2d dp, Vec2d Q, Vec2d dq)
    {
        double den = dp.X * dq.Y - dp.Y * dq.X;
        var w = Q - P;
        return P + dp * ((w.X * dq.Y - w.Y * dq.X) / den);
    }

    /// <summary>A point on both of two planes (each a point on it and its normal): on the line where they meet.</summary>
    private static Vec3d OnBoth(Vec3d p1, Vec3d n1, Vec3d p2, Vec3d n2)
    {
        double d1 = Vec3d.Dot(n1, p1), d2 = Vec3d.Dot(n2, p2), a = Vec3d.Dot(n1, n1), b = Vec3d.Dot(n1, n2), cc = Vec3d.Dot(n2, n2);
        double den = a * cc - b * b;
        return (n1 * (d1 * cc - d2 * b) + n2 * (d2 * a - d1 * b)) / den;
    }

    /// <summary>A box standing for everything on one side of a plane (a point on it; the normal points into the box).</summary>
    private static Shape HalfSpace(IGeometryKernel k, Vec3d point, Vec3d normal, double size)
    {
        var n = normal.Normalized();
        var u = Vec3d.Cross(n, Math.Abs(n.X) < 0.9 ? Vec3d.UnitX : Vec3d.UnitY).Normalized();
        var v = Vec3d.Cross(n, u);
        return k.Box(new Frame3d(point - u * (size / 2) - v * (size / 2), u, v), size, size, size);
    }

    /// <summary>
    /// Finds the plate a picked edge belongs to and lays out the directions of its flange. An edge noted on its plate's
    /// side when it was picked (<paramref name="note"/>) is found there; any other by where it was.
    /// </summary>
    private static Place Resolve(EvalContext ctx, EvalBody body, ShapeMesh mesh, SheetRecord rec, TopoRef topo, SheetEdgeSide? note, double tol, bool flip, string noun)
    {
        int index = note != null && OnSide(mesh, rec, note, tol, noun) is int found ? found : ctx.ResolveTopo(body.Key, topo).Index;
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

    /// <summary>
    /// The edge of the body along the side of a plate where a picked edge was noted (<see cref="SheetEdgeSide"/>), at
    /// the same place along it. Null when the note no longer fits the plates (the plate is gone, or the features
    /// before were changed so that its feature's plates or the plate's sides are not the ones it was noted on): the
    /// edge is then found as before, by where it was. Refused when the note fits but no edge is there any more.
    /// </summary>
    private static int? OnSide(ShapeMesh mesh, SheetRecord rec, SheetEdgeSide side, double tol, string noun)
    {
        var plate = rec.Plates.FirstOrDefault(p => p.Id == side.Plate);
        if (plate == null || plate.FeatureId != side.PlateFeature || rec.Plates.Count(p => p.FeatureId == side.PlateFeature) != side.PlatesOfFeature) return null;
        var sides = plate.Outline.Outer.Segments;
        if (sides.Count != side.Sides || sides[side.Side] is not LineSeg2d line) return null;
        // The side's line on the face the edge was on, and the point along it where the edge's middle was.
        var f = plate.Frame;
        var lift = f.ZDir * (side.Top ? 0 : -rec.Thickness);
        Vec3d a = f.PointAt(line.A) + lift, b = f.PointAt(line.B) + lift;
        double len = Vec3d.Distance(a, b);
        if (len <= tol) return null;
        var u = (b - a) / len;
        double at = side.Along * len;
        double Off(Vec3d x) { var d = x - a; return (d - u * Vec3d.Dot(d, u)).Length; }
        for (int i = 0; i < mesh.Edges.Count; i++)
        {
            var ed = mesh.Edges[i];
            if (ed.Kind != CurveKind.Line || ed.Points.Count < 2) continue;
            Vec3d e0 = ed.Points[0], e1 = ed.Points[^1];
            if (Off(e0) > tol || Off(e1) > tol) continue;
            double s0 = Vec3d.Dot(e0 - a, u), s1 = Vec3d.Dot(e1 - a, u);
            if (at >= Math.Min(s0, s1) - tol && at <= Math.Max(s0, s1) + tol) return i;
        }
        throw new FeatureException($"The edge this {noun} was put on is no longer there: the side of {plate.FeatureName}'s plate it was picked on has no edge at that place now. Re-select it.");
    }

    /// <summary>
    /// Where a picked edge lies on a plate of its body (<see cref="SheetEdgeSide"/>), from the point and direction it
    /// was picked by, on the state it was picked on: the plate whose top or bottom face holds it, along a straight side
    /// of the plate's outline. Null when it is not along a side of a plate (an edge of a hole or a cut, or one the
    /// plate's side was moved off by an earlier wall): such an edge is found by where it was, as before.
    /// </summary>
    public static SheetEdgeSide? SideOf(EvalState state, BodyTopoRef edge)
    {
        if (edge.Topo.Kind != TopoKind.Edge || edge.Topo.HintDir.IsZero() || !state.Sheets.TryGetValue(edge.BodyKey, out var rec)) return null;
        Vec3d m = edge.Topo.Hint, d = edge.Topo.HintDir.Normalized();
        foreach (var plate in rec.Plates)
        {
            var f = plate.Frame;
            var box = plate.Outline.Bounds();
            double tol = 1e-6 * Math.Max(1, (box.Max - box.Min).Length + (m - f.Origin).Length);
            var local = f.ToLocal3(m);
            bool top = Math.Abs(local.Z) <= tol;
            if (!top && Math.Abs(local.Z + rec.Thickness) > tol) continue;
            if (Math.Abs(Vec3d.Dot(d, f.ZDir)) > 1e-6) continue;
            var q = new Vec2d(local.X, local.Y);
            var dl = new Vec2d(Vec3d.Dot(d, f.XDir), Vec3d.Dot(d, f.YDir));
            var sides = plate.Outline.Outer.Segments;
            for (int i = 0; i < sides.Count; i++)
            {
                if (sides[i] is not LineSeg2d line) continue;
                var ab = line.B - line.A;
                double len = ab.Length;
                if (len <= tol) continue;
                var u = ab / len;
                if (Math.Abs(Vec2d.Cross(u, dl)) > 1e-6 || Math.Abs(Vec2d.Cross(u, q - line.A)) > tol) continue;
                double s = Vec2d.Dot(q - line.A, u);
                if (s < -tol || s > len + tol) continue;
                return new SheetEdgeSide(edge, plate.Id, plate.FeatureId, rec.Plates.Count(p => p.FeatureId == plate.FeatureId), i, sides.Count, top, s / len);
            }
        }
        return null;
    }

    /// <summary>
    /// Keeps a flange's or hem's notes of where its edges lie (<see cref="SheetEdgeSide"/>) up to date with its edges,
    /// for <see cref="Feature.OnInputs"/>: a note is made for each edge just picked (every edge of a new feature; the
    /// edges added since the last look at an existing one), from the state the feature starts from, and notes of edges
    /// no longer picked are let go. Nothing is noted for edges picked before (a design saved before v193, or one
    /// opened again): their point may lie where the plate no longer is, so they keep being found as before. Returns
    /// true when the notes changed.
    /// </summary>
    public static bool NoteSides(EvalState before, InputsEvent what, IReadOnlyList<BodyTopoRef> edges, ref List<SheetEdgeSide>? notes, ref List<BodyTopoRef>? seen)
    {
        var earlier = seen;
        var picked = what switch
        {
            InputsEvent.Made => edges.ToList(),
            InputsEvent.Changed when earlier != null => edges.Where(e => !earlier.Contains(e)).ToList(),
            _ => new List<BodyTopoRef>(),
        };
        seen = edges.ToList();
        var kept = notes?.Where(n => edges.Contains(n.Edge)).ToList() ?? new List<SheetEdgeSide>();
        foreach (var e in picked)
            if (!kept.Any(n => n.Edge == e) && SideOf(before, e) is { } note) kept.Add(note);
        var next = kept.Count > 0 ? kept : null;
        bool changed = !(next == null ? notes == null || notes.Count == 0 : notes != null && notes.SequenceEqual(next));
        notes = next;
        return changed;
    }
}
