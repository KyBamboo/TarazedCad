using TarazedCad.Mathematics;

namespace TarazedCad.Kernel.Brep;

/// <summary>
/// Joining two bodies that stand end to end: each has a flat face, the two flat faces are one and the same outline
/// on one plane looking opposite ways, and apart from that face each body keeps to its own side of the plane (two
/// pieces of a pipe, a twisted bar set on a straight one). The joined body is then all the other faces of both, the
/// outline's edges shared: nothing is cut and no two faces are crossed to find out where they meet.
/// </summary>
/// <remarks>
/// Without this such a join went through the general way of combining bodies, which looks for the curve in which
/// each wall of the one meets each wall of the other. End to end the walls meet only in the outline they already
/// share, often touching along it (a straight piece of pipe and a bend), and that curve "cannot be followed": the
/// join was refused and went to OpenCascade, and what was joined to it afterwards went there too.
/// </remarks>
internal static class EndToEnd
{
    /// <summary>How near two places must be to be the same place of the two outlines (mm).</summary>
    private const double Same = 1e-6;

    /// <summary>The joined body, or null where the two do not stand end to end as described.</summary>
    internal static List<Solid>? Join(BrepShape a, BrepShape b)
    {
        if (a.Solids.Count != 1 || b.Solids.Count != 1) return null;
        foreach (var capA in a.Solids[0].Faces)
        {
            if (capA.Surface is not PlaneSurface pa || capA.Loops.Count != 1) continue;
            var na = Outward(capA, pa);
            foreach (var capB in b.Solids[0].Faces)
            {
                if (capB.Surface is not PlaneSurface pb || capB.Loops.Count != 1) continue;
                if (Vec3d.Dot(na, Outward(capB, pb)) > -1 + 1e-12 || Math.Abs(Vec3d.Dot(pb.O - pa.O, na)) > Same) continue;
                if (Matched(capA, capB) is not { } pairs) continue;
                // Each body on its own side of the plane: A behind its face, B in front of A's.
                if (!KeepsTo(a.Solids[0], capA, pa.O, na, -1) || !KeepsTo(b.Solids[0], capB, pa.O, na, 1)) continue;
                if (Built(a.Solids[0], capA, b.Solids[0], capB, pairs) is { } joined) return joined;
            }
        }
        return null;
    }

    private static Vec3d Outward(Face f, PlaneSurface p) => Vec3d.Cross(p.X, p.Y).Normalized() * (f.Sense ? 1 : -1);

    /// <summary>B's outline edges with the edge of A's outline each lies on, and whether the two run the same way; null if the outlines are not the same.</summary>
    private static Dictionary<Edge, (Edge Of, bool SameWay)>? Matched(Face capA, Face capB)
    {
        var la = capA.Loops[0].Coedges; var lb = capB.Loops[0].Coedges;
        if (la.Count != lb.Count || la.Any(c => c.Edge.IsDegenerate) || lb.Any(c => c.Edge.IsDegenerate)) return null;
        var pairs = new Dictionary<Edge, (Edge, bool)>(ReferenceEqualityComparer.Instance);
        var taken = new HashSet<Edge>(ReferenceEqualityComparer.Instance);
        foreach (var cb in lb)
        {
            var eb = cb.Edge;
            Vec3d b0 = eb.V0.P, b1 = eb.V1.P, bm = eb.At(0.5 * (eb.T0 + eb.T1)), bq = eb.At(eb.T0 + 0.25 * (eb.T1 - eb.T0));
            Edge? found = null; bool same = true;
            foreach (var ca in la)
            {
                var ea = ca.Edge;
                if (taken.Contains(ea) || Vec3d.Distance(ea.At(0.5 * (ea.T0 + ea.T1)), bm) > Same) continue;
                bool straight = Vec3d.Distance(ea.V0.P, b0) <= Same && Vec3d.Distance(ea.V1.P, b1) <= Same;
                bool turned = Vec3d.Distance(ea.V0.P, b1) <= Same && Vec3d.Distance(ea.V1.P, b0) <= Same;
                if (!straight && !turned) continue;
                // Which way it runs: by a place a quarter of the way along (an edge that closes on itself has both
                // its ends in one place).
                bool with = Vec3d.Distance(ea.At(ea.T0 + 0.25 * (ea.T1 - ea.T0)), bq) <= Same;
                bool against = Vec3d.Distance(ea.At(ea.T0 + 0.75 * (ea.T1 - ea.T0)), bq) <= Same;
                if (with == against) continue;
                if (with ? !straight : !turned) continue;
                found = ea; same = with; break;
            }
            if (found == null) return null;
            taken.Add(found); pairs[eb] = (found, same);
        }
        return pairs;
    }

