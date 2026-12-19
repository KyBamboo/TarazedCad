using System.Globalization;
using System.Text.Json.Serialization;
using TarazedCad.Core.Data;
using TarazedCad.Core.Eval;
using TarazedCad.Core.Expressions;
using TarazedCad.Core.Hardware;
using TarazedCad.Core.Rna;
using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace TarazedCad.Core.Features;

public enum CutoutType { SmaDHole, SmaRound, NFlange4Hole, NDHole, TncDHole, DSub, Mil38999JamNut, Mil38999SquareFlange }

/// <summary>Front: the connector flange is on the outer face of the panel; Rear: behind it (its mating end comes through).</summary>
public enum CutoutMount { Front, Rear }

/// <summary>
/// Panel cutout dimensions and 2D outlines (mm, centred on the connector axis; X right, Y up seen from outside; D-hole
/// flats and the wide side of a D-sub face +Y).
/// </summary>
public static class CutoutGeometry
{
    private const double In = 25.4;

    // D-sub (MIL-DTL-24308 shells 1–5): width × height of the trapezoid and mounting-hole spacing, front and rear panel
    // mounting: HARTING D-Sub catalogue page 517 "panel cut-outs" (a, b, c; fetched 2026-11). Hole spacing uses the exact
    // basic values 0.984/1.312/1.852/2.500/2.406 in from the EDAC and Spectrum Control cutout tables. Sides at 10° (the
    // D-sub shell taper). Mounting holes Ø3.18 (0.125 in) and corner radius 1.57 mm (0.062 in) follow Glenair's
    // HiPer-D (D-sub compatible) cutout drawing callouts — corner radius is an interpretation of that drawing.
    public static readonly (string Name, double FrontW, double FrontH, double RearW, double RearH, double Spacing)[] DSub =
    {
        ("E (DE-9)", 20.5, 11.4, 22.2, 12.3, 0.984 * In), ("A (DA-15)", 28.8, 11.4, 30.5, 12.3, 1.312 * In),
        ("B (DB-25)", 42.5, 11.4, 44.3, 12.3, 1.852 * In), ("C (DC-37)", 59.1, 11.4, 60.7, 12.3, 2.500 * In),
        ("D (DD-50)", 56.3, 14.1, 58.3, 15.1, 2.406 * In),
    };
    public const double DSubHole = 0.125 * In, DSubCorner = 0.062 * In, DSubAngle = 10 * Math.PI / 180;

    // MIL-DTL-38999 Series III (Glenair 233-105-00 "Table IV", fetched 2026-11; inches). Jam-nut receptacle D-hole: AA Ø
    // and BB (flat to the opposite side), mid tolerance. Square-flange (wall mount) receptacle: 4 holes Ø P (mid) on the
    // C basic square; centre hole M Ø min for rear (back-panel) mounting — it clears the coupling thread — and N Ø min for
    // front mounting.
    public static readonly (string Shell, double AA, double BB, double C, double P, double M, double N)[] Mil38999 =
    {
        ("9", 0.698, 0.656, 0.719, 0.128, 0.656, 0.516), ("11", 0.830, 0.770, 0.812, 0.128, 0.796, 0.625),
        ("13", 1.015, 0.949, 0.906, 0.128, 0.922, 0.750), ("15", 1.140, 1.084, 0.969, 0.128, 1.047, 0.906),
        ("17", 1.265, 1.209, 1.062, 0.128, 1.219, 1.016), ("19", 1.390, 1.334, 1.156, 0.128, 1.297, 1.141),
        ("21", 1.515, 1.459, 1.250, 0.128, 1.422, 1.266), ("23", 1.640, 1.584, 1.375, 0.154, 1.547, 1.375),
        ("25", 1.765, 1.709, 1.500, 0.150, 1.672, 1.484),
    };

    /// <summary>Shell size names for a type (empty for single-size connectors).</summary>
    public static IReadOnlyList<string> Shells(CutoutType t) => t switch
    {
        CutoutType.DSub => DSub.Select(d => d.Name).ToList(),
        CutoutType.Mil38999JamNut or CutoutType.Mil38999SquareFlange => Mil38999.Select(m => m.Shell).ToList(),
        _ => Array.Empty<string>(),
    };

