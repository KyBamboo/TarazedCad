using TarazedCad.Core.Data;
using TarazedCad.Core.Eval;
using TarazedCad.Core.Expressions;
using TarazedCad.Core.Rna;
using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Mathematics;

namespace TarazedCad.Core.Features;

public enum CoilSection { Circular, Square, TriangleExternal, TriangleInternal }

/// <summary>Helical coil / spring (Fusion Create ▸ Coil): a section swept along a helix.</summary>
[Feature("coil", "Coil", Category = "Create", Icon = "sweep", Order = 67, Description = "Helical spring or thread-like coil.")]
public sealed class CoilFeature : PrimitiveFeature
{
    [Prop("Diameter", Subtype = PropSubtype.Distance)] public Expr Diameter { get; set; } = "30 mm";
    [Prop("Revolutions", Min = 0.1)] public Expr Revolutions { get; set; } = "5";
    [Prop("Pitch", Subtype = PropSubtype.Distance)] public Expr Pitch { get; set; } = "8 mm";
    [Prop("Section")] public CoilSection Section { get; set; } = CoilSection.Circular;
    [Prop("Section Size", Subtype = PropSubtype.Distance)] public Expr SectionSize { get; set; } = "3 mm";
    [Prop("Clockwise")] public bool Clockwise { get; set; }

    public override void Evaluate(EvalContext ctx)
    {
        var f = Placement(ctx);
        double r = ctx.Length(Diameter) / 2, turns = ctx.Number(Revolutions, "Revolutions"), pitch = ctx.Length(Pitch), sz = ctx.Length(SectionSize);
        if (r <= 0 || turns <= 0 || sz <= 0) throw new FeatureException("Diameter, revolutions and section size must be positive.");
        if (Section == CoilSection.Circular && pitch > 0 && pitch < sz * 1.02) throw new FeatureException("Pitch must exceed the section size or the turns intersect.");
        if (sz >= 2 * r) throw new FeatureException("Section is larger than the coil diameter.");
        // The helix is sampled as a polyline path, 48 points per turn (7.5° steps), at least 8 segments. Angle a turns
        // about the placement's Z (negative for clockwise) while the height rises pitch per turn.
        int stepsPerTurn = 48;
        int n = Math.Max(8, (int)Math.Ceiling(turns * stepsPerTurn));
        double dir = Clockwise ? -1 : 1;
        var pts = new List<Vec3d>(n + 1);
        for (int i = 0; i <= n; i++)
        {
            var t = turns * i / (double)n;
            var a = dir * t * MathX.TwoPi;
            pts.Add(f.Origin + f.XDir * (r * Math.Cos(a)) + f.YDir * (r * Math.Sin(a)) + f.ZDir * (pitch * t));
        }
        var tangent = (pts[1] - pts[0]).Normalized();
        var radial = (pts[0] - f.Origin - f.ZDir * Vec3d.Dot(pts[0] - f.Origin, f.ZDir)).Normalized();
        // Section frame at the path start: plane normal = path tangent.
        // Section x points outwards, y = tangent × x, so x × y = tangent. Outwards is the radial direction less what
        // of it lies along the first chord: the radial direction is square to the helix, but the path is the helix's
        // chords, and the first chord leaves the helix's own direction by half a step (3.75°). With the radial
        // direction as it stands the section leaned that much against the path: a round wire came out 0.2 % thin
        // one way, which is little, but made every length of it an oval tube and not a cylinder, which is
        // several times the work for a kernel and for whatever reads the body afterwards.
        var sx = (radial - tangent * Vec3d.Dot(radial, tangent)).Normalized(); var sy = Vec3d.Cross(tangent, sx);
        var frame = new Frame3d(pts[0], sx, sy);
        // Triangles are equilateral with side sz (height sz·√3/2 ≈ 0.866·sz): External has its tip pointing outwards
        // (+x, away from the axis), Internal pointing inwards; the flat side lies on the helix line.
        Loop2d loop = Section switch
        {
            CoilSection.Circular => Loop2d.Circle(Vec2d.Zero, sz / 2),
            CoilSection.Square => Loop2d.Rectangle(new Vec2d(-sz / 2, -sz / 2), new Vec2d(sz / 2, sz / 2)),
            CoilSection.TriangleExternal => new Loop2d(new LineSeg2d(new Vec2d(0, -sz / 2), new Vec2d(sz * 0.866, 0)), new LineSeg2d(new Vec2d(sz * 0.866, 0), new Vec2d(0, sz / 2)), new LineSeg2d(new Vec2d(0, sz / 2), new Vec2d(0, -sz / 2))),
            _ => new Loop2d(new LineSeg2d(new Vec2d(0, -sz / 2), new Vec2d(0, sz / 2)), new LineSeg2d(new Vec2d(0, sz / 2), new Vec2d(-sz * 0.866, 0)), new LineSeg2d(new Vec2d(-sz * 0.866, 0), new Vec2d(0, -sz / 2))),
        };
        var profile = new PlanarProfile(frame, new Region2d(loop).Normalized());
        var tool = ctx.Kernel.Sweep(profile, new Path3d(new Polyline3d(pts)), new SweepOptions { Orientation = SweepOrientation.Perpendicular });
        ctx.ApplyOperation(tool, Operation, TargetBodies);
    }
}

