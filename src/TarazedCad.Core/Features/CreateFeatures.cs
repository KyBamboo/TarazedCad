using TarazedCad.Core.Data;
using TarazedCad.Core.Eval;
using TarazedCad.Core.Expressions;
using TarazedCad.Core.Rna;
using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Mathematics;

namespace TarazedCad.Core.Features;

/// <summary>Shared inputs of profile-based features.</summary>
public abstract class ProfileFeature : Feature
{
    [Prop("Profiles", Subtype = PropSubtype.ProfileSelection, Order = -50, Description = "Closed sketch profiles.")]
    public List<ProfileRef> Profiles { get; set; } = new();

    /// <summary>Planar body faces used as profiles (Fusion lets you extrude a face directly).</summary>
    [Prop("Faces", Subtype = PropSubtype.TopoSelection, Order = -49, Hidden = true)]
    public List<BodyTopoRef> FaceProfiles { get; set; } = new();

    [Prop("Operation", Order = 50)] public FeatureOperation Operation { get; set; } = FeatureOperation.NewBody;

    [Prop("Bodies", Subtype = PropSubtype.BodySelection, Order = 51, ShowIf = "Operation!=NewBody", Description = "Bodies to join/cut/intersect. Empty = the bodies the result touches, less inserted parts, bodies hidden when it was made and, for Join, other components' bodies.")]
    public List<string> TargetBodies { get; set; } = new();

    public override string? MissingInput() => Profiles.Count == 0 && FaceProfiles.Count == 0 ? "Select a profile." : null;

    /// <summary>Fusion hides a sketch once a feature consumes its profiles (the sketch stays in the browser).</summary>
    public override void OnCreated(Document doc)
    {
        base.OnCreated(doc);
        foreach (var p in Profiles) doc.HiddenItems.Add(p.SketchId);
    }

    /// <summary>World-space profiles from sketch profile refs and planar face refs.</summary>
    protected List<PlanarProfile> ResolveAllProfiles(EvalContext ctx)
    {
        var list = Profiles.Count > 0 ? ctx.ResolveProfiles(Profiles) : new List<PlanarProfile>();
        foreach (var fr in FaceProfiles)
        {
            // The kernel returns the face's boundary as a planar profile in the body's component coordinates; move its
            // plane to world like the sketch profiles (the regions are 2D, in that plane).
            var (body, _, idx) = ctx.ResolveTopo(fr.BodyKey, fr.Topo);
            var p = ctx.Kernel.FaceProfile(body.Shape ?? throw new FeatureException("Reference bodies cannot be used as profiles."), idx);
            var w = ctx.ComponentToWorld(body.ComponentId);
            list.Add(w.IsIdentity ? p : new PlanarProfile(p.Plane.Transformed(w), p.Regions));
        }
        return list;
    }

    public override bool InitFromSelection(Selection selection, EvalState state, Document doc)
    {
        Profiles = selection.OfKind(SelKind.Profile).Where(s => s.Profile != null).Select(s => s.Profile!).ToList();
        FaceProfiles = selection.OfKind(SelKind.Face).Where(s => s.Topo != null).Select(s => new BodyTopoRef(s.Key, s.Topo!.Value)).ToList();
        // Default operation: Join once there is a solid of the feature's own component to join to, New Body for the
        // first body. A solid of another component (an imported part) is not joined to by itself (see
        // EvalContext.ApplyOperation), so a profile drawn on one starts as a new body.
        if (state.Bodies.Any(b => b.Shape != null && b.ComponentId == ComponentId)) Operation = FeatureOperation.Join;
        return Profiles.Count > 0 || FaceProfiles.Count > 0;
    }
}

/// <summary>
/// How far an extrude goes, measured along the profile plane's normal: Distance (one way, from an optional start
/// offset), Symmetric (Distance each way), TwoSides (Distance one way and Distance 2 the other), ThroughAll (past every
/// body one way), ThroughAllBothSides (past every body both ways).
/// </summary>
public enum ExtentType { Distance, Symmetric, TwoSides, ThroughAll, ThroughAllBothSides }

/// <summary>Extrude profiles or planar faces (Fusion Extrude, shortcut E).</summary>
[Feature("extrude", "Extrude", Category = "Create", Icon = "extrude", Order = 10, Shortcut = "E", Description = "Add depth to a profile or planar face.")]
public sealed class ExtrudeFeature : ProfileFeature
{
    [Prop("Extent")] public ExtentType Extent { get; set; } = ExtentType.Distance;
    [Prop("Distance", Subtype = PropSubtype.Distance, ShowIf = "Extent=Distance|Symmetric|TwoSides")] public Expr Distance { get; set; } = "10 mm";
    [Prop("Distance 2", Subtype = PropSubtype.Distance, ShowIf = "Extent=TwoSides")] public Expr Distance2 { get; set; } = "10 mm";
    [Prop("Start Offset", Subtype = PropSubtype.Distance, ShowIf = "Extent=Distance|ThroughAll")] public Expr StartOffset { get; set; } = "0 mm";
    [Prop("Taper Angle", Subtype = PropSubtype.Angle, ShowIf = "Extent=Distance|Symmetric|TwoSides")] public Expr Taper { get; set; } = "0 deg";
    [Prop("Flip Direction")] public bool Flip { get; set; }

    public override void Evaluate(EvalContext ctx)
    {
        var profiles = ResolveAllProfiles(ctx);
        var taper = ctx.Angle(Taper, "Taper angle");
        // One tool solid per sketch plane, each combined with the model in turn. Range is recomputed per profile, so a
        // through-all extent also sizes itself to bodies made by the earlier profiles.
        for (int pi = 0; pi < profiles.Count; pi++)
        {
            var profile = profiles[pi];
            var (start, end) = Range(ctx, profile.Plane);
            if (Math.Abs(end - start) < 1e-9) throw new FeatureException("Extrude distance is zero.");
            var tool = Math.Abs(taper) > 1e-12 ? Tapered(ctx, profile, start, end, taper) : ctx.Kernel.Extrude(profile, start, end);
            // The tool's faces named after the sketch curves they are swept from (v194), so a pick on them is found
            // again whatever else the sketch comes to hold.
            ctx.NameSources = TopoNames.Extruded(Id, profile, pi, start, end, Math.Abs(taper) > 1e-12);
            ctx.ApplyOperation(tool, Operation, TargetBodies);
        }
        ctx.NameSources = null;
    }

    /// <summary>
    /// The tapered tool solid between <paramref name="start"/> and <paramref name="end"/> along the profile normal.
    /// </summary>
    /// <remarks>
    /// The outline is whole where the extrude starts from, and is drawn in (a positive angle) or let out (a negative
    /// one) with the distance from there, whichever way the extrude runs: at the sketch plane, or at the Start Offset
    /// plane of a Distance extent. Flip Direction turns the body over to the other side of that plane and changes
    /// nothing else about it; so does a negative distance.
    /// <para>
    /// The kernel tapers upwards only (along the profile normal, whole at the lower end), or both ways from the profile
    /// plane when that lies between the two ends. So the profile is first moved along its normal to the plane the
    /// outline is whole at. Then one of three: the body lies above that plane, and the kernel makes it as it is; it
    /// lies on both sides, and the kernel makes it both ways from the plane; it lies below, and it is made above and
    /// mirrored in the plane.
    /// </para>
    /// <para>
    /// (Until v60 the outline of a flipped or negative-distance tapered extrude was whole at the far end instead, so
    /// that it did not match the sketch at the sketch plane, and Flip also turned drawing in into letting out.)
    /// </para>
    /// </remarks>
    private Shape Tapered(EvalContext ctx, PlanarProfile profile, double start, double end, double taper)
    {
        double whole = Extent == ExtentType.Distance ? ctx.Length(StartOffset, "Start offset") * (Flip ? -1 : 1) : 0;
        // (A Two Sides extent with a negative distance can lie wholly to one side of the sketch plane, and a through
        // all extent does: the outline is then whole at the end nearer the sketch.)
        whole = Math.Clamp(whole, start, end);
        var plane = profile.Plane;
        var moved = new PlanarProfile(new Frame3d(plane.Origin + plane.ZDir * whole, plane.XDir, plane.YDir), profile.Regions);
        if (whole - start < 1e-9) return ctx.Kernel.Extrude(moved, 0, end - start, taper);
        if (end - whole < 1e-9) return ctx.Kernel.Transform(ctx.Kernel.Extrude(moved, 0, end - start, taper), Mat4d.Mirror(moved.Plane.Origin, plane.ZDir));
        return ctx.Kernel.Extrude(moved, start - whole, end - whole, taper);
    }