    public static int ShellIndex(CutoutType t, string? shell)
    {
        var list = Shells(t);
        if (list.Count == 0) return -1;
        var s = (shell ?? "").Trim();
        for (int i = 0; i < list.Count; i++)
            if (string.Equals(list[i], s, StringComparison.OrdinalIgnoreCase)) return i;
        if (t == CutoutType.DSub)
            for (int i = 0; i < list.Count; i++)
            {
                var name = list[i];
                if (s.Length > 0 && (string.Equals(name[..1], s, StringComparison.OrdinalIgnoreCase) || name.Contains(s, StringComparison.OrdinalIgnoreCase))) return i;
            }
        return -1;
    }

    /// <summary>Regions to cut (main opening plus mounting holes) and a one-line description with the source.</summary>
    public static (List<Region2d> Regions, string Description) Outline(CutoutType type, string? shell, CutoutMount mount)
    {
        var regions = new List<Region2d>();
        string desc;
        Region2d Circle(double x, double y, double d) => new(Loop2d.Circle(new Vec2d(x, y), d / 2));
        switch (type)
        {
            case CutoutType.SmaDHole:
                // Samtec SMA-J-C-X-ST-BH1 recommended panel cutout: Ø6.60, 6.10 across the flat (flat 2.80 from the centre).
                regions.Add(DHole(6.60, 2.80));
                desc = "SMA bulkhead D-hole Ø6.60, flat 6.10 across (2.80 from centre) — Samtec SMA BH1 drawing.";
                break;
            case CutoutType.SmaRound:
                regions.Add(Circle(0, 0, 6.60));
                desc = "SMA bulkhead round hole Ø6.60 — Samtec SMA BH1 drawing (6.5–6.6 per common guides).";
                break;
            case CutoutType.NFlange4Hole:
                // Amphenol 82-97 (N panel jack, 1.00 in square flange): Ø.656 opening, 4 × Ø.125 on .718 square.
                regions.Add(Circle(0, 0, 0.656 * In));
                foreach (var (x, y) in Corners(0.718 * In)) regions.Add(Circle(x, y, 0.125 * In));
                desc = "N 4-hole flange: Ø16.66 opening, 4 × Ø3.18 on 18.24 square — Amphenol 82-97 drawing.";
                break;
            case CutoutType.NDHole:
                regions.Add(DHole(16.0, 7.3));
                desc = "N jam-nut bulkhead D-hole Ø16.0, flat 7.3 from centre (5/8-24 thread) — estimate, check the connector drawing.";
                break;
            case CutoutType.TncDHole:
                regions.Add(DHole(11.2, 4.8));
                desc = "TNC bulkhead D-hole Ø11.2, flat 4.8 from centre (7/16-28 thread), panel 2–5 mm — JAE TNCK001D37 drawing.";
                break;
            case CutoutType.DSub:
                {
                    var i = ShellIndex(type, shell);
                    if (i < 0) throw new FeatureException($"Unknown D-sub shell '{shell}'. Shells: {string.Join(", ", Shells(type))}.");
                    var d = DSub[i];
                    // Trapezoid w wide at the top (+Y) and narrower at the bottom by h·tan(10°) on each side.
                    double w = mount == CutoutMount.Front ? d.FrontW : d.RearW, h = mount == CutoutMount.Front ? d.FrontH : d.RearH;
                    double bw = w - 2 * h * Math.Tan(DSubAngle);
                    regions.Add(new Region2d(RoundedPolygon(new List<Vec2d> { new(-bw / 2, -h / 2), new(bw / 2, -h / 2), new(w / 2, h / 2), new(-w / 2, h / 2) }, DSubCorner)));
                    regions.Add(Circle(-d.Spacing / 2, 0, DSubHole)); regions.Add(Circle(d.Spacing / 2, 0, DSubHole));
                    desc = $"D-sub shell {d.Name}, {mount.ToString().ToLowerInvariant()} mount: {w:0.0} × {h:0.0} with 10° sides, 2 × Ø3.18 on {d.Spacing:0.00} — HARTING D-Sub panel cut-outs.";
                    break;
                }
            case CutoutType.Mil38999JamNut:
                {
                    var i = ShellIndex(type, shell);
                    if (i < 0) throw new FeatureException($"Unknown MIL-DTL-38999 shell '{shell}'.");
                    var m = Mil38999[i];
                    // BB is measured from the flat to the far side of the circle, so the flat sits BB − AA/2 from the
                    // centre.
                    regions.Add(DHole(m.AA * In, (m.BB - m.AA / 2) * In));
                    desc = $"MIL-DTL-38999 III shell {m.Shell} jam nut: Ø{m.AA * In:0.00}, {m.BB * In:0.00} across the flat — Glenair 233-105 Table IV.";
                    break;
                }
            default:
                {
                    var i = ShellIndex(type, shell);
                    if (i < 0) throw new FeatureException($"Unknown MIL-DTL-38999 shell '{shell}'.");
                    var m = Mil38999[i];
                    var center = (mount == CutoutMount.Rear ? m.M : m.N) * In;
                    regions.Add(Circle(0, 0, center));
                    foreach (var (x, y) in Corners(m.C * In)) regions.Add(Circle(x, y, m.P * In));
                    desc = $"MIL-DTL-38999 III shell {m.Shell} square flange, {mount.ToString().ToLowerInvariant()} mount: Ø{center:0.00}, 4 × Ø{m.P * In:0.00} on {m.C * In:0.00} square — Glenair 233-105 Table IV.";
                    break;
                }
        }
        return (regions.Select(r => r.Normalized()).ToList(), desc);
    }