/// <summary>Round tube along a path (Fusion Create ▸ Pipe).</summary>
[Feature("pipe", "Pipe", Category = "Create", Icon = "sweep", Order = 35, Description = "Solid or hollow round pipe along a path.")]
public sealed class PipeFeature : Feature
{
    [Prop("Path", Subtype = PropSubtype.PathSelection)] public PathRef Path { get; set; } = new();
    [Prop("Diameter", Subtype = PropSubtype.Distance)] public Expr Diameter { get; set; } = "6 mm";
    [Prop("Hollow")] public bool Hollow { get; set; }
    [Prop("Wall Thickness", Subtype = PropSubtype.Distance, ShowIf = "Hollow")] public Expr Wall { get; set; } = "1 mm";
    [Prop("Operation")] public FeatureOperation Operation { get; set; } = FeatureOperation.NewBody;

    public override string? MissingInput() => Path.IsEmpty ? "Select a path (sketch curves or edges)." : null;

    public override bool InitFromSelection(Selection selection, EvalState state, Document doc)
    {
        var curves = selection.OfKind(SelKind.SketchCurve).ToList();
        if (curves.Count > 0) { Path.SketchId = curves[0].Key; Path.CurveIds = curves.Where(c => c.Key == curves[0].Key).Select(c => c.Index).ToList(); }
        Path.Edges = selection.OfKind(SelKind.Edge).Where(e => e.Topo != null).Select(e => new BodyTopoRef(e.Key, e.Topo!.Value)).ToList();
        return !Path.IsEmpty;
    }

    public override void Evaluate(EvalContext ctx)
    {
        var path = SweepFeature.ResolvePath(ctx, Path);
        var d = ctx.Length(Diameter);
        if (d <= 0) throw new FeatureException("Diameter must be positive.");
        // Circle section at the path start, square to the start tangent; the sweep carries it along the path.
        var first = path.Segments[0];
        var p0 = first.Start;
        var t0 = first.DerivativeAt(0).Normalized();
        var x = t0.AnyPerpendicular();
        var frame = new Frame3d(p0, x, Vec3d.Cross(t0, x));
        var holes = new List<Loop2d>();
        if (Hollow)
        {
            var w = ctx.Length(Wall);
            if (w <= 0 || w >= d / 2) throw new FeatureException("Wall thickness must be between 0 and the radius.");
            holes.Add(Loop2d.Circle(Vec2d.Zero, d / 2 - w));
        }
        var profile = new PlanarProfile(frame, new Region2d(Loop2d.Circle(Vec2d.Zero, d / 2), holes).Normalized());
        ctx.ApplyOperation(ctx.Kernel.Sweep(profile, path, new SweepOptions()), Operation);
    }
}