    /// <summary>
    /// Start and end of the extrusion as signed distances (mm) along the profile normal, start &lt; end. Flip mirrors
    /// the one-sided extents to the other side of the plane (s = -1); a symmetric extent is unaffected.
    /// </summary>
    private (double Start, double End) Range(EvalContext ctx, Frame3d plane)
    {
        double s = 1;
        if (Flip) s = -1;
        switch (Extent)
        {
            case ExtentType.Distance:
                {
                    var d = ctx.Length(Distance, "Distance") * s;
                    var o = ctx.Length(StartOffset, "Start offset") * s;
                    // A negative distance extrudes backwards from the offset plane.
                    return d >= 0 ? (o, o + d) : (o + d, o);
                }
            case ExtentType.Symmetric:
                {
                    var d = Math.Abs(ctx.Length(Distance, "Distance"));
                    return (-d, d);
                }
            case ExtentType.TwoSides:
                {
                    // Side one runs d1 along the (possibly flipped) normal, side two d2 the opposite way.
                    var d1 = ctx.Length(Distance, "Distance") * s; var d2 = ctx.Length(Distance2, "Distance 2") * s;
                    var a = d1; var b = -d2;
                    return a > b ? (b, a) : (a, b);
                }
            case ExtentType.ThroughAll:
            case ExtentType.ThroughAllBothSides:
                {
                    // "Through all" is a finite extrude long enough to pass every body, measured along the profile
                    // normal from the profile plane (EvalContext.ThroughAllSpan). Each side runs at least 1 mm, so a
                    // side with no body beyond it still makes a valid tool.
                    var (near, far) = ctx.ThroughAllSpan(plane.Origin, plane.ZDir);
                    if (Extent == ExtentType.ThroughAllBothSides) return (Math.Min(near, -1), Math.Max(far, 1));
                    var o = ctx.Length(StartOffset, "Start offset") * s;
                    return s > 0 ? (o, Math.Max(far, o + 1)) : (Math.Min(near, o - 1), o);
                }
        }
        return (0, 10);
    }

    public override string Summary() => $"Extrude {Extent} {Distance.Text} ({Operation})";
}

/// <summary>Angle: sweep the given angle one way; Full: 360°; Symmetric: the given angle split evenly to both
/// sides.</summary>
public enum RevolveExtent { Angle, Full, Symmetric }

/// <summary>Revolve profiles about an axis.</summary>
[Feature("revolve", "Revolve", Category = "Create", Icon = "revolve", Order = 20, Description = "Revolve a profile around an axis.")]
public sealed class RevolveFeature : ProfileFeature
{
    [Prop("Axis", Subtype = PropSubtype.AxisSelection)] public AxisRef Axis { get; set; } = AxisRef.Z;
    [Prop("Extent")] public RevolveExtent Extent { get; set; } = RevolveExtent.Full;
    [Prop("Angle", Subtype = PropSubtype.Angle, ShowIf = "Extent=Angle|Symmetric")] public Expr Angle { get; set; } = "180 deg";
    [Prop("Flip Direction")] public bool Flip { get; set; }