    private static IEnumerable<(double X, double Y)> Corners(double spacing) =>
        new[] { (spacing / 2, spacing / 2), (-spacing / 2, spacing / 2), (-spacing / 2, -spacing / 2), (spacing / 2, -spacing / 2) };

    /// <summary>Circle of diameter <paramref name="dia"/> with a flat at <paramref name="flat"/> from the centre on the +Y side.</summary>
    public static Region2d DHole(double dia, double flat)
    {
        double r = dia / 2;
        if (!(flat > 0 && flat < r)) throw new FeatureException("The D-hole flat must lie inside the circle.");
        // The flat's ends are (±c, flat), at angles a0 and π − a0. The loop is the counter-clockwise arc from the left
        // end (π − a0) round the bottom to the right end (2π + a0, sweep π + 2·a0), then the flat back to the start.
        double c = Math.Sqrt(r * r - flat * flat), a0 = Math.Asin(flat / r);
        return new Region2d(new Loop2d(new ArcSeg2d(Vec2d.Zero, r, Math.PI - a0, Math.PI + 2 * a0), new LineSeg2d(new Vec2d(c, flat), new Vec2d(-c, flat))));
    }

    /// <summary>Convex counter-clockwise polygon with every corner rounded to radius <paramref name="r"/>.</summary>
    public static Loop2d RoundedPolygon(IReadOnlyList<Vec2d> pts, double r)
    {
        int n = pts.Count;
        var t1 = new Vec2d[n]; var t2 = new Vec2d[n]; var arcs = new ArcSeg2d[n];
        for (int i = 0; i < n; i++)
        {
            var v = pts[i];
            // Corner fillet: θ = interior angle between the two edges at v. The arc touches each edge r / tan(θ/2) from
            // the corner, and its centre lies on the angle bisector r / sin(θ/2) from it.
            var u1 = (pts[(i - 1 + n) % n] - v).Normalized(); var u2 = (pts[(i + 1) % n] - v).Normalized();
            double theta = Math.Acos(Math.Clamp(Vec2d.Dot(u1, u2), -1, 1));
            double t = r / Math.Tan(theta / 2);
            t1[i] = v + u1 * t; t2[i] = v + u2 * t;
            var c = v + (u1 + u2).Normalized() * (r / Math.Sin(theta / 2));
            double s0 = Math.Atan2(t1[i].Y - c.Y, t1[i].X - c.X), s1 = Math.Atan2(t2[i].Y - c.Y, t2[i].X - c.X);
            // Counter-clockwise from the incoming tangent point to the outgoing one (correct for a CCW convex polygon).
            double sweep = s1 - s0;
            while (sweep <= 0) sweep += MathX.TwoPi;
            arcs[i] = new ArcSeg2d(c, r, s0, sweep);
        }
        var segs = new List<Curve2d>();
        for (int i = 0; i < n; i++)
        {
            segs.Add(arcs[i]);
            segs.Add(new LineSeg2d(t2[i], t1[(i + 1) % n]));
        }
        return new Loop2d(segs);
    }
}

