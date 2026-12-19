using TarazedCad.Core.Data;
using TarazedCad.Mathematics;

namespace TarazedCad.Core.Assemble;

/// <summary>Fusion's joint types: the degrees of freedom left between the two components.</summary>
public enum JointType
{
    /// <summary>No motion: the components are locked together.</summary>
    Rigid,
    /// <summary>Rotation about one axis (hinges, knobs, fans).</summary>
    Revolute,
    /// <summary>Translation along one axis (drawers, lids that lift off, plungers).</summary>
    Slider,
    /// <summary>Rotation about and translation along the same axis (shafts in bearings, screws).</summary>
    Cylindrical,
    /// <summary>Translation in a plane plus rotation about its normal (parts sliding on a table).</summary>
    Planar,
}

/// <summary>Axis of the joint origin the motion uses (rotation axis, slide direction or plane normal).</summary>
public enum MotionAxis { Z, X, Y }

/// <summary>Where on a picked edge or cylindrical face the joint origin sits.</summary>
public enum JointSnap { Middle, Start, End }

/// <summary>Drive values of a joint (radians / mm).</summary>
public readonly record struct JointValues(double Rotation, double Slide, double Slide2);

/// <summary>Which degree of freedom a drive value applies to.</summary>
public enum JointDof { Auto, Rotation, Slide, Slide2 }

/// <summary>
/// A joint as evaluated at its point in the timeline: its two origins resolved to frames in the local coordinates of
/// their components, the alignment, the motion and the (clamped) drive values. The solver works only from these, so
/// re-posing (motion preview, viewport dragging) needs no re-evaluation of the timeline.
/// </summary>
public sealed record SolvedJoint
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public JointType Type { get; init; }
    /// <summary>The component that moves to <see cref="Component2"/> (unless it is the one closer to ground).</summary>
    public required string Component1 { get; init; }
    public required string Component2 { get; init; }
    /// <summary>Joint origin on component 1 (local → component 1 coordinates).</summary>
    public Mat4d Frame1 { get; init; } = Mat4d.Identity;
    /// <summary>Joint origin on component 2 (local → component 2 coordinates).</summary>
    public Mat4d Frame2 { get; init; } = Mat4d.Identity;
    /// <summary>Alignment: offset along and angle about the Z axis of origin 2, and whether the Z axes are opposed.</summary>
    public double Offset { get; init; }
    public double Angle { get; init; }
    public bool Mate { get; init; }
    public MotionAxis Axis { get; init; }
    public JointValues Values { get; init; }
    public double? RotationMin { get; init; }
    public double? RotationMax { get; init; }
    public double? SlideMin { get; init; }
    public double? SlideMax { get; init; }
    public bool AsBuilt { get; init; }

    public bool HasRotation => Type is JointType.Revolute or JointType.Cylindrical or JointType.Planar;
    public bool HasSlide => Type is JointType.Slider or JointType.Cylindrical or JointType.Planar;
    public bool HasSlide2 => Type == JointType.Planar;

    /// <summary>The degree of freedom a plain drive value moves: rotation for revolute and cylindrical joints, else the slide.</summary>
    public JointDof PrimaryDof => Type switch
    {
        JointType.Revolute or JointType.Cylindrical => JointDof.Rotation,
        JointType.Slider or JointType.Planar => JointDof.Slide,
        _ => JointDof.Auto,
    };

    public JointValues Clamp(JointValues v) => new(
        Clamp(v.Rotation, RotationMin, RotationMax),
        Clamp(v.Slide, SlideMin, SlideMax),
        Clamp(v.Slide2, SlideMin, SlideMax));

    private static double Clamp(double v, double? min, double? max)
    {
        if (min is { } lo && v < lo) v = lo;
        if (max is { } hi && v > hi) v = hi;
        return v;
    }

    public static Vec3d AxisVector(MotionAxis a) => a switch { MotionAxis.X => Vec3d.UnitX, MotionAxis.Y => Vec3d.UnitY, _ => Vec3d.UnitZ };

    /// <summary>The motion of the joint for drive values, in the frame of origin 2 (after the offset).</summary>
    public Mat4d Motion(JointValues v)
    {
        var a = AxisVector(Axis);
        var (u, w) = Axis switch { MotionAxis.X => (Vec3d.UnitY, Vec3d.UnitZ), MotionAxis.Y => (Vec3d.UnitZ, Vec3d.UnitX), _ => (Vec3d.UnitX, Vec3d.UnitY) };
        return Type switch
        {
            JointType.Revolute => Mat4d.Rotate(a, v.Rotation),
            JointType.Slider => Mat4d.Translate(a * v.Slide),
            JointType.Cylindrical => Mat4d.Translate(a * v.Slide) * Mat4d.Rotate(a, v.Rotation),
            JointType.Planar => Mat4d.Translate(u * v.Slide + w * v.Slide2) * Mat4d.Rotate(a, v.Rotation),
            _ => Mat4d.Identity,
        };
    }

    /// <summary>Origin 1 expressed in origin 2's frame: offset · motion · angle · mate flip.</summary>
    public Mat4d Relative(JointValues v)
    {
        // Read right to left (column vectors): flip origin 1 half a turn about its X when mating (Z axes opposed), turn
        // by the alignment angle about Z, apply the joint motion, then push out by the offset along origin 2's Z.
        var m = Mat4d.Translate(0, 0, Offset) * Motion(Clamp(v)) * Mat4d.Rotate(Vec3d.UnitZ, Angle);
        return Mate ? m * Mat4d.Rotate(Vec3d.UnitX, Math.PI) : m;
    }

    // Both follow from world1 · Frame1 = world2 · Frame2 · Relative: the joint origins coincide in world space.
    /// <summary>World placement of component 1 from component 2's (or the reverse).</summary>
    public Mat4d PlaceComponent1(Mat4d world2, JointValues v) => world2 * Frame2 * Relative(v) * Frame1.Inverse();
    public Mat4d PlaceComponent2(Mat4d world1, JointValues v) => world1 * Frame1 * Relative(v).Inverse() * Frame2.Inverse();

    /// <summary>World frame of the joint (origin 2 moved by the offset) for drawing glyphs.</summary>
    public Mat4d BaseFrame(Mat4d world2) => world2 * Frame2 * Mat4d.Translate(0, 0, Offset);
}

