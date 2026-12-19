using TarazedCad.Core.Data;
using TarazedCad.Core.Eval;
using TarazedCad.Core.Features;
using TarazedCad.Core.Session;
using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Mathematics;
using TarazedCad.Util;

namespace TarazedCad.Core.Assemble;

public enum ExplodeLevels { One, All }

/// <summary>
/// Fusion's Auto Explode: moves components away from the assembly along its dominant axis, in disassembly order. The
/// part that stays (a grounded component, else the largest) is the base; the others are peeled off in rounds — a part
/// leaves in a round when its outline can slide out along the axis without passing through any part still in place
/// (lid screws before the lid, the lid before the board, the board before its standoffs). The axis is the one along
/// which most parts can leave (ties: the one the parts are spread along). Parts then stack outwards from the base,
/// innermost first, each clear of the parts already placed in its outline, so no two bounding boxes overlap.
/// </summary>
public static class AutoExplode
{
    /// <summary>A world triangle with its bounds (for a cheap reject before the exact test).</summary>
    private readonly record struct Tri(Vec3d A, Vec3d B, Vec3d C, Box3d Box);

    private sealed class Group
    {
        public required ComponentData Component;
        public Box3d Box;
        public readonly List<Tri> Tris = new();
        /// <summary>World bounds of each body: what slides out (a group of screws is not one big box).</summary>
        public readonly List<Box3d> Bodies = new();
        public int Round = int.MaxValue;
        public int Sign;
        public double Offset;
    }