/// <summary>
/// Standard connector cutout in a planar face (SMA, N, TNC, D-sub shells 1–5, MIL-DTL-38999 Series III), positioned
/// parametrically in the face (X right / Y up seen from outside, origin = projection of the world origin) or at sketch
/// points, with a rotation about the face normal.
/// </summary>
[Feature("panel_cutout", "Panel Cutout", Category = "Create", Icon = "cutout", Order = 55, Description = "Cut a standard connector cutout (SMA, N, TNC, D-sub, MIL-DTL-38999) with its mounting holes into a panel face.")]
public sealed class PanelCutoutFeature : Feature, IPropChoices, IDialogNote
{
    private CutoutType _type = CutoutType.SmaDHole;

    [Prop("Face", Subtype = PropSubtype.TopoSelection, Order = -50, Description = "Planar panel face(s).")] public List<BodyTopoRef> Faces { get; set; } = new();
    [Prop("Points", Subtype = PropSubtype.PointSelection, Order = -49, Description = "Alternatively sketch points: a cutout at each, cut along the sketch normal.")]
    public List<SketchPointRef> Points { get; set; } = new();
    [Prop("Connector", Order = -40)]
    public CutoutType Type
    {
        // Switching type keeps the shell when it is valid for the new type, otherwise picks the first shell size.
        get => _type;
        set { _type = value; if (CutoutGeometry.Shells(value) is { Count: > 0 } s && CutoutGeometry.ShellIndex(value, Shell) < 0) Shell = s[0]; }
    }
    [Prop("Shell Size", Order = -39, ShowIf = "Type=DSub|Mil38999JamNut|Mil38999SquareFlange")] public string Shell { get; set; } = "";
    [Prop("Mount", Order = -38, ShowIf = "Type=DSub|Mil38999SquareFlange")] public CutoutMount Mount { get; set; } = CutoutMount.Front;
    [Prop("Align to Axis", Order = -37, Description = "Centre the cutout where an axis meets the face, e.g. a KiCad connector reference (J1); Position X/Y then offset from it.")]
    public bool AlignToAxis { get; set; }
    [Prop("Axis", Subtype = PropSubtype.AxisSelection, Order = -36, ShowIf = "AlignToAxis")] public AxisRef Axis { get; set; } = AxisRef.Z;
    [Prop("Position X", Subtype = PropSubtype.Distance, Description = "On the face: right when looking at it.")] public Expr X { get; set; } = "0 mm";
    [Prop("Position Y", Subtype = PropSubtype.Distance, Description = "On the face: up when looking at it.")] public Expr Y { get; set; } = "0 mm";
    [Prop("Rotation", Subtype = PropSubtype.Angle)] public Expr Rotation { get; set; } = "0 deg";
    [Prop("Through All")] public bool ThroughAll { get; set; } = true;
    [Prop("Depth", Subtype = PropSubtype.Distance, ShowIf = "!ThroughAll")] public Expr Depth { get; set; } = "2 mm";

    public override string? MissingInput() => Faces.Count == 0 && Points.Count == 0 ? "Select a planar face (or sketch points)." : null;

    public override bool InitFromSelection(Selection selection, EvalState state, Document doc)
    {
        Faces = selection.OfKind(SelKind.Face).Where(s => s.Topo != null).Select(s => new BodyTopoRef(s.Key, s.Topo!.Value)).ToList();
        Points = selection.OfKind(SelKind.SketchPoint).Select(s => new SketchPointRef(s.Key, s.Index)).ToList();
        if (Faces.FirstOrDefault() is { } f && !f.Topo.HintDir.IsZero() && state.Body(f.BodyKey) is { } b)
        {
            // Start at the centre of the picked face.
            // The face where the evaluation shows it: joint placements included.
            var w = EvalContext.ComponentToWorld(doc, state, b.ComponentId);
            var frame = FacePlacement.FaceFrame(w.TransformPoint(f.Topo.Hint), w.TransformNormal(f.Topo.HintDir).Normalized());
            var uv = frame.ToLocal(w.TransformPoint(f.Topo.Hint));
            X = new Expr(Math.Round(uv.X, 4).ToString(CultureInfo.InvariantCulture) + " mm", X.ParamName);
            Y = new Expr(Math.Round(uv.Y, 4).ToString(CultureInfo.InvariantCulture) + " mm", Y.ParamName);
        }
        // A construction axis picked with the face (a connector reference): centre the cutout on it.
        if (Faces.Count > 0 && selection.OfKind(SelKind.ConstructionAxis).LastOrDefault() is { } axis)
        {
            AlignToAxis = true;
            Axis = new AxisRef { Kind = AxisRefKind.Construction, FeatureId = axis.Key };
            X = new Expr("0 mm", X.ParamName);
            Y = new Expr("0 mm", Y.ParamName);
        }
        return Faces.Count > 0 || Points.Count > 0;
    }