/// <summary>Result of solving the joint graph.</summary>
public sealed class AssemblySolution
{
    /// <summary>Placement (relative to the parent) of every component a joint positions.</summary>
    public Dictionary<string, Mat4d> Placements { get; } = new();
    /// <summary>Joint id → message for joints that could not be satisfied (loops, missing components).</summary>
    public Dictionary<string, string> Errors { get; } = new();
    /// <summary>Component id → the joint that positions it.</summary>
    public Dictionary<string, string> MovedBy { get; } = new();
}

/// <summary>
/// Solves the joint graph like Fusion: grounded components (and the root) stay put; joints, taken in timeline order,
/// form a tree that is walked outwards from the ground, each joint placing the component on its far side. A joint
/// that would close a loop (both components already connected through ground or other joints) is over-constrained and
/// reported instead of solved. Groups of components not connected to ground hang from the second component of their
/// first joint, which keeps its own placement.
/// </summary>
public static class AssemblySolver
{
    private const string Ground = "\u0000ground";

    public static AssemblySolution Solve(Document doc, IReadOnlyList<SolvedJoint> joints, IReadOnlyDictionary<string, JointValues>? overrides = null)
    {
        var sol = new AssemblySolution();
        // Union-find (disjoint sets) over component ids, with path compression in Find: two components are in the same
        // set when joints (or ground) already connect them, so a joint between them would close a loop.
        var parent = new Dictionary<string, string>();
        string Find(string x)
        {
            var r = x;
            while (parent.TryGetValue(r, out var p) && p != r) r = p;
            while (parent.TryGetValue(x, out var p) && p != r) { parent[x] = r; x = p; }
            return r;
        }
        void Union(string a, string b) { var ra = Find(a); var rb = Find(b); if (ra != rb) parent[ra] = rb; }
        string Name(string id) => doc.FindComponent(id)?.Name ?? id;

        var root = doc.Root.Id;
        Union(root, Ground);
        foreach (var c in doc.Components) if (c.Grounded) Union(c.Id, Ground);

        var tree = new List<SolvedJoint>();
        foreach (var j in joints)
        {
            if (doc.FindComponent(j.Component1) == null || doc.FindComponent(j.Component2) == null)
            { sol.Errors[j.Id] = $"{j.Name}: a component it connects no longer exists."; continue; }
            if (j.Component1 == j.Component2) { sol.Errors[j.Id] = $"{j.Name} connects {Name(j.Component1)} to itself."; continue; }
            if (Find(j.Component1) == Find(j.Component2))
            {
                var g1 = Find(j.Component1) == Find(Ground);
                sol.Errors[j.Id] = g1 && IsFixed(doc, j.Component1) && IsFixed(doc, j.Component2)
                    ? $"{j.Name} is over-constrained: {Name(j.Component1)} and {Name(j.Component2)} are both grounded."
                    : $"{j.Name} is over-constrained: {Name(j.Component1)} and {Name(j.Component2)} are already connected through " +
                      (g1 ? "ground and other joints" : "other joints") + " (the joint would close a loop). Delete or suppress one of the joints.";
                continue;
            }
            Union(j.Component1, j.Component2);
            tree.Add(j);
        }

        // Orient the tree away from the anchors: ground first, then the second component of each floating group's first joint.
        var adj = new Dictionary<string, List<SolvedJoint>>();
        foreach (var j in tree)
        {
            (adj.TryGetValue(j.Component1, out var a) ? a : adj[j.Component1] = new()).Add(j);
            (adj.TryGetValue(j.Component2, out var b) ? b : adj[j.Component2] = new()).Add(j);
        }
        // Breadth-first walk from the anchors: each joint reached places the component on its far side, whichever of
        // its two components that is (IsComponent1 records which), so a joint can move component 2 when component 1 is
        // the one nearer ground.
        var moved = new Dictionary<string, (SolvedJoint Joint, bool IsComponent1)>();
        var visited = new HashSet<string>();
        void Walk(IEnumerable<string> starts)
        {
            var queue = new Queue<string>();
            foreach (var s in starts) if (visited.Add(s)) queue.Enqueue(s);
            while (queue.Count > 0)
            {
                var c = queue.Dequeue();
                if (!adj.TryGetValue(c, out var list)) continue;
                foreach (var j in list)
                {
                    var other = j.Component1 == c ? j.Component2 : j.Component1;
                    if (!visited.Add(other)) continue;
                    moved[other] = (j, other == j.Component1);
                    queue.Enqueue(other);
                }
            }
        }
        Walk(doc.Components.Where(c => c.ParentId == null || c.Grounded).Select(c => c.Id));
        foreach (var j in tree)
            if (!visited.Contains(j.Component1) && !visited.Contains(j.Component2)) Walk(new[] { j.Component2 });

        // World placements, resolved lazily through the component hierarchy (a moved parent carries its children).
        // Memoised recursion; `busy` holds the components being resolved, so re-entering one detects a dependency cycle
        // through the hierarchy.
        var world = new Dictionary<string, Mat4d>();
        var busy = new HashSet<string>();
        string? cycleJoint = null;
        Mat4d World(string id)
        {
            if (world.TryGetValue(id, out var w)) return w;
            var c = doc.FindComponent(id);
            if (c == null) return Mat4d.Identity;
            if (!busy.Add(id))
            {
                // A component positioned relative to its own sub-component.
                cycleJoint ??= moved.TryGetValue(id, out var mj) ? mj.Joint.Id : null;
                return Mat4d.Identity;
            }
            if (moved.TryGetValue(id, out var m))
            {
                var j = m.Joint;
                var v = overrides != null && overrides.TryGetValue(j.Id, out var ov) ? ov : j.Values;
                w = m.IsComponent1 ? j.PlaceComponent1(World(j.Component2), v) : j.PlaceComponent2(World(j.Component1), v);
            }
            else w = (c.ParentId != null ? World(c.ParentId) : Mat4d.Identity) * c.Transform;
            busy.Remove(id);
            world[id] = w;
            return w;
        }
        foreach (var id in moved.Keys) World(id);
        if (cycleJoint != null)
        {
            var j = tree.First(x => x.Id == cycleJoint);
            sol.Errors[j.Id] = $"{j.Name} positions {Name(j.Component1)} relative to its own sub-component {Name(j.Component2)}; swap the two components.";
            return sol;
        }
        // Placements are stored relative to the parent component (like ComponentData.Transform): parent world⁻¹ ·
        // world.
        foreach (var (id, m) in moved)
        {
            var c = doc.FindComponent(id)!;
            var pw = c.ParentId != null ? World(c.ParentId) : Mat4d.Identity;
            sol.Placements[id] = pw.Inverse() * world[id];
            sol.MovedBy[id] = m.Joint.Id;
        }
        return sol;
    }

