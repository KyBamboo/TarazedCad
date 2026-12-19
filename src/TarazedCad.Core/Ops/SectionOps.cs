using TarazedCad.Core.Data;
using TarazedCad.Core.Eval;
using TarazedCad.Core.Features;
using TarazedCad.Core.Rna;
using TarazedCad.Core.Session;
using TarazedCad.Mathematics;

namespace TarazedCad.Core.Ops;

[Operator("inspect.section", "Section Analysis", Description = "Cut the view open along a plane: an origin plane, a selected planar face or a construction plane. Drag the offset in the viewport's section bar; renders show the cut too (Render Settings → Section Cut).", Icon = "section", Flags = OpFlags.Register)]
public sealed class SectionAnalysisOp : Operator
{
    [Prop("Enabled")] public bool Enabled { get; set; } = true;
    [Prop("Plane", Description = "XY, XZ, YZ, or empty to use the selected face/plane (else keep the current plane).")] public string Plane { get; set; } = "";
    [Prop("Offset", Subtype = PropSubtype.Distance, Min = -1e6, Max = 1e6, Description = "Distance of the cut from the base plane along its normal; default: through the middle of the model.")] public double? Offset { get; set; }
    [Prop("Flip")] public bool? Flip { get; set; }
    [Prop("Caps", Description = "Fill the cut faces.")] public bool? Caps { get; set; }

    // The section is a view setting stored in the document (so it is saved with the design), not a timeline feature:
    // it cuts what is shown and rendered but never the bodies themselves. A newly chosen plane resets Flip and puts
    // the cut through the middle of the visible model unless an offset is given.
    public override OpStatus Execute(OpContext ctx)
    {
        var sec = ctx.Doc.Section;
        if (!Enabled)
        {
            sec.Enabled = false;
            ctx.Session.Ui?.Redraw();
            return OpStatus.Finished;
        }
        var s = ctx.Session;
        var ec = new EvalContext(s.Kernel, ctx.Doc, s.State, new RemoveFeature(), s.Result?.Parameters ?? ParameterTable.Build(ctx.Doc), s.Evaluator.Tessellation);
        bool newPlane = false;
        double? defaultOffset = null;
        if (!string.IsNullOrWhiteSpace(Plane))
        {
            var p = Plane.Trim().ToUpperInvariant();
            if (p is not ("XY" or "XZ" or "YZ")) return Fail(ctx, $"Unknown plane '{Plane}' (XY, XZ or YZ; select a face or construction plane for others).");
            sec.Plane = p; newPlane = true;
        }
        else if (FromSelection(ctx, ec, sec, out defaultOffset)) newPlane = true;
        else if (!sec.Enabled) newPlane = true; // first use: the current (default XZ) plane through the model's middle
        if (Flip is { } f) sec.Flip = f;
        else if (newPlane) sec.Flip = false;
        if (Caps is { } c) sec.Caps = c;
        if (Offset is { } o) sec.Offset = o;
        else if (newPlane) sec.Offset = defaultOffset ?? MiddleOffset(ctx, ec, sec);
        sec.Enabled = true;
        ctx.Session.Ui?.Redraw();
        return OpStatus.Finished;
    }

    /// <summary>Range of the visible model along the base normal of <paramref name="sec"/> (relative to its origin).</summary>
    public static (double Min, double Max) Extent(CadSession s, SectionSetting sec)
    {
        var ec = new EvalContext(s.Kernel, s.Doc, s.State, new RemoveFeature(), s.Result?.Parameters ?? ParameterTable.Build(s.Doc), s.Evaluator.Tessellation);
        return Extent(s, ec, sec);
    }

    private static (double Min, double Max) Extent(CadSession s, EvalContext ec, SectionSetting sec)
    {
        // Project the 8 corners of every visible body's world bounding box onto the plane normal (signed distance from
        // the base origin, mm) and keep the extremes. With nothing visible, ±50 mm.
        var n = sec.BaseNormal; var o = sec.BaseOrigin;
        double lo = double.PositiveInfinity, hi = double.NegativeInfinity;
        foreach (var b in s.State.Bodies.Where(b => ExportOp.BodyIsVisible(s.Doc, b)))
        {
            var box = ec.WorldBounds(b);
            if (box.IsEmpty) continue;
            for (int i = 0; i < 8; i++)
            {
                var corner = new Vec3d((i & 1) != 0 ? box.Max.X : box.Min.X, (i & 2) != 0 ? box.Max.Y : box.Min.Y, (i & 4) != 0 ? box.Max.Z : box.Min.Z);
                double d = Vec3d.Dot(corner - o, n);
                lo = Math.Min(lo, d); hi = Math.Max(hi, d);
            }
        }
        return double.IsFinite(lo) ? (lo, hi) : (-50, 50);
    }

    private static double MiddleOffset(OpContext ctx, EvalContext ec, SectionSetting sec)
    {
        var (lo, hi) = Extent(ctx.Session, ec, sec);
        return (lo + hi) / 2;
    }

    /// <summary>Uses a selected planar face, origin plane or construction plane as the base plane.</summary>
    private static bool FromSelection(OpContext ctx, EvalContext ec, SectionSetting sec, out double? offset)
    {
        offset = null;
        foreach (var item in ctx.Selection.Items)
        {
            if (item.Kind == SelKind.OriginPlane && item.Key is "XY" or "XZ" or "YZ") { sec.Plane = item.Key; offset = 0; return true; }
            if (item.Kind == SelKind.ConstructionPlane && ctx.Session.State.Construction.TryGetValue(item.Key, out var cg))
            {
                sec.Plane = "Custom"; sec.Origin = cg.Plane.Origin; sec.Normal = cg.Plane.ZDir; offset = 0;
                return true;
            }
            if (item.Kind == SelKind.Face && ctx.Session.State.Body(item.Key) is { } body && item.Index >= 0)
            {
                var mesh = body.Mesh(ctx.Session.Kernel, ctx.Session.Evaluator.Tessellation);
                if (item.Index >= mesh.Faces.Count) continue;
                // Face normal and centroid from component to world coordinates (component placements are rigid,
                // so transforming the normal as a direction is enough).
                var world = ec.ComponentToWorld(body.ComponentId);
                var n = world.TransformVector(mesh.FaceNormal(item.Index)).Normalized();
                var c = world.TransformPoint(mesh.FaceCentroid(item.Index));
                if (n.IsZero()) continue;
                sec.Plane = "Custom"; sec.Origin = c; sec.Normal = n;
                // Start a quarter of the way into the body behind the face so the cut shows something at once.
                // depth = how far the body reaches behind the face (most negative distance along the outward normal);
                // a quarter of it is the starting offset.
                var box = ec.WorldBounds(body);
                double depth = 0;
                for (int i = 0; i < 8; i++)
                {
                    var corner = new Vec3d((i & 1) != 0 ? box.Max.X : box.Min.X, (i & 2) != 0 ? box.Max.Y : box.Min.Y, (i & 4) != 0 ? box.Max.Z : box.Min.Z);
                    depth = Math.Min(depth, Vec3d.Dot(corner - c, n));
                }
                offset = depth * 0.25;
                return true;
            }
        }
        return false;
    }
}