    public static List<ExplodeStep> Compute(CadSession s, ExplodeLevels levels, IReadOnlyCollection<string>? only = null, double spacing = 0)
    {
        var doc = s.Doc;
        // A context over the current evaluated state, used only for its read helpers (meshes, component placements);
        // the RemoveFeature is a placeholder and nothing is written.
        var ctx = new EvalContext(s.Kernel, doc, s.State, new RemoveFeature(), s.Result?.Parameters ?? ParameterTable.Build(doc), s.Evaluator.Tessellation);
        var root = doc.Root.Id;
        bool HasBodies(string id) => s.State.Bodies.Any(b => AssemblySolver.IsInside(doc, b.ComponentId, id) && ExportVisible(doc, b));
        List<ComponentData> chosen = only is { Count: > 0 }
            ? doc.Components.Where(c => only.Contains(c.Id) && c.ParentId != null).ToList()
            : levels == ExplodeLevels.One
                ? doc.Components.Where(c => c.ParentId == root && HasBodies(c.Id)).ToList()
                : doc.Components.Where(c => c.ParentId != null && s.State.Bodies.Any(b => b.ComponentId == c.Id && ExportVisible(doc, b))).ToList();
        if (chosen.Count == 0) return new List<ExplodeStep>();

        // Each group carries the bodies of its subtree that are not in another chosen group.
        Group Build(ComponentData c)
        {
            var g = new Group { Component = c, Box = Box3d.Empty };
            foreach (var b in s.State.Bodies)
            {
                if (!ExportVisible(doc, b) || !AssemblySolver.IsInside(doc, b.ComponentId, c.Id)) continue;
                var owner = chosen.Where(o => AssemblySolver.IsInside(doc, b.ComponentId, o.Id)).OrderByDescending(o => Depth(doc, o.Id)).First();
                if (owner.Id != c.Id) continue;
                var bodyBox = Box3d.Empty;
                AddBody(ctx, b, g.Tris, ref bodyBox);
                if (!bodyBox.IsEmpty) { g.Bodies.Add(bodyBox); g.Box.Add(bodyBox); }
            }
            return g;
        }
        var groups = chosen.Select(Build).Where(g => !g.Box.IsEmpty).ToList();
        // Bodies outside every group (the root's, unchosen components') never move.
        var fixedTris = new List<Tri>();
        var fixedBox = Box3d.Empty;
        foreach (var b in s.State.Bodies)
            if (ExportVisible(doc, b) && !chosen.Any(o => AssemblySolver.IsInside(doc, b.ComponentId, o.Id))) AddBody(ctx, b, fixedTris, ref fixedBox);
        if (groups.Count == 0) return new List<ExplodeStep>();

        Group? baseGroup = null;
        if (fixedBox.IsEmpty)
            baseGroup = groups.Where(g => g.Component.Grounded).OrderByDescending(g => Volume(g.Box)).FirstOrDefault() ?? groups.OrderByDescending(g => Volume(g.Box)).First();
        var all = Box3d.Empty;
        foreach (var g in groups) all.Add(g.Box);
        all.Add(fixedBox);
        var centre = all.Center;
        // Contact tolerance (mm): 1 µm plus 10 ppm of the assembly size, so touching faces do not count as blocking.
        var eps = 1e-3 + 1e-5 * all.Diagonal;
        var movers = groups.Where(g => g != baseGroup).ToList();
        if (movers.Count == 0) return new List<ExplodeStep>();

        // Peel along each axis; keep the axis that frees most parts, then the one they are spread along.
        var axes = new[] { Vec3d.UnitZ, Vec3d.UnitX, Vec3d.UnitY };
        (Vec3d Axis, int Freed, double Spread, Dictionary<Group, (int Round, int Sign)> Plan)? best = null;
        foreach (var axis in axes)
        {
            var plan = Peel(movers, baseGroup, fixedTris, fixedBox, axis, centre, eps);
            int freed = plan.Values.Count(v => v.Round < int.MaxValue);
            double spread = movers.Sum(g => Math.Abs(Vec3d.Dot(g.Box.Center - centre, axis)));
            if (best == null || freed > best.Value.Freed || (freed == best.Value.Freed && spread > best.Value.Spread + 1e-6))
                best = (axis, freed, spread, plan);
        }
        var (ax, _, _, chosenPlan) = best!.Value;
        foreach (var g in movers) (g.Round, g.Sign) = chosenPlan[g];

        double extent = Vec3d.Dot(all.Size, ax);
        double gap = spacing > 0 ? spacing : Math.Max(2, 0.15 * extent);
        // Stack outwards from the base, innermost (last freed) first; a part only clears parts in its own outline.
        var placed = new List<(Box3d Box, double Offset, int Sign)>();
        var statics = new List<Box3d>();
        if (baseGroup != null) statics.Add(baseGroup.Box);
        if (!fixedBox.IsEmpty) statics.Add(fixedBox);
        foreach (var sign in new[] { 1, -1 })
        {
            var dir = ax * sign;
            var side = movers.Where(g => g.Sign == sign)
                .OrderByDescending(g => g.Round).ThenBy(g => Vec3d.Dot(g.Box.Min * 0.5 + g.Box.Max * 0.5, dir)).ToList();
            // frontier = furthest extent along dir of anything already in place that overlaps this part's outline (the
            // base, fixed bodies, parts placed on this side with their offsets); the part moves to one gap beyond it.
            foreach (var g in side)
            {
                double frontier = double.MinValue;
                foreach (var st in statics) if (Outlines(st, g.Box, ax, eps)) frontier = Math.Max(frontier, Far(st, dir));
                foreach (var (box, off, sg) in placed)
                    if (sg == sign && Outlines(box, g.Box, ax, eps)) frontier = Math.Max(frontier, Far(box, dir) + off);
                double near = Near(g.Box, dir);
                g.Offset = frontier == double.MinValue ? 0 : Math.Max(0, frontier + gap - near);
                placed.Add((g.Box, g.Offset, sign));
            }
        }

        // World moves → steps; a group inside another moved group moves relative to it.
        var steps = new List<ExplodeStep>();
        foreach (var g in movers.OrderBy(g => g.Round).ThenByDescending(g => g.Offset))
        {
            var world = g.Offset * g.Sign;
            foreach (var other in movers)
                if (other != g && AssemblySolver.IsInside(doc, g.Component.Id, other.Component.Id)) world -= other.Offset * other.Sign;
            if (Math.Abs(world) < 1e-9) continue;
            steps.Add(new ExplodeStep
            {
                Id = IdGen.New("x"), Name = g.Component.Name, Components = new List<string> { g.Component.Id },
                Direction = ax * Math.Sign(world), Distance = Math.Abs(world), Axis = ax,
            });
        }
        return steps;
    }