    /// <summary>Whether everything of the body but the flat face itself is on the given side of the plane (side -1: behind the normal).</summary>
    private static bool KeepsTo(Solid solid, Face cap, Vec3d origin, Vec3d normal, int side)
    {
        bool Right(Vec3d p) => side * Vec3d.Dot(p - origin, normal) >= -Same;
        foreach (var f in solid.Faces)
        {
            if (ReferenceEquals(f, cap)) continue;
            foreach (var l in f.Loops)
            {
                var uvs = new List<Vec2d>();
                foreach (var c in l.Coedges)
                    for (int k = 0; k <= 8; k++)
                    {
                        double t = c.Edge.T0 + (c.Edge.T1 - c.Edge.T0) * k / 8;
                        if (!c.Edge.IsDegenerate && !Right(c.Edge.At(t))) return false;
                        uvs.Add(c.Pcurve.At(t));
                    }
                // And inside the face: places between the middle of its outline on the surface's map and the outline.
                var middle = new Vec2d(uvs.Average(q => q.X), uvs.Average(q => q.Y));
                foreach (var q in uvs)
                    foreach (double w in new[] { 0.0, 0.5 })
                    {
                        f.Surface.Eval(middle.X + (q.X - middle.X) * w, middle.Y + (q.Y - middle.Y) * w, out var p, out _, out _);
                        if (!Right(p)) return false;
                    }
            }
        }
        return true;
    }

    private static List<Solid>? Built(Solid a, Face capA, Solid b, Face capB, Dictionary<Edge, (Edge Of, bool SameWay)> pairs)
    {
        // B's corners on the outline become A's.
        var corner = new Dictionary<Vertex, Vertex>(ReferenceEqualityComparer.Instance);
        foreach (var (eb, (ea, same)) in pairs)
        {
            corner[eb.V0] = same ? ea.V0 : ea.V1;
            corner[eb.V1] = same ? ea.V1 : ea.V0;
        }
        if (corner.Any(x => Vec3d.Distance(x.Key.P, x.Value.P) > Same)) return null;
        // B's other edges that end at one of those corners end at A's corner instead.
        var moved = new Dictionary<Edge, Edge>(ReferenceEqualityComparer.Instance);
        Edge Of(Edge e)
        {
            if (moved.TryGetValue(e, out var done)) return done;
            bool at0 = corner.TryGetValue(e.V0, out var v0), at1 = corner.TryGetValue(e.V1, out var v1);
            return moved[e] = at0 || at1 ? new Edge(e.Curve, e.T0, e.T1, at0 ? v0! : e.V0, at1 ? v1! : e.V1, e.Slack) : e;
        }
        var faces = a.Faces.Where(f => !ReferenceEquals(f, capA)).ToList();
        foreach (var f in b.Faces)
        {
            if (ReferenceEquals(f, capB)) continue;
            faces.Add(new Face(f.Surface, f.Sense, f.Loops.Select(l => new Loop(l.Coedges.Select(c =>
            {
                if (pairs.TryGetValue(c.Edge, out var on))
                {
                    // A's edge in B's wall: its trace there is worked out afresh (it has A's parameter), on the side
                    // of the wall where B's own edge was.
                    var ea = on.Of;
                    var near = f.Surface.Inverse(ea.At(0.5 * (ea.T0 + ea.T1)), c.Pcurve.At(0.5 * (c.Edge.T0 + c.Edge.T1)));
                    return new Coedge(ea, on.SameWay ? c.Forward : !c.Forward, PlaneSplit.Pcurve(f.Surface, ea.Curve!, ea.T0, ea.T1, near));
                }
                var e = Of(c.Edge);
                return ReferenceEquals(e, c.Edge) ? c : new Coedge(e, c.Forward, c.Pcurve);
            })))));
        }
        // Walls that are one surface on both sides of the join (two straight pieces in line) become one face.
        return new List<Solid> { new Solid(Booleans.Unify(faces, 1e-7)) };
    }
}