    public IReadOnlyList<string>? ChoicesFor(string propertyName) => propertyName == nameof(Shell) ? CutoutGeometry.Shells(Type) : null;

    [JsonIgnore]
    public string? DialogNote
    {
        get
        {
            try { return CutoutGeometry.Outline(Type, Shell, Mount).Description; }
            catch (FeatureException e) { return e.Message; }
        }
    }

    public override string Summary() => $"Panel cutout {Type}{(Shell.Length > 0 ? " " + Shell : "")}";

    public override void Evaluate(EvalContext ctx)
    {
        var (regions, _) = CutoutGeometry.Outline(Type, Shell, Mount);
        double rot = ctx.Angle(Rotation, "Rotation");
        double x = ctx.Length(X, "Position X"), y = ctx.Length(Y, "Position Y");
        double depth = ThroughAll ? 0 : ctx.Length(Depth, "Depth");
        if (!ThroughAll && depth <= 0) throw new FeatureException("Depth must be positive.");
        // Cutout frame: X turned by the rotation about the normal zd, Y = Z × X, so the frame's normal stays zd.
        Frame3d Rotated(Vec3d origin, Vec3d xd, Vec3d zd)
        {
            var xr = Vec3d.RotateAround(xd, zd, rot);
            return new Frame3d(origin, xr, Vec3d.Cross(zd, xr));
        }
        foreach (var f in Faces)
        {
            var face = FacePlacement.PlanarFace(ctx, f);
            var at = face.PointAt(x, y);
            if (AlignToAxis)
            {
                // Where the axis line pierces the face plane (line-plane intersection), in face (u, v); X/Y then offset
                // it.
                var a = ctx.ResolveAxis(Axis);
                var along = Vec3d.Dot(a.Direction, face.ZDir);
                if (Math.Abs(along) < 1e-9) throw new FeatureException("The alignment axis runs parallel to the face.");
                var uv = face.ToLocal(a.Origin + a.Direction * (Vec3d.Dot(face.Origin - a.Origin, face.ZDir) / along));
                at = face.PointAt(uv.X + x, uv.Y + y);
            }
            var frame = Rotated(at, face.XDir, face.ZDir);
            // Into the material (−normal) from just above the face; through all passes every body that way.
            var d = ThroughAll ? Math.Max(1, ctx.ThroughAllSpan(at, -face.ZDir).Far) : depth;
            var tool = ctx.Kernel.Extrude(new PlanarProfile(frame, regions), -d, 0.5);
            ctx.ApplyOperation(tool, FeatureOperation.Cut, new[] { f.BodyKey });
        }
        foreach (var p in Points)
        {
            var sk = ctx.Sketch(p.SketchId);
            if (!sk.Model.Exists(p.PointId)) throw new FeatureException("A cutout point was deleted.");
            // At sketch points there is no face to start from: through all cuts both ways from the sketch plane, a
            // depth cuts against the sketch normal. No target bodies: every body the tool touches is cut.
            var frame = Rotated(sk.Frame.PointAt(sk.Model.Point(p.PointId).Position), sk.Frame.XDir, sk.Frame.ZDir);
            Kernel.Shape tool;
            if (ThroughAll)
            {
                var (near, far) = ctx.ThroughAllSpan(frame.Origin, frame.ZDir);
                tool = ctx.Kernel.Extrude(new PlanarProfile(frame, regions), Math.Min(near, -1), Math.Max(far, 1));
            }
            else tool = ctx.Kernel.Extrude(new PlanarProfile(frame, regions), -depth, 0.5);
            ctx.ApplyOperation(tool, FeatureOperation.Cut);
        }
    }
}