    private static Dictionary<Group, (int Round, int Sign)> Peel(List<Group> movers, Group? baseGroup, List<Tri> fixedTris, Box3d fixedBox,
        Vec3d axis, Vec3d centre, double eps)
    {
        // Rounds of disassembly: in each round every remaining part that can slide out one way or the other without
        // hitting another remaining part, the base or the fixed bodies is freed (both ways free: away from the centre).
        // Parts never freed (interlocked) get round int.MaxValue.
        var plan = new Dictionary<Group, (int Round, int Sign)>();
        var remaining = movers.ToList();
        int round = 0;
        while (remaining.Count > 0)
        {
            var freed = new List<(Group G, int Sign)>();
            foreach (var g in remaining)
            {
                bool Blocked(int sign)
                {
                    foreach (var body in g.Bodies)
                    {
                        var sweep = Sweep(body, axis * sign, eps);
                        foreach (var o in remaining) if (o != g && Hits(sweep, o.Box, o.Tris)) return true;
                        if (baseGroup != null && Hits(sweep, baseGroup.Box, baseGroup.Tris)) return true;
                        if (!fixedBox.IsEmpty && Hits(sweep, fixedBox, fixedTris)) return true;
                    }
                    return false;
                }
                bool up = !Blocked(1), down = !Blocked(-1);
                if (!up && !down) continue;
                var away = Vec3d.Dot(g.Box.Center - centre, axis) >= -1e-9 ? 1 : -1;
                freed.Add((g, up && down ? away : up ? 1 : -1));
            }
            if (freed.Count == 0) break;
            foreach (var (g, sign) in freed) { plan[g] = (round, sign); remaining.Remove(g); }
            round++;
        }
        foreach (var g in remaining) plan[g] = (int.MaxValue, Vec3d.Dot(g.Box.Center - centre, axis) >= -1e-9 ? 1 : -1);
        return plan;
    }

    private static int Depth(Document doc, string id)
    {
        int d = 0;
        var c = doc.FindComponent(id);
        while (c?.ParentId != null && d < 256) { d++; c = doc.FindComponent(c.ParentId); }
        return d;
    }

    private static bool ExportVisible(Document doc, EvalBody b) => Ops.ExportOp.BodyIsVisible(doc, b);

    private static void AddBody(EvalContext ctx, EvalBody b, List<Tri> tris, ref Box3d box)
    {
        ShapeMesh mesh;
        try { mesh = ctx.MeshOf(b); }
        catch (KernelException) { return; }
        var w = ctx.ComponentToWorld(b.ComponentId);
        for (int t = 0; t < mesh.TriangleCount; t++)
        {
            var (a, bb, c) = mesh.Triangle(t);
            a = w.TransformPoint(a); bb = w.TransformPoint(bb); c = w.TransformPoint(c);
            var tb = Box3d.Empty; tb.Add(a); tb.Add(bb); tb.Add(c);
            tris.Add(new Tri(a, bb, c, tb));
            box.Add(tb);
        }
    }

    private static double Volume(Box3d b) { var s = b.Size; return Math.Max(s.X, 1e-6) * Math.Max(s.Y, 1e-6) * Math.Max(s.Z, 1e-6); }

    /// <summary>
    /// The region a body's outline passes through when it leaves along a direction: from just beyond its far face to
    /// infinity, its sides shrunk by eps. Faces merely touching it (a lid resting on it, a board flush with a screw's end)
    /// do not count, but the far side of anything in the way does; what lies inside the body's own box does not block
    /// (a pin slides out of its hole).
    /// </summary>
    private static Box3d Sweep(Box3d b, Vec3d dir, double eps)
    {
        var lo = b.Min + new Vec3d(eps, eps, eps); var hi = b.Max - new Vec3d(eps, eps, eps);
        const double Far = 1e6;
        if (dir.X > 0.5) { lo = new Vec3d(b.Max.X + eps, lo.Y, lo.Z); hi = new Vec3d(Far, hi.Y, hi.Z); }
        else if (dir.X < -0.5) { lo = new Vec3d(-Far, lo.Y, lo.Z); hi = new Vec3d(b.Min.X - eps, hi.Y, hi.Z); }
        if (dir.Y > 0.5) { lo = new Vec3d(lo.X, b.Max.Y + eps, lo.Z); hi = new Vec3d(hi.X, Far, hi.Z); }
        else if (dir.Y < -0.5) { lo = new Vec3d(lo.X, -Far, lo.Z); hi = new Vec3d(hi.X, b.Min.Y - eps, hi.Z); }
        if (dir.Z > 0.5) { lo = new Vec3d(lo.X, lo.Y, b.Max.Z + eps); hi = new Vec3d(hi.X, hi.Y, Far); }
        else if (dir.Z < -0.5) { lo = new Vec3d(lo.X, lo.Y, -Far); hi = new Vec3d(hi.X, hi.Y, b.Min.Z - eps); }
        return new Box3d(lo, hi);
    }

