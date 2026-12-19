using System.Text;
using TarazedCad.Imaging;
using TarazedCad.Mathematics;

namespace TarazedCad.Step;

/// <summary>What a body wrote: its solids (the items of the part's shape representation) and the STEP face of each of its faces, in the body's own face order.</summary>
public sealed record StepWritten(IReadOnlyList<long> Solids, IReadOnlyList<long> Faces);

/// <summary>
/// One body of a part for <see cref="StepAssemblyWriter"/>. The writer does the product structure, names and colours;
/// the body's owner writes the geometry itself (<see cref="Write"/>), so this assembly has to know nothing about it.
/// </summary>
public sealed class StepBody
{
    public string Name { get; init; } = "";
    public ColorRgba? Color { get; init; }
    /// <summary>Colours of single faces (index in the body's face order) where they differ from <see cref="Color"/>.</summary>
    public IReadOnlyDictionary<int, ColorRgba>? FaceColors { get; init; }
    /// <summary>
    /// Bodies with the same key are the same in every respect that is written (geometry, name, colours). Components
    /// whose bodies have equal keys are written once and used several times. Null: never shared.
    /// </summary>
    public string? Key { get; init; }
    /// <summary>Writes the body's solids, each under the name given (the second argument), and returns their ids.</summary>
    public required Func<StepEmitter, string, StepWritten> Write { get; init; }
}

/// <summary>A component for <see cref="StepAssemblyWriter"/>: its bodies, its sub-components and its (rigid) placement in the parent.</summary>
public sealed class StepNode
{
    public string Name { get; set; } = "";
    /// <summary>Placement in the parent: a move and a turn only. Top-level nodes are not placed.</summary>
    public Mat4d Transform { get; set; } = Mat4d.Identity;
    public List<StepBody> Bodies { get; } = new();
    public List<StepNode> Children { get; } = new();
}