    /// <summary>True for the root and grounded components.</summary>
    public static bool IsFixed(Document doc, string componentId) => doc.FindComponent(componentId) is { } c && (c.ParentId == null || c.Grounded);

    /// <summary>World transform of a component for a set of placements (null = stored placements only).</summary>
    public static Mat4d ComponentWorld(Document doc, IReadOnlyDictionary<string, Mat4d>? placements, string componentId)
    {
        var m = Mat4d.Identity;
        var c = doc.FindComponent(componentId);
        int guard = 0;
        while (c != null && guard++ < 256)
        {
            m = (placements != null && placements.TryGetValue(c.Id, out var p) ? p : c.Transform) * m;
            c = c.ParentId != null ? doc.FindComponent(c.ParentId) : null;
        }
        return m;
    }

    /// <summary>Finds a component by id or (case-insensitive) name.</summary>
    public static ComponentData? FindComponent(Document doc, string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return null;
        key = key.Trim();
        return doc.FindComponent(key) ?? doc.Components.FirstOrDefault(c => string.Equals(c.Name, key, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>True if <paramref name="id"/> is <paramref name="ancestor"/> or inside it.</summary>
    public static bool IsInside(Document doc, string id, string ancestor)
    {
        var c = doc.FindComponent(id);
        int guard = 0;
        while (c != null && guard++ < 256)
        {
            if (c.Id == ancestor) return true;
            c = c.ParentId != null ? doc.FindComponent(c.ParentId) : null;
        }
        return false;
    }
}