    // Does any triangle of a part reach into the region? Box tests first (whole part, then each triangle), then the
    // exact triangle/box test with coordinates relative to the region's centre.
    private static bool Hits(Box3d region, Box3d box, List<Tri> tris)
    {
        if (!region.Overlaps(box)) return false;
        var c = region.Center; var h = region.Size * 0.5;
        foreach (var t in tris)
            if (region.Overlaps(t.Box) && TriangleBox(t.A - c, t.B - c, t.C - c, h)) return true;
        return false;
    }

    /// <summary>Whether two boxes overlap seen along the axis (their outlines across it intersect).</summary>
    private static bool Outlines(Box3d a, Box3d b, Vec3d axis, double eps)
    {
        bool Ov(double a0, double a1, double b0, double b1) => a0 < b1 - eps && b0 < a1 - eps;
        bool x = Math.Abs(axis.X) > 0.5 || Ov(a.Min.X, a.Max.X, b.Min.X, b.Max.X);
        bool y = Math.Abs(axis.Y) > 0.5 || Ov(a.Min.Y, a.Max.Y, b.Min.Y, b.Max.Y);
        bool z = Math.Abs(axis.Z) > 0.5 || Ov(a.Min.Z, a.Max.Z, b.Min.Z, b.Max.Z);
        return x && y && z;
    }

    private static double Far(Box3d b, Vec3d dir) => b.Corners().Max(p => Vec3d.Dot(p, dir));
    private static double Near(Box3d b, Vec3d dir) => b.Corners().Min(p => Vec3d.Dot(p, dir));

    /// <summary>Triangle / axis-aligned box overlap (Akenine-Möller separating axes); triangle relative to the box centre.</summary>
    private static bool TriangleBox(Vec3d v0, Vec3d v1, Vec3d v2, Vec3d h)
    {
        // Separating axis theorem: the two convex shapes are disjoint if, on some axis, the triangle's projected
        // interval [min p, max p] lies entirely outside the box's projected radius [-r, r]. 13 axes are enough: the 3
        // box normals, the triangle normal and the 9 cross products of box axes with triangle edges.
        static bool Sep(double p0, double p1, double p2, double r) => Math.Max(p0, Math.Max(p1, p2)) < -r || Math.Min(p0, Math.Min(p1, p2)) > r;
        // Box face normals.
        if (Sep(v0.X, v1.X, v2.X, h.X) || Sep(v0.Y, v1.Y, v2.Y, h.Y) || Sep(v0.Z, v1.Z, v2.Z, h.Z)) return false;
        var e0 = v1 - v0; var e1 = v2 - v1; var e2 = v0 - v2;
        // Triangle normal.
        var n = Vec3d.Cross(e0, e1);
        var rn = h.X * Math.Abs(n.X) + h.Y * Math.Abs(n.Y) + h.Z * Math.Abs(n.Z);
        if (Math.Abs(Vec3d.Dot(n, v0)) > rn) return false;
        // Edge cross products.
        return !EdgeSeparates(e0, v0, v1, v2, h) && !EdgeSeparates(e1, v0, v1, v2, h) && !EdgeSeparates(e2, v0, v1, v2, h);

        static bool EdgeSeparates(Vec3d e, Vec3d v0, Vec3d v1, Vec3d v2, Vec3d h) =>
            Axis(new Vec3d(0, -e.Z, e.Y), v0, v1, v2, h) || Axis(new Vec3d(e.Z, 0, -e.X), v0, v1, v2, h) || Axis(new Vec3d(-e.Y, e.X, 0), v0, v1, v2, h);
        static bool Axis(Vec3d a, Vec3d v0, Vec3d v1, Vec3d v2, Vec3d h)
        {
            var r = h.X * Math.Abs(a.X) + h.Y * Math.Abs(a.Y) + h.Z * Math.Abs(a.Z);
            return Sep(Vec3d.Dot(a, v0), Vec3d.Dot(a, v1), Vec3d.Dot(a, v2), r);
        }
    }
}