    public override void Evaluate(EvalContext ctx)
    {
        var axis = ctx.ResolveAxis(Axis);
        var profiles = ResolveAllProfiles(ctx);
        for (int pi = 0; pi < profiles.Count; pi++)
        {
            var profile = profiles[pi];
            Shape tool;
            // For naming its faces: the profile where it starts turning, and how far it turns.
            var from = profile;
            double turn = MathX.TwoPi;
            switch (Extent)
            {
                case RevolveExtent.Full:
                    tool = ctx.Kernel.Revolve(profile, axis, MathX.TwoPi); break;
                case RevolveExtent.Symmetric:
                    {
                        // The kernel revolves one way only: turn the profile back by a about the axis, then revolve 2a
                        // (capped at a full turn), which covers -a..+a around the original profile position.
                        var a = Math.Abs(ctx.Angle(Angle));
                        var rotated = new PlanarProfile(profile.Plane.Transformed(Mat4d.RotateAbout(axis.Origin, axis.Direction, -a)), profile.Regions);
                        (from, turn) = (rotated, Math.Min(2 * a, MathX.TwoPi));
                        tool = ctx.Kernel.Revolve(rotated, axis, turn);
                        break;
                    }
                default:
                    {
                        var a = ctx.Angle(Angle);
                        if (Flip) a = -a;
                        if (Math.Abs(a) < 1e-9) throw new FeatureException("Revolve angle is zero.");
                        turn = Math.Clamp(a, -MathX.TwoPi, MathX.TwoPi);
                        tool = ctx.Kernel.Revolve(profile, axis, turn);
                        break;
                    }
            }
            ctx.Tool = ToolNames.BySurface(Id, tool, ToolNames.Revolved(from, axis, turn, pi.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            ctx.ApplyOperation(tool, Operation, TargetBodies);
        }
    }
}

/// <summary>Path made of sketch curves or body edges.</summary>
public sealed class PathRef
{
    /// <summary>Sketch holding <see cref="CurveIds"/> (the sketcher's curve ids, valid for as long as the curve
    /// exists).</summary>
    public string? SketchId { get; set; }
    public List<int> CurveIds { get; set; } = new();
    /// <summary>Body edges, re-found after upstream changes like any face or edge reference.</summary>
    public List<BodyTopoRef> Edges { get; set; } = new();
    public bool IsEmpty => (SketchId == null || CurveIds.Count == 0) && Edges.Count == 0;
}

/// <summary>Sweep a profile along a path.</summary>
[Feature("sweep", "Sweep", Category = "Create", Icon = "sweep", Order = 30, Description = "Sweep a profile along a path.")]
public sealed class SweepFeature : ProfileFeature
{
    [Prop("Path", Subtype = PropSubtype.PathSelection, Order = -45)] public PathRef Path { get; set; } = new();
    [Prop("Orientation")] public SweepOrientation Orientation { get; set; } = SweepOrientation.Perpendicular;
    [Prop("Twist Angle", Subtype = PropSubtype.Angle)] public Expr Twist { get; set; } = "0 deg";
    [Prop("End Scale", Min = 0.01)] public Expr EndScale { get; set; } = "1";

    public override string? MissingInput() => base.MissingInput() ?? (Path.IsEmpty ? "Select a path." : null);

    // The profile from the selection as for any profile feature, and the path from the sketch curves and edges
    // selected with it (as Pipe takes its path), so that a script can make a sweep: select the profile, the
    // path's curves or its whole sketch, then feature.sweep. (A whole sketch stands for all its curves that
    // are not construction lines: a script knows a sketch by its name and not its curves by their numbers.)
    public override bool InitFromSelection(Selection selection, EvalState state, Document doc)
    {
        bool found = base.InitFromSelection(selection, state, doc);
        var curves = selection.OfKind(SelKind.SketchCurve).ToList();
        if (curves.Count > 0) { Path.SketchId = curves[0].Key; Path.CurveIds = curves.Where(c => c.Key == curves[0].Key).Select(c => c.Index).ToList(); }
        else if (selection.OfKind(SelKind.Sketch).FirstOrDefault() is { } whole && state.Sketches.GetValueOrDefault(whole.Key) is { } sketch)
        {
            Path.SketchId = whole.Key;
            Path.CurveIds = sketch.Model.Curves.Where(c => !c.Construction).Select(c => c.Id).ToList();
        }
        var edges = selection.OfKind(SelKind.Edge).Where(e => e.Topo != null).Select(e => new BodyTopoRef(e.Key, e.Topo!.Value)).ToList();
        if (edges.Count > 0) Path.Edges = edges;
        return found;
    }

    public override void Evaluate(EvalContext ctx)
    {
        var path = ResolvePath(ctx, Path);
        var opts = new SweepOptions { Orientation = Orientation, TwistAngle = ctx.Angle(Twist), EndScale = ctx.Number(EndScale, "End scale") };
        var profiles = ResolveAllProfiles(ctx);
        for (int pi = 0; pi < profiles.Count; pi++)
        {
            var along = StartingAt(path, profiles[pi]);
            var tool = ctx.Kernel.Sweep(profiles[pi], along, opts);
            ctx.Tool = Names(ctx, tool, profiles[pi], pi, along);
            ctx.ApplyOperation(tool, Operation, TargetBodies);
        }
    }

    /// <summary>
    /// The names of the sweep's faces (v196): a side after the profile's curve and the path's curve it was made by. A path
    /// curve has its sketch curve's number, or "e" and its place among the picked edges.
    /// </summary>
    private ToolNames Names(EvalContext ctx, Shape tool, PlanarProfile profile, int pi, Path3d along)
    {
        var drawn = new List<(string Name, List<Vec3d> Points)>();
        static List<Vec3d> Points(Curve3d c) => Enumerable.Range(0, 33).Select(i => c.PointAt(i / 32.0)).ToList();
        if (Path.SketchId != null)
        {
            var sk = ctx.Sketch(Path.SketchId);
            foreach (var id in Path.CurveIds) drawn.Add(($"{id}", Points(new PlanarCurve3d(sk.Frame, sk.Model.ToCurve2d(id)))));
        }
        for (int i = 0; i < Path.Edges.Count; i++)
        {
            var (body, mesh, idx) = ctx.ResolveTopo(Path.Edges[i].BodyKey, Path.Edges[i].Topo);
            var w = ctx.ComponentToWorld(body.ComponentId);
            drawn.Add(($"e{i}", mesh.Edges[idx].Points.Select(w.TransformPoint).ToList()));
        }
        // Which drawn curve a piece of the path is: the one its middle is nearest to (the path was put in order, turned
        // round and may have been divided since).
        string Drawn(Curve3d c)
        {
            var p = c.PointAt(0.5);
            return drawn.OrderBy(d => Enumerable.Range(1, d.Points.Count - 1).Min(i =>
            {
                var ab = d.Points[i] - d.Points[i - 1];
                double u = ab.LengthSquared > 0 ? Math.Clamp(Vec3d.Dot(p - d.Points[i - 1], ab) / ab.LengthSquared, 0, 1) : 0;
                return Vec3d.Distance(p, d.Points[i - 1] + ab * u);
            })).First().Name;
        }
        static Vec3d Leaving(Curve3d c) => (c.PointAt(1e-4) - c.Start).Normalized();
        static Vec3d Reaching(Curve3d c) => (c.End - c.PointAt(1 - 1e-4)).Normalized();
        var segs = along.Segments;
        var joints = new List<(Vec3d, Vec3d, string)>();
        for (int i = 1; i < segs.Count; i++)
            joints.Add((segs[i].Start, (Reaching(segs[i - 1]) + Leaving(segs[i])).Normalized(), Drawn(segs[i])));
        return ToolNames.Swept(Id, tool, new[] { new ToolNames.Section($"{pi}.", profile) }, !along.IsClosed, joints, Drawn(segs[0]),
            along.IsClosed ? null : (segs[^1].End, Reaching(segs[^1])));
    }

    /// <summary>
    /// The path as this profile is to be taken along it: begun where the profile is. Which end of a path is its
    /// first, and where round a closed path it begins, is how the path happened to be drawn (a circle begins at
    /// three o'clock), and nothing the user chose. A kernel carries the profile along as it stands to the path's
    /// own start, so a profile drawn at the path's far end, or anywhere else round a closed path, would be swung
    /// about at arm's length. An open path with its last point in the profile's plane (and its first not there,
    /// or further from the profile's middle) is turned round. A closed path is begun where it passes through the
    /// profile's plane nearest the profile's middle: at the joint there, or with the line or arc it passes
    /// through on divided at that point, a circle as its two halves from there (inside an ellipse or a spline
    /// it is left as drawn).
    /// </summary>
    public static Path3d StartingAt(Path3d path, PlanarProfile profile)
    {
        var segs = path.Segments;
        if (segs.Count == 0 || profile.Regions.Count == 0) return path;
        var plane = profile.Plane;
        var outline = profile.Regions.SelectMany(r => r.Outer.ToPolygon(0.01)).ToList();
        if (outline.Count == 0) return path;
        var middle = plane.PointAt(new Vec2d(0.5 * (outline.Min(q => q.X) + outline.Max(q => q.X)), 0.5 * (outline.Min(q => q.Y) + outline.Max(q => q.Y))));
        double size = Math.Max(1e-3, segs.Max(c => Vec3d.Distance(c.Start, c.PointAt(0.5)) + Vec3d.Distance(c.PointAt(0.5), c.End)));
        double near = 1e-6 * size;
        double Off(Vec3d point) => Vec3d.Dot(point - plane.Origin, plane.ZDir.Normalized());
        if (!path.IsClosed)
        {
            Vec3d first = segs[0].Start, last = segs[^1].End;
            bool lastIn = Math.Abs(Off(last)) <= near, firstIn = Math.Abs(Off(first)) <= near;
            if (lastIn && (!firstIn || Vec3d.Distance(last, middle) < Vec3d.Distance(first, middle) - near))
                return new Path3d(Enumerable.Reverse(segs).Select(c => c.Reversed()).ToList());
            return path;
        }
        // Where the closed path passes through the profile's plane: looked for at 64 places along each of its
        // curves and then narrowed down.
        (int Seg, double T, double Away) best = (0, 0, Math.Abs(Off(segs[0].Start)) <= near ? Vec3d.Distance(segs[0].Start, middle) : double.MaxValue);
        double fromStart = best.Away;
        for (int i = 0; i < segs.Count; i++)
        {
            const int steps = 64;
            double before = Off(segs[i].PointAt(0));
            for (int k = 1; k <= steps; k++)
            {
                double t0 = (k - 1.0) / steps, t1 = (double)k / steps, after = Off(segs[i].PointAt(t1));
                double? at = null;
                if (Math.Abs(after) <= near) at = t1;
                else if (before * after < 0 && Math.Abs(before) > near)
                {
                    double lo = t0, hi = t1, low = before;
                    for (int it = 0; it < 60; it++)
                    {
                        double mid = 0.5 * (lo + hi), m = Off(segs[i].PointAt(mid));
                        if (m == 0) { lo = hi = mid; break; }
                        if (m * low < 0) hi = mid; else { lo = mid; low = m; }
                    }
                    at = 0.5 * (lo + hi);
                }
                before = after;
                if (at is not { } t) continue;
                double away = Vec3d.Distance(segs[i].PointAt(t), middle);
                if (away < best.Away - near) best = (i, t, away);
            }
        }
        if (!(best.Away < fromStart - near)) return path;
        var (seg, part, _) = best;
        // At a joint: the same curves, begun with the one that leaves it.
        if (Vec3d.Distance(segs[seg].PointAt(part), segs[seg].End) <= near) { seg = (seg + 1) % segs.Count; part = 0; }
        if (Vec3d.Distance(segs[seg].PointAt(part), segs[seg].Start) <= near)
            return seg == 0 ? path : new Path3d(segs.Skip(seg).Concat(segs.Take(seg)).ToList());
        // Inside a curve: its second part first, the first part last.
        (Curve3d Head, Curve3d Tail)? halves = segs[seg] switch
        {
            PlanarCurve3d { Curve: LineSeg2d line } on => (new PlanarCurve3d(on.Frame, new LineSeg2d(line.Start, line.PointAt(part))), new PlanarCurve3d(on.Frame, new LineSeg2d(line.PointAt(part), line.End))),
            PlanarCurve3d { Curve: ArcSeg2d arc } on => (new PlanarCurve3d(on.Frame, new ArcSeg2d(arc.Center, arc.Radius, arc.StartAngle, arc.Sweep * part)),
                new PlanarCurve3d(on.Frame, new ArcSeg2d(arc.Center, arc.Radius, arc.StartAngle + arc.Sweep * part, arc.Sweep * (1 - part)))),
            Polyline3d chain => Divided(chain, part),
            _ => null,
        };
        // (A circle: as its two halves from there. OpenCascade's sweep fails on a profile of straight sides round a
        // single whole circle that begins at the profile, and makes it round two half circles.)
        if (segs.Count == 1 && segs[0] is PlanarCurve3d { Curve: CircleSeg2d circle } round)
        {
            double turn = circle.Clockwise ? -Math.PI : Math.PI, from = circle.StartAngle + 2 * turn * part;
            return new Path3d(new PlanarCurve3d(round.Frame, new ArcSeg2d(circle.Center, circle.Radius, from, turn)), new PlanarCurve3d(round.Frame, new ArcSeg2d(circle.Center, circle.Radius, from + turn, turn)));
        }
        if (halves is not { } two) return path;
        return new Path3d(new[] { two.Tail }.Concat(segs.Skip(seg + 1)).Concat(segs.Take(seg)).Append(two.Head).ToList());

        // A chain of straight pieces divided where the given part of its length has been run.
        static (Curve3d, Curve3d)? Divided(Polyline3d chain, double part)
        {
            var points = chain.Points;
            double whole = 0;
            for (int i = 1; i < points.Count; i++) whole += Vec3d.Distance(points[i], points[i - 1]);
            double run = 0, upTo = whole * part;
            for (int i = 1; i < points.Count; i++)
            {
                double piece = Vec3d.Distance(points[i], points[i - 1]);
                if (run + piece >= upTo - 1e-12)
                {
                    var at = chain.PointAt(part);
                    var head = points.Take(i).ToList(); var tail = points.Skip(i).ToList();
                    if (!head[^1].ApproxEquals(at, 1e-9)) head.Add(at);
                    if (!tail[0].ApproxEquals(at, 1e-9)) tail.Insert(0, at);
                    if (head.Count < 2 || tail.Count < 2) return null;
                    return (new Polyline3d(head), new Polyline3d(tail));
                }
                run += piece;
            }
            return null;
        }
    }

    /// <summary>Chains the referenced curves/edges into a connected path, in the order and direction they were drawn (see <see cref="StartingAt"/> for where a profile then begins it).</summary>
    public static Path3d ResolvePath(EvalContext ctx, PathRef p)
    {
        var segs = new List<Curve3d>();
        if (p.SketchId != null)
        {
            var sk = ctx.Sketch(p.SketchId);
            foreach (var id in p.CurveIds)
            {
                if (!sk.Model.Exists(id)) throw new FeatureException("A path curve was deleted.");
                segs.Add(new PlanarCurve3d(sk.Frame, sk.Model.ToCurve2d(id)));
            }
        }
        foreach (var e in p.Edges)
        {
            // Body edges are used as their display polylines (the tessellated edge points), moved to world space, so a
            // curved edge becomes a chain of short straight segments.
            var (body, mesh, idx) = ctx.ResolveTopo(e.BodyKey, e.Topo);
            var w = ctx.ComponentToWorld(body.ComponentId);
            segs.Add(new Polyline3d(mesh.Edges[idx].Points.Select(w.TransformPoint).ToList()));
        }
        if (segs.Count == 0) throw new FeatureException("Path is empty.");
        return new Path3d(ChainCurves(segs));
    }

    /// <summary>Orders and orients curve segments head-to-tail.</summary>
    public static List<Curve3d> ChainCurves(List<Curve3d> segs)
    {
        if (segs.Count <= 1) return segs;
        var remaining = new List<Curve3d>(segs);
        var chain = new List<Curve3d> { remaining[0] };
        remaining.RemoveAt(0);
        // Grow the chain from the first segment: each pass attaches one remaining segment to either end of the chain,
        // reversing it if needed. End points within 1e-4 mm count as joined. O(n²), fine for path sizes.
        const double tol = 1e-4;
        while (remaining.Count > 0)
        {
            bool found = false;
            for (int i = 0; i < remaining.Count; i++)
            {
                var c = remaining[i];
                if (c.Start.ApproxEquals(chain[^1].End, tol)) { chain.Add(c); }
                else if (c.End.ApproxEquals(chain[^1].End, tol)) { chain.Add(c.Reversed()); }
                else if (c.End.ApproxEquals(chain[0].Start, tol)) { chain.Insert(0, c); }
                else if (c.Start.ApproxEquals(chain[0].Start, tol)) { chain.Insert(0, c.Reversed()); }
                else continue;
                remaining.RemoveAt(i); found = true; break;
            }
            if (!found) throw new FeatureException("Path curves are not connected end to end.");
        }
        return chain;
    }
}

/// <summary>Loft through two or more profiles.</summary>
[Feature("loft", "Loft", Category = "Create", Icon = "loft", Order = 40, Description = "Blend between two or more profiles.")]
public sealed class LoftFeature : Feature
{
    [Prop("Sections", Subtype = PropSubtype.ProfileSelection, Description = "Profiles in loft order.")]
    public List<ProfileRef> Sections { get; set; } = new();
    [Prop("Ruled")] public bool Ruled { get; set; }
    [Prop("Closed")] public bool Closed { get; set; }
    [Prop("Operation")] public FeatureOperation Operation { get; set; } = FeatureOperation.NewBody;
    [Prop("Bodies", Subtype = PropSubtype.BodySelection, ShowIf = "Operation!=NewBody")] public List<string> TargetBodies { get; set; } = new();

    public override string? MissingInput() => Sections.Count < 2 ? "Select at least two profiles." : null;

    public override bool InitFromSelection(Selection selection, EvalState state, Document doc)
    {
        Sections = selection.OfKind(SelKind.Profile).Where(s => s.Profile != null).Select(s => s.Profile!).ToList();
        return Sections.Count >= 2;
    }

    /// <summary>As Extrude does: the sketches of the sections are hidden once the loft has used them (they stay in the browser).</summary>
    public override void OnCreated(Document doc)
    {
        base.OnCreated(doc);
        foreach (var s in Sections) doc.HiddenItems.Add(s.SketchId);
    }

    public override void Evaluate(EvalContext ctx)
    {
        // Each section resolved on its own (even two from one sketch), so the loft gets one profile per section in
        // order.
        var sections = Sections.Select(s => ctx.ResolveProfiles(new[] { s })[0]).ToList();
        var tool = ctx.Kernel.Loft(sections, new LoftOptions { Ruled = Ruled, Closed = Closed });
        // Each section by its sketch, so that one put in between leaves the others' names as they are (v196).
        ctx.Tool = ToolNames.Swept(Id, tool, sections.Select((p, i) => new ToolNames.Section($"{Sections[i].SketchId}.", p)).ToList(), !Closed);
        ctx.ApplyOperation(tool, Operation, TargetBodies);
    }
}

public enum PrimitiveAxis { Z, Y, X }

/// <summary>
/// Common inputs of primitive solids (Fusion Create ▸ Box/Cylinder/Sphere/Torus/Cone): an X/Y/Z position (the centre of
/// the base for box, cylinder and cone; the centre for sphere and torus) and the world axis the height or torus axis
/// runs along.
/// </summary>
public abstract class PrimitiveFeature : Feature
{
    [Prop("X", Subtype = PropSubtype.Distance, Order = -50, Description = "Position X: centre of the base (box, cylinder, cone) or the centre (sphere, torus).")]
    public Expr X { get; set; } = "0 mm";
    [Prop("Y", Subtype = PropSubtype.Distance, Order = -49, Description = "Position Y.")] public Expr Y { get; set; } = "0 mm";
    [Prop("Z", Subtype = PropSubtype.Distance, Order = -48, Description = "Position Z.")] public Expr Z { get; set; } = "0 mm";
    [Prop("Axis", Order = -45, Description = "World axis the height runs along (box, cylinder, cone) or the torus axis.")]
    public PrimitiveAxis Axis { get; set; } = PrimitiveAxis.Z;
    // Placement from before X/Y/Z (older designs and scripts, or a primitive started on a face): a point on a plane. The
    // X/Y/Z position adds to that point.
    [Prop("Plane", Subtype = PropSubtype.PlaneSelection, Order = -44, Hidden = true)] public PlaneRef Plane { get; set; } = PlaneRef.XY;
    [Prop("Center X", Subtype = PropSubtype.Distance, Order = -43, Hidden = true)] public Expr CenterX { get; set; } = "0 mm";
    [Prop("Center Y", Subtype = PropSubtype.Distance, Order = -42, Hidden = true)] public Expr CenterY { get; set; } = "0 mm";
    [Prop("Operation", Order = 50)] public FeatureOperation Operation { get; set; } = FeatureOperation.NewBody;
    [Prop("Bodies", Subtype = PropSubtype.BodySelection, Order = 51, ShowIf = "Operation!=NewBody")] public List<string> TargetBodies { get; set; } = new();

    /// <summary>Base frame: origin at the position, Z along the axis (an older placement: along the plane's normal).</summary>
    protected Frame3d Placement(EvalContext ctx)
    {
        var plane = ctx.ResolvePlane(Plane);
        // Older placement point on the plane plus the X/Y/Z offset, which is in world axes.
        var origin = plane.PointAt(ctx.Length(CenterX), ctx.Length(CenterY)) + new Vec3d(ctx.Length(X), ctx.Length(Y), ctx.Length(Z));
        // A primitive placed on a face or construction plane stands on that plane; Axis only applies on the XY default.
        if (Plane != PlaneRef.XY) return new Frame3d(origin, plane.XDir, plane.YDir);
        return Axis switch
        {
            PrimitiveAxis.Y => new Frame3d(origin, Vec3d.UnitZ, Vec3d.UnitX), // height along +Y
            PrimitiveAxis.X => new Frame3d(origin, Vec3d.UnitY, Vec3d.UnitZ), // height along +X
            _ => new Frame3d(origin, Vec3d.UnitX, Vec3d.UnitY),
        };
    }

    public override bool InitFromSelection(Selection selection, EvalState state, Document doc)
    {
        var face = selection.OfKind(SelKind.Face).FirstOrDefault();
        if (face?.Topo != null)
        {
            // Noted as a sketch's face is (v193), so the primitive stays on it when the part is moved, resized or turned.
            var body = state.Body(face.Key);
            Plane = PlaneRef.OfFace(face.Key, face.Topo.Value, body?.CachedMesh is { } mesh ? TopoNote.OfFace(mesh, face.Index, body.Placed) : null);
            // Joined to the body it stands on when that body is of its own component (see ProfileFeature).
            if (state.Body(face.Key)?.ComponentId == ComponentId) Operation = FeatureOperation.Join;
            return true;
        }
        var cp = selection.OfKind(SelKind.ConstructionPlane).FirstOrDefault();
        if (cp != null) { Plane = PlaneRef.OfConstruction(cp.Key); return true; }
        var op = selection.OfKind(SelKind.OriginPlane).FirstOrDefault();
        if (op != null) { Axis = op.Key switch { "XZ" => PrimitiveAxis.Y, "YZ" => PrimitiveAxis.X, _ => PrimitiveAxis.Z }; return true; }
        return false;
    }
}

[Feature("box", "Box", Category = "Create", Icon = "box", Order = 60, Description = "Box primitive, solid or hollow (a square tube, a tray, a lid or a sealed box, with more walls inside it if wanted): its base is centred on the X/Y/Z position.")]
public sealed class BoxFeature : HollowPrimitiveFeature
{
    [Prop("Length", Subtype = PropSubtype.Distance)] public Expr Length { get; set; } = "40 mm";
    [Prop("Width", Subtype = PropSubtype.Distance)] public Expr Width { get; set; } = "30 mm";
    [Prop("Height", Subtype = PropSubtype.Distance)] public Expr Height { get; set; } = "20 mm";

    public override void Evaluate(EvalContext ctx)
    {
        var f = Placement(ctx);
        double l = ctx.Length(Length, "Length"), w = ctx.Length(Width, "Width"), h = ctx.Length(Height, "Height");
        if (l <= 0 || w <= 0 || Math.Abs(h) < 1e-9) throw new FeatureException("Box dimensions must be positive.");
        if (Hollow)
        {
            // Hollow: the walls stand on the base (or hang |h| below it), each a box less the box of its hollow.
            var b = h < 0 ? f.Offset(h) : f;
            var (wall, end, inner) = HollowInputs(ctx);
            var walls = BoxGeometry.Plan(l, w, Math.Abs(h), wall, Ends, end, inner);
            InnerWallList.Apply(ctx, walls.Select(x => BoxGeometry.Build(ctx.Kernel, b, x)).ToList(), Operation, TargetBodies, walls.Select((x, i) =>
                (IReadOnlyList<NamedSurface>)WallNames.Ends(WallNames.Of(i), b, x.Span, h < 0).Concat(WallNames.Sides(WallNames.Of(i), b, x.HalfLength, x.HalfWidth))
                    .Concat(WallNames.Sides(WallNames.Of(i) + "in:", b, x.InsideHalfLength, x.InsideHalfWidth)).ToList()).ToList());
            return;
        }
        // The kernel's box grows from a corner: move the frame to the base corner (-l/2, -w/2), and for a negative
        // height also down by |h| so the box hangs below the placement plane.
        var corner = new Frame3d(f.PointAt(-l / 2, -w / 2) + (h < 0 ? f.ZDir * h : Vec3d.Zero), f.XDir, f.YDir);
        var tool = ctx.Kernel.Box(corner, l, w, Math.Abs(h));
        ctx.Tool = ToolNames.BySurface(Id, tool, WallNames.Ends("", f, new(Math.Min(h, 0), Math.Max(h, 0), 0, 0), h < 0).Concat(WallNames.Sides("", f, l / 2, w / 2)).ToList());
        ctx.ApplyOperation(tool, Operation, TargetBodies);
    }
}

/// <summary>
/// A primitive that may be hollow, the hollow Cylinder's way (v185), now the Box's and the Cone's as well (v194): a
/// wall of constant thickness round a hollow, each end open or closed as Ends says, closed ends End Thickness thick (the
/// wall's while nothing of its own is typed), and more walls inside it as rows, each a body of its own (see
/// HollowWalls.cs for the rule). The same names in the same order on every one of them.
/// </summary>
public abstract class HollowPrimitiveFeature : PrimitiveFeature, IInnerWalls, IDialogNote, IFollowingValues
{
    [Prop("Hollow", Order = 10, Description = "A wall of constant thickness round a hollow: open at both ends, or closed at one end or both as Ends says.")]
    public bool Hollow { get; set; }
    [Prop("Wall Thickness", Subtype = PropSubtype.Distance, Order = 11, ShowIf = "Hollow", Description = "Measured in from the outside, square to it: the sizes stay the outside's.")]
    public Expr WallThickness { get; set; } = "2 mm";
    [Prop("Ends", Order = 12, ShowIf = "Hollow", Description = "Open Both: open at both ends (a tube). Closed Bottom: closed at the low end along the axis (a cup, a tray). Closed Top: closed at the high end (a cover, as a hollow dome is). Closed Both: sealed, its hollow shut inside. A cone's point closes its end whichever is chosen.")]
    public CylinderEnds Ends { get; set; } = CylinderEnds.OpenBoth;

    // End Thickness: how thick a closed end is, the outer wall's and every inner wall's alike. Whether it has a
    // value of its own is a state of its own (EndFollows), never worked out from what the texts happen to read:
    // empty, it follows Wall Thickness (and reads what that comes to); typed, it stays what was typed, also when
    // that equals the wall. What is saved is the two plain values below; the dialog and scripts use End Thickness.

    /// <summary>The end thickness as last typed (saved; while <see cref="EndFollows"/> it is kept the same as Wall Thickness).</summary>
    public Expr EndOwn { get; set; } = "2 mm";
    /// <summary>True while no end thickness of its own has been typed: closed ends are then as thick as the outer wall (saved).</summary>
    public bool EndFollows { get; set; } = true;

    [System.Text.Json.Serialization.JsonIgnore]
    [Prop("End Thickness", Subtype = PropSubtype.Distance, Order = 13, ShowIf = "Hollow&Ends!=OpenBoth", Description = "How thick every closed end is, the inner walls' too. Left empty it follows Wall Thickness; a typed thickness stays as typed.")]
    public Expr EndThickness
    {
        get
        {
            // (The same Expr is handed out as long as its text stands: its worked-out value is kept on it.)
            if (EndFollows && EndOwn.Text != WallThickness.Text) EndOwn = new Expr(WallThickness.Text, EndOwn.ParamName);
            return EndOwn;
        }
        set { EndOwn = value; EndFollows = false; }
    }

    public bool? Following(string propertyName) => propertyName == nameof(EndThickness) ? EndFollows : null;
    public void Follow(string propertyName) { if (propertyName == nameof(EndThickness)) EndFollows = true; }

    [Prop("Inner Walls", Order = 14, ShowIf = "Hollow", Description = InnerWallList.Help)]
    public string InnerWalls { get; set; } = "";

    [System.Text.Json.Serialization.JsonIgnore]
    public string? DialogNote
    {
        get
        {
            if (!Hollow) return null;
            var notes = new List<string>();
            if (Ends != CylinderEnds.OpenBoth && EndFollows)
                notes.Add($"End Thickness is the same as Wall Thickness ({WallThickness.Text}) until another is typed.");
            if (InnerWallList.Note(InnerWalls, Operation) is { } walls) notes.Add(walls);
            return notes.Count == 0 ? null : string.Join(" ", notes);
        }
    }

    /// <summary>The hollow's inputs worked out: the wall, every closed end's own thickness if one was typed (null while it follows the wall), and the inner walls.</summary>
    protected (double Wall, double? End, List<InnerWall> Inner) HollowInputs(EvalContext ctx)
    {
        double wall = ctx.Length(WallThickness, "Wall thickness");
        // End Thickness of its own only when one was typed (EndFollows says, not the texts: see EndThickness).
        double? end = Ends == CylinderEnds.OpenBoth || EndFollows ? null : ctx.Length(EndOwn, "End thickness");
        return (wall, end, InnerWallList.Parse(InnerWalls));
    }
}

[Feature("cylinder", "Cylinder", Category = "Create", Icon = "cylinder", Order = 61, Description = "Cylinder primitive, solid or hollow: a tube, a cup, a cover or a sealed can, with more walls inside it if wanted.")]
public sealed class CylinderFeature : HollowPrimitiveFeature
{
    [Prop("Diameter", Subtype = PropSubtype.Distance, Description = "The outside diameter, hollow or not.")] public Expr Diameter { get; set; } = "20 mm";
    [Prop("Height", Subtype = PropSubtype.Distance)] public Expr Height { get; set; } = "30 mm";

    public override void Evaluate(EvalContext ctx)
    {
        var f = Placement(ctx);
        double d = ctx.Length(Diameter, "Diameter"), h = ctx.Length(Height, "Height");
        if (d <= 0 || Math.Abs(h) < 1e-9) throw new FeatureException("Cylinder dimensions must be positive.");
        // Negative height: start the cylinder |h| below the plane so it ends on it.
        var b = h < 0 ? f.Offset(h) : f;
        if (!Hollow)
        {
            var tool = ctx.Kernel.Cylinder(b, d / 2, Math.Abs(h));
            ctx.Tool = ToolNames.BySurface(Id, tool, WallNames.Ends("", b, new(0, Math.Abs(h), 0, 0), h < 0).Append(ToolNames.Round("side", b, _ => d / 2)).ToList());
            ctx.ApplyOperation(tool, Operation, TargetBodies);
            return;
        }
        var (wall, end, inner) = HollowInputs(ctx);
        var walls = TubeGeometry.Plan(d / 2, Math.Abs(h), wall, Ends, end, inner);
        InnerWallList.Apply(ctx, walls.Select(w => TubeGeometry.Build(ctx.Kernel, b, w)).ToList(), Operation, TargetBodies, walls.Select((w, i) =>
            (IReadOnlyList<NamedSurface>)WallNames.Ends(WallNames.Of(i), b, new(w.Bottom, w.Top, w.EndBottom, w.EndTop), h < 0)
                .Append(ToolNames.Round(WallNames.Of(i) + "side", b, _ => w.Radius)).Append(ToolNames.Round(WallNames.Of(i) + "in:side", b, _ => w.Inside)).ToList()).ToList());
    }
}

[Feature("sphere", "Sphere", Category = "Create", Icon = "sphere", Order = 62)]
public sealed class SphereFeature : PrimitiveFeature
{
    [Prop("Diameter", Subtype = PropSubtype.Distance)] public Expr Diameter { get; set; } = "30 mm";
    /// <summary>Height of the centre above an older placement's plane (before X/Y/Z).</summary>
    [Prop("Center Height", Subtype = PropSubtype.Distance, Hidden = true)] public Expr CenterZ { get; set; } = "0 mm";

    public override void Evaluate(EvalContext ctx)
    {
        var f = Placement(ctx);
        var d = ctx.Length(Diameter, "Diameter");
        if (d <= 0) throw new FeatureException("Diameter must be positive.");
        var tool = ctx.Kernel.Sphere(f.Origin + f.ZDir * ctx.Length(CenterZ), d / 2);
        ctx.Tool = ToolNames.Whole(Id, tool, "side");
        ctx.ApplyOperation(tool, Operation, TargetBodies);
    }
}

[Feature("torus", "Torus", Category = "Create", Icon = "torus", Order = 65)]
public sealed class TorusFeature : PrimitiveFeature
{
    [Prop("Inner Diameter", Subtype = PropSubtype.Distance)] public Expr MajorDiameter { get; set; } = "40 mm";
    [Prop("Torus Diameter", Subtype = PropSubtype.Distance)] public Expr MinorDiameter { get; set; } = "10 mm";

    public override void Evaluate(EvalContext ctx)
    {
        var f = Placement(ctx);
        double inner = ctx.Length(MajorDiameter) / 2, min = ctx.Length(MinorDiameter) / 2;
        if (min <= 0 || inner < 0) throw new FeatureException("Torus needs a positive torus diameter and a non-negative inner diameter.");
        // Fusion's inner diameter is the hole through the middle; the tube centre circle is inner + tube radius.
        var tool = ctx.Kernel.Torus(f, inner + min, min);
        ctx.Tool = ToolNames.Whole(Id, tool, "side");
        ctx.ApplyOperation(tool, Operation, TargetBodies);
    }
}

[Feature("cone", "Cone", Category = "Create", Icon = "cone", Order = 66, Description = "Cone or truncated cone, solid or hollow (a wall the same thickness square to its slanted side all the way, with more walls inside it if wanted).")]
public sealed class ConeFeature : HollowPrimitiveFeature
{
    [Prop("Base Diameter", Subtype = PropSubtype.Distance)] public Expr BaseDiameter { get; set; } = "30 mm";
    [Prop("Top Diameter", Subtype = PropSubtype.Distance)] public Expr TopDiameter { get; set; } = "0 mm";
    [Prop("Height", Subtype = PropSubtype.Distance)] public Expr Height { get; set; } = "30 mm";

    public override void Evaluate(EvalContext ctx)
    {
        var f = Placement(ctx);
        double r1 = ctx.Length(BaseDiameter) / 2, r2 = ctx.Length(TopDiameter) / 2, h = ctx.Length(Height);
        if (r1 < 0 || r2 < 0 || (r1 == 0 && r2 == 0) || h <= 0) throw new FeatureException("Cone needs a positive height and at least one non-zero diameter.");
        // The side, and every surface a depth in from it square to it.
        NamedSurface Side(string name, double depth) { var c = new ConeGeometry.Outline(r1, r2, h); return ToolNames.Round(name, f, z => c.Radius(depth, z), 1 / c.PerDepth); }
        if (!Hollow)
        {
            var tool = ctx.Kernel.Cone(f, r1, r2, h);
            ctx.Tool = ToolNames.BySurface(Id, tool, WallNames.Ends("", f, new(0, h, 0, 0), false).Append(Side("side", 0)).ToList());
            ctx.ApplyOperation(tool, Operation, TargetBodies);
            return;
        }
        var (wall, end, inner) = HollowInputs(ctx);
        var cone = new ConeGeometry.Outline(r1, r2, h);
        var walls = ConeGeometry.Plan(cone, wall, Ends, end, inner);
        InnerWallList.Apply(ctx, walls.Select(x => ConeGeometry.Build(ctx.Kernel, f, cone, x)).ToList(), Operation, TargetBodies, walls.Select((x, i) =>
            (IReadOnlyList<NamedSurface>)WallNames.Ends(WallNames.Of(i), f, x.Span, false)
                .Append(Side(WallNames.Of(i) + "side", x.Out)).Append(Side(WallNames.Of(i) + "in:side", x.In)).ToList()).ToList());
    }
}

public enum HoleType { Simple, Counterbore, Countersink }
public enum HoleExtent { Distance, ThroughAll }

/// <summary>Drilled hole(s) at sketch points or a picked point on a face (Fusion Hole, shortcut H).</summary>
[Feature("hole", "Hole", Category = "Create", Icon = "hole", Order = 50, Shortcut = "H", Description = "Simple, counterbore or countersink holes at points.")]
public sealed partial class HoleFeature : Feature
{
    [Prop("Points", Subtype = PropSubtype.PointSelection, Order = -50)] public List<SketchPointRef> Points { get; set; } = new();
    /// <summary>Alternative to <see cref="Points"/>: every standalone point of this sketch (id or name) gets a hole.</summary>
    [Prop("Point Sketch", Hidden = true)] public string? PointSketch { get; set; }
    /// <summary>Single placement on a face (alternative to sketch points).</summary>
    public BodyTopoRef? Face { get; set; }
    public Vec3d FacePoint { get; set; }

    public override void OnCreated(Document doc)
    {
        base.OnCreated(doc);
        foreach (var p in Points) doc.HiddenItems.Add(p.SketchId);
        if (!string.IsNullOrEmpty(PointSketch))
        {
            var sk = doc.FindFeature(PointSketch) ?? doc.Features.FirstOrDefault(f => string.Equals(f.Name, PointSketch, StringComparison.OrdinalIgnoreCase));
            if (sk != null) doc.HiddenItems.Add(sk.Id);
        }
    }

    [Prop("Hole Type")] public HoleType Type { get; set; } = HoleType.Simple;
    [Prop("Extent")] public HoleExtent Extent { get; set; } = HoleExtent.Distance;
    [Prop("Diameter", Subtype = PropSubtype.Distance, ShowIf = "Tap=Simple")] public Expr Diameter { get; set; } = "6 mm";
    [Prop("Depth", Subtype = PropSubtype.Distance, ShowIf = "Extent=Distance")] public Expr Depth { get; set; } = "10 mm";
    [Prop("Drill Point Angle", Subtype = PropSubtype.Angle, ShowIf = "Extent=Distance")] public Expr TipAngle { get; set; } = "118 deg";
    [Prop("Flat Bottom", ShowIf = "Extent=Distance")] public bool FlatBottom { get; set; }
    [Prop("Counterbore Diameter", Subtype = PropSubtype.Distance, ShowIf = "Type=Counterbore")] public Expr CounterboreDiameter { get; set; } = "11 mm";
    [Prop("Counterbore Depth", Subtype = PropSubtype.Distance, ShowIf = "Type=Counterbore")] public Expr CounterboreDepth { get; set; } = "6 mm";
    [Prop("Countersink Diameter", Subtype = PropSubtype.Distance, ShowIf = "Type=Countersink")] public Expr CountersinkDiameter { get; set; } = "12 mm";
    [Prop("Countersink Angle", Subtype = PropSubtype.Angle, ShowIf = "Type=Countersink")] public Expr CountersinkAngle { get; set; } = "90 deg";
    [Prop("Flip Direction")] public bool Flip { get; set; }
    [Prop("Bodies", Subtype = PropSubtype.BodySelection)] public List<string> TargetBodies { get; set; } = new();

    public override string? MissingInput() => Points.Count == 0 && Face == null && string.IsNullOrEmpty(PointSketch) ? "Select sketch points or a face position." : null;

    public override bool InitFromSelection(Selection selection, EvalState state, Document doc)
    {
        Points = selection.OfKind(SelKind.SketchPoint).Select(s => new SketchPointRef(s.Key, s.Index)).ToList();
        return Points.Count > 0;
    }

    public override void Evaluate(EvalContext ctx)
    {
        // Each placement is a hole centre on the surface (world) and the drilling direction: into the material, i.e.
        // against the sketch plane's or face's normal.
        // Each with a name that lasts: its sketch point's number (v196), so that a hole more or less leaves the others theirs.
        var placements = new List<(Vec3d Origin, Vec3d Dir, string Name)>();
        if (!string.IsNullOrEmpty(PointSketch))
        {
            var skf = ctx.Doc.FindFeature(PointSketch) ?? ctx.Doc.Features.FirstOrDefault(f => string.Equals(f.Name, PointSketch, StringComparison.OrdinalIgnoreCase));
            // Also a named sketch published by a feature (a KiCad board's "Mounting Holes").
            var skId = skf?.Id ?? (DerivedReferences.Resolve(ctx.State, ctx.Doc, PointSketch) is { } dk && ctx.State.Sketches.ContainsKey(dk) ? dk : null)
                       ?? throw new FeatureException($"No sketch '{PointSketch}'.");
            var sk = ctx.Sketch(skId);
            // Standalone = not a point of any curve, and not projected reference geometry (such as the sketch origin).
            var used = sk.Model.Curves.SelectMany(c => c.PointIds).ToHashSet();
            foreach (var pt in sk.Model.Points.Where(p => !used.Contains(p.Id) && !p.IsReference))
                placements.Add((sk.Frame.PointAt(pt.Position), -sk.Frame.ZDir, $"{skId}.{pt.Id}"));
            if (placements.Count == 0) throw new FeatureException($"{skf?.Name ?? PointSketch} has no standalone points.");
        }
        foreach (var p in Points)
        {
            var sk = ctx.Sketch(p.SketchId);
            if (!sk.Model.Exists(p.PointId)) throw new FeatureException("A hole centre point was deleted.");
            placements.Add((sk.Frame.PointAt(sk.Model.Point(p.PointId).Position), -sk.Frame.ZDir, $"{p.SketchId}.{p.PointId}"));
        }
        if (Face != null)
        {
            var frame = ctx.FacePlane(Face.BodyKey, Face.Topo);
            // The picked point is snapped onto the face's current plane, so it follows the face if it moves.
            placements.Add((frame.Plane.Project(FacePoint), -frame.ZDir, "face"));
        }
        // A tapped (threaded) hole takes its drill size from the thread table instead of Diameter.
        var d = TapDiameter() ?? ctx.Length(Diameter, "Diameter");
        if (d <= 0) throw new FeatureException("Hole diameter must be positive.");
        // Through all: one depth for every hole, deep enough that each, drilled from its own centre, passes every body
        // (at least 1 mm).
        var depth = Extent == HoleExtent.ThroughAll
            ? placements.Max(p => Math.Max(1, ctx.ThroughAllSpan(p.Origin, Flip ? -p.Dir : p.Dir).Far))
            : ctx.Length(Depth, "Depth");
        if (depth <= 0) throw new FeatureException("Hole depth must be positive.");

        // Half cross-section in (radius, depth) coordinates, revolved about the hole axis.
        // Depth is measured into the material from the surface (mm). The outline starts 1 mm above the surface (depth
        // -1) so the cut breaks cleanly through the top face instead of leaving a zero-thickness skin; it runs out
        // along the top, down the wall (via the counterbore step or countersink cone), across the bottom (flat or
        // drill-point cone) and closes back up the axis.
        var r = d / 2;
        var pts = new List<Vec2d> { new(0, -1) };
        double top = -1;
        if (Type == HoleType.Counterbore)
        {
            var cr = ctx.Length(CounterboreDiameter) / 2; var cd = ctx.Length(CounterboreDepth);
            if (cr <= r) throw new FeatureException("Counterbore diameter must exceed the hole diameter.");
            pts.Add(new(cr, top)); pts.Add(new(cr, cd)); pts.Add(new(r, cd));
        }
        else if (Type == HoleType.Countersink)
        {
            var sr = ctx.Length(CountersinkDiameter) / 2; var sa = ctx.Angle(CountersinkAngle);
            if (sr <= r) throw new FeatureException("Countersink diameter must exceed the hole diameter.");
            // sa is the included cone angle (90° typical), so the radius shrinks by tan(sa/2) per mm of depth. The cone
            // is continued up to depth -1, where its radius is sr + tan(sa/2).
            var sinkDepth = (sr - r) / Math.Tan(sa / 2);
            pts.Add(new(sr + Math.Tan(sa / 2) * 1, top)); pts.Add(new(r, sinkDepth));
        }
        else pts.Add(new(r, top));
        if (Extent == HoleExtent.Distance && !FlatBottom)
        {
            // Drill point cone below the full-diameter depth (Depth does not include the tip); 118° is the standard
            // twist-drill point angle.
            var tip = r / Math.Tan(ctx.Angle(TipAngle) / 2);
            pts.Add(new(r, depth)); pts.Add(new(0, depth + tip));
        }
        else { pts.Add(new(r, depth)); pts.Add(new(0, depth)); }

        var segs = new List<Curve2d>();
        for (int i = 0; i < pts.Count; i++) segs.Add(new LineSeg2d(pts[i], pts[(i + 1) % pts.Count]));
        var region = new Region2d(new Loop2d(segs)).Normalized();

        // One revolved cutter per placement, all cut in one boolean as a compound. The profile frame puts the section's
        // x (radius) along an arbitrary perpendicular and its y (depth) along the drilling direction.
        var tools = new List<Shape>();
        var names = new List<NamedSurface>();
        foreach (var (origin, dir0, hole) in placements)
        {
            var dir = Flip ? -dir0 : dir0;
            var radial = dir.AnyPerpendicular();
            var frame = new Frame3d(origin, radial, dir);
            var profile = new PlanarProfile(frame, region);
            tools.Add(ctx.Kernel.Revolve(profile, new Axis3d(origin, dir), MathX.TwoPi));
            Surfaces(names, hole, new Frame3d(origin, radial, Vec3d.Cross(dir, radial)), pts, r);
        }
        var tool = tools.Count == 1 ? tools[0] : ctx.Kernel.Compound(tools);
        ctx.Tool = ToolNames.BySurface(Id, tool, names);
        var cut = ctx.ApplyOperation(tool, FeatureOperation.Cut, TargetBodies);
        ApplyTapping(ctx, cut, placements.Select(p => (p.Origin, Flip ? -p.Dir : p.Dir)).ToList(), d);
    }

    /// <summary>
    /// The surfaces one hole leaves, named by what they are, so that they keep their names when the hole's type is
    /// changed: "bore" (the drilled wall), "bottom" (flat or the drill's point), "head" (a counterbore's wall or a
    /// countersink's cone), "step" (a counterbore's floor).
    /// </summary>
    /// <param name="f">At the hole's centre, its Z axis into the material.</param>
    /// <param name="pts">The outline as (radius, depth), from the axis above the surface round to the axis at the bottom.</param>
    private static void Surfaces(List<NamedSurface> list, string hole, Frame3d f, List<Vec2d> pts, double r)
    {
        // (The outline's first piece, the cutter's top above the surface, leaves nothing; its last is the axis.)
        for (int i = 1; i + 1 < pts.Count; i++)
        {
            Vec2d a = pts[i], b = pts[i + 1];
            bool flat = a.Y == b.Y;
            string what = i == pts.Count - 2 ? "bottom" : i == pts.Count - 3 ? "bore" : flat ? "step" : "head";
            if (flat)
            {
                // (Within the hole: the next hole's floor lies in the same plane.)
                var level = ToolNames.Level("", f, a.Y);
                double wide = Math.Max(a.X, b.X);
                list.Add(new NamedSurface($"{hole}:{what}", true, p => Math.Max(level.Away(p), (p - f.Origin - f.ZDir * Vec3d.Dot(p - f.Origin, f.ZDir)).Length - wide)));
                continue;
            }
            double slope = (b.X - a.X) / (b.Y - a.Y);
            // (Held to the piece's own depth as well: a bore and the one below it can be one cylinder's radius apart.)
            var round = ToolNames.Round("", f, z => a.X + slope * (z - a.Y), 1 / Math.Sqrt(1 + slope * slope));
            list.Add(new NamedSurface($"{hole}:{what}", false, p =>
            {
                double z = Vec3d.Dot(p - f.Origin, f.ZDir);
                return Math.Max(round.Away(p), Math.Max(a.Y - z, z - b.Y));
            }));
        }
    }
}