/// <summary>
/// AP214 writer for exact solids with their assembly structure. Each component becomes a product; a component that
/// has sub-components becomes an assembly whose own bodies sit in a part of the same name. Components with equal
/// content are written once and placed several times. Body names go on the solids, body colours on the solids and
/// face colours on the faces.
/// </summary>
public static class StepAssemblyWriter
{
    /// <summary>Writes the file; returns the number of distinct products written (shared ones count once).</summary>
    public static int Write(string path, IReadOnlyList<StepNode> tops, string? author = null, string? organization = null)
    {
        ArgumentNullException.ThrowIfNull(tops);
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read, 1 << 20);
        using var sw = new StreamWriter(fs, new UTF8Encoding(false), 1 << 20) { NewLine = "\n" };
        var e = new StepEmitter(sw);
        e.Begin(Path.GetFileName(path), author, organization);
        int n = new Run(e, tops).Go();
        e.End();
        return n;
    }

    private sealed class Run
    {
        private readonly StepEmitter _e;
        // The tree flattened parents-first: node, index of its parent (−1 for a top-level node), children with content.
        private readonly List<(StepNode Node, int Parent)> _nodes = new();
        private readonly List<List<int>> _kids = new();
        // Class of equal content per node (−1: nothing in it), the first node of each class, and what was written for it.
        private int[] _cls = Array.Empty<int>();
        private readonly List<int> _first = new();
        private readonly Dictionary<int, (long Definition, long Rep, long Origin)> _built = new();
        private int _occurrence;

        public Run(StepEmitter e, IReadOnlyList<StepNode> tops)
        {
            _e = e;
            void Walk(StepNode n, int parent)
            {
                int me = _nodes.Count;
                _nodes.Add((n, parent)); _kids.Add(new List<int>());
                foreach (var c in n.Children) Walk(c, me);
            }
            foreach (var t in tops) Walk(t, -1);
        }

        private string NameOf(int i) => string.IsNullOrEmpty(_nodes[i].Node.Name) ? "Component" + (i + 1) : _nodes[i].Node.Name;

        public int Go()
        {
            int nn = _nodes.Count;
            // Which nodes hold anything, bottom-up (children come after their parents in the list).
            var content = new bool[nn];
            for (int i = nn - 1; i >= 0; i--)
            {
                content[i] = _nodes[i].Node.Bodies.Count > 0 || _kids[i].Count > 0;
                if (content[i] && _nodes[i].Parent >= 0) _kids[_nodes[i].Parent].Insert(0, i);
            }

            // Classes of equal content, bottom-up, so a node's children already have theirs. Top-level nodes are never
            // shared; neither is a node with a body that has no key.
            _cls = Enumerable.Repeat(-1, nn).ToArray();
            var rep = new List<int>();
            bool Same(int a, int b)
            {
                var (x, y) = (_nodes[a].Node, _nodes[b].Node);
                if (x.Bodies.Count != y.Bodies.Count || _kids[a].Count != _kids[b].Count) return false;
                for (int k = 0; k < x.Bodies.Count; k++)
                    if (x.Bodies[k].Key == null || x.Bodies[k].Key != y.Bodies[k].Key) return false;
                for (int k = 0; k < _kids[a].Count; k++)
                {
                    int ca = _kids[a][k], cb = _kids[b][k];
                    if (_cls[ca] != _cls[cb] || NameOf(ca) != NameOf(cb) || !_nodes[ca].Node.Transform.ApproxEquals(_nodes[cb].Node.Transform, 1e-12)) return false;
                }
                return true;
            }
            for (int i = nn - 1; i >= 0; i--)
            {
                if (!content[i]) continue;
                if (_nodes[i].Parent >= 0)
                    for (int k = 0; k < rep.Count && _cls[i] < 0; k++)
                        if (_nodes[rep[k]].Parent >= 0 && Same(i, rep[k])) _cls[i] = k;
                if (_cls[i] < 0) { _cls[i] = rep.Count; rep.Add(i); }
            }
            // The first node of each class in document order gives the product its name.
            for (int k = 0; k < rep.Count; k++) _first.Add(-1);
            for (int i = 0; i < nn; i++)
                if (_cls[i] >= 0 && _first[_cls[i]] < 0) _first[_cls[i]] = i;

            int tops = 0;
            for (int i = 0; i < nn; i++)
                if (_nodes[i].Parent < 0 && content[i]) { Build(_cls[i]); tops++; }
            if (tops == 0) throw new InvalidOperationException("STEP export: there is nothing to export.");
            return rep.Count;
        }

        /// <summary>Writes the product of a class once: a part, or an assembly after everything it uses.</summary>
        private (long Definition, long Rep, long Origin) Build(int cls)
        {
            if (_built.TryGetValue(cls, out var done)) return done;
            int i = _first[cls];
            var node = _nodes[i].Node;
            string name = NameOf(i);
            if (_kids[i].Count == 0) return _built[cls] = Part(name, node.Bodies);

            // What the assembly places: its own bodies as a part of its name (unplaced), then each sub-component.
            var uses = new List<(string Name, (long Definition, long Rep, long Origin) Product, Mat4d Place)>();
            if (node.Bodies.Count > 0) uses.Add((name, Part(name, node.Bodies), Mat4d.Identity));
            foreach (int c in _kids[i]) uses.Add((NameOf(c), Build(_cls[c]), _nodes[c].Node.Transform));

            // The assembly's shape representation holds one axis placement per use. Each use is a
            // NEXT_ASSEMBLY_USAGE_OCCURRENCE placed by ITEM_DEFINED_TRANSFORMATION(the used product's origin, its
            // placement here) through a CONTEXT_DEPENDENT_SHAPE_REPRESENTATION.
            var (pd, pds) = _e.Product(name, "assembly");
            long origin = _e.Axis(Vec3d.Zero, Vec3d.UnitZ, Vec3d.UnitX);
            var axes = uses.Select(u => _e.Axis(u.Place.Translation, u.Place.AxisZ.Normalized(), u.Place.AxisX.Normalized())).ToList();
            long rep = _e.Ent($"SHAPE_REPRESENTATION({StepEmitter.Str(name)},({StepEmitter.Refs(axes.Prepend(origin))}),#{_e.Context})");
            _e.Ent($"SHAPE_DEFINITION_REPRESENTATION(#{pds},#{rep})");
            for (int k = 0; k < uses.Count; k++)
            {
                long nauo = _e.Ent($"NEXT_ASSEMBLY_USAGE_OCCURRENCE('{++_occurrence}',{StepEmitter.Str(uses[k].Name)},'',#{pd},#{uses[k].Product.Definition},$)");
                long place = _e.Ent($"PRODUCT_DEFINITION_SHAPE('Placement','Placement of an item',#{nauo})");
                long idt = _e.Ent($"ITEM_DEFINED_TRANSFORMATION('','',#{uses[k].Product.Origin},#{axes[k]})");
                long rr = _e.Ent($"( REPRESENTATION_RELATIONSHIP('','',#{uses[k].Product.Rep},#{rep}) REPRESENTATION_RELATIONSHIP_WITH_TRANSFORMATION(#{idt}) SHAPE_REPRESENTATION_RELATIONSHIP() )");
                _e.Ent($"CONTEXT_DEPENDENT_SHAPE_REPRESENTATION(#{rr},#{place})");
            }
            return _built[cls] = (pd, rep, origin);
        }

        /// <summary>
        /// One part: the product chain, an ADVANCED_BREP_SHAPE_REPRESENTATION holding the solids of all its bodies, and
        /// their colours as STYLED_ITEMs in a MECHANICAL_DESIGN_GEOMETRIC_PRESENTATION_REPRESENTATION.
        /// </summary>
        private (long Definition, long Rep, long Origin) Part(string name, IReadOnlyList<StepBody> bodies)
        {
            var solids = new List<long>();
            var colours = new List<(long Item, ColorRgba Colour)>();
            for (int b = 0; b < bodies.Count; b++)
            {
                var body = bodies[b];
                var w = body.Write(_e, string.IsNullOrEmpty(body.Name) ? "Body" + (b + 1) : body.Name);
                solids.AddRange(w.Solids);
                if (body.Color is { } c) colours.AddRange(w.Solids.Select(s => (s, c)));
                if (body.FaceColors != null)
                    foreach (var (face, fc) in body.FaceColors.OrderBy(kv => kv.Key))
                        if (face >= 0 && face < w.Faces.Count && !(body.Color is { } bc && bc.Equals(fc))) colours.Add((w.Faces[face], fc));
            }
            var styled = colours.Select(x => _e.Ent($"STYLED_ITEM('color',(#{_e.StyleFor(x.Colour)}),#{x.Item})")).ToList();
            var (pd, pds) = _e.Product(name, "part");
            long origin = _e.Axis(Vec3d.Zero, Vec3d.UnitZ, Vec3d.UnitX);
            long rep = _e.Ent($"ADVANCED_BREP_SHAPE_REPRESENTATION('',({StepEmitter.Refs(solids.Prepend(origin))}),#{_e.Context})");
            _e.Ent($"SHAPE_DEFINITION_REPRESENTATION(#{pds},#{rep})");
            if (styled.Count > 0) _e.Ent($"MECHANICAL_DESIGN_GEOMETRIC_PRESENTATION_REPRESENTATION('',({StepEmitter.Refs(styled)}),#{_e.Context})");
            return (pd, rep, origin);
        }
    }
}
