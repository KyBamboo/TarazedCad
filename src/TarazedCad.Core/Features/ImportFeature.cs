using System.Collections.Concurrent;
using TarazedCad.Core.Data;
using TarazedCad.Core.Eval;
using TarazedCad.Core.IO;
using TarazedCad.Core.Rna;
using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Mathematics;

namespace TarazedCad.Core.Features;

public enum ImportFormat { Step, Stl, Obj, Gltf }

/// <summary>
/// Inserts an external file (STEP assembly, glTF/GLB scene, STL or OBJ mesh) into the timeline. The file bytes are embedded
/// in the design (Document.Attachments) so the design stays self-contained. STEP assemblies create a
/// component per product with its placement; parts become editable bodies when the kernel imports exact
/// B-rep, otherwise display-only reference bodies.
/// (B-rep, boundary representation: a solid described by its exact faces, edges and vertices, as opposed to a triangle
/// mesh.)
/// </summary>
[Feature("import", "Insert File", Category = "Insert", Icon = "import", Order = 10, Description = "Insert a STEP, glTF/GLB, STL or OBJ file.")]
public sealed class ImportFeature : Feature, IFeatureMark
{
    // ---- marks: bodies the STEP reader built loosely (see StepIn.LooseSolids in the Tarazed kernel) ----

    /// <summary>Notes on the bodies of the last evaluation, by body key (STEP: built loosely).</summary>
    [System.Text.Json.Serialization.JsonIgnore] private readonly Dictionary<string, string> _notes = new();
    string? IFeatureMark.MarkIcon => _notes.Count > 0 ? "warning" : null;
    string? IFeatureMark.MarkTip => _notes.Count switch
    {
        0 => null,
        1 => _notes.Values.First(),
        int n => $"{n} bodies {_notes.Values.First()}",
    };
    string? IFeatureMark.BodyNote(string bodyKey) => _notes.GetValueOrDefault(bodyKey);

    public string AttachmentId { get; set; } = "";
    [Prop("File", ReadOnly = true)] public string FileName { get; set; } = "";
    [Prop("Format", Hidden = true)] public ImportFormat Format { get; set; } = ImportFormat.Step;
    /// <summary>Assembly node path ("0/2/1") → component id created at insert time.</summary>
    public Dictionary<string, string> NodeComponents { get; set; } = new();
    [Prop("Mesh Units", Description = "Unit of STL/OBJ coordinates.", ShowIf = "Format=Stl|Obj")] public string MeshUnit { get; set; } = "mm";
    [Prop("Convert Meshes to Solids", Description = "Turn mesh bodies into kernel solids so they can be modified.")] public bool ConvertMeshes { get; set; } = true;
    [Prop("Animation", Description = "glTF: name or number of the animation whose pose to import (empty = rest pose). The file's animations are listed in the insert report.", ShowIf = "Format=Gltf")] public string Animation { get; set; } = "";
    [Prop("Animation Time", Description = "glTF: time in seconds at which the animation is sampled.", Min = 0, Max = 1e6, ShowIf = "Format=Gltf")] public double AnimationTime { get; set; }

    public override string? MissingInput() => string.IsNullOrEmpty(AttachmentId) ? "No file attached." : null;

    public override void Evaluate(EvalContext ctx)
    {
        _notes.Clear();
        if (!ctx.Doc.Attachments.TryGetValue(AttachmentId, out var bytes))
            throw new FeatureException($"The inserted file '{FileName}' is missing from the design.");
        switch (Format)
        {
            case ImportFormat.Gltf:
                {
                    var imported = ImportCache.Gltf(AttachmentId, bytes, FileName, new GltfImportOptions(Animation, AnimationTime));
                    // Held only while the nodes are added, so AddMeshBody can link mesh bodies to the file's animator.
                    _poseSource = imported.Animator;
                    int index = 0;
                    foreach (var root in imported.Roots) AddNode(ctx, root, index++.ToString(), Mat4d.Identity, FileComponent);
                    _poseSource = null;
                    ctx.State.Lights.AddRange(imported.Lights);
                    break;
                }
            case ImportFormat.Step:
                {
                    var imported = ImportCache.Step(ctx.Kernel, AttachmentId, bytes, FileName, ctx.Tessellation);
                    foreach (var w in imported.Warnings.Take(3)) ctx.Warning(w);
                    int index = 0;
                    foreach (var root in imported.Roots) AddNode(ctx, root, index++.ToString(), Mat4d.Identity, FileComponent);
                    break;
                }
            default:
                {
                    // Mesh files carry no units: MeshUnit says what one file unit is, scaled here to mm.
                    var scale = TarazedCad.Util.Units.Get(MeshUnit).ToBase;
                    var meshes = Format == ImportFormat.Stl
                        ? new List<(string, ShapeMesh)> { (Path.GetFileNameWithoutExtension(FileName), MeshIO.ReadStl(bytes, scale)) }
                        : MeshIO.ReadObj(System.Text.Encoding.UTF8.GetString(bytes), scale);
                    foreach (var (name, mesh) in meshes) AddMeshBody(ctx, mesh, FileComponent, null, name);
                    break;
                }
        }
    }

    /// <summary>Path key of the component named after the file when it holds several top-level parts (or a mesh file's bodies).</summary>
    private const string FileKey = "";

    /// <summary>Component that receives the file's top-level parts: the file's own component, else the feature's (older designs).</summary>
    private string FileComponent => NodeComponents.TryGetValue(FileKey, out var c) ? c : ComponentId;

    public override IEnumerable<string> OwnedComponents() => NodeComponents.Values.Distinct();

    public override void ReleaseComponents(ISet<string> ids)
    {
        foreach (var k in NodeComponents.Where(kv => ids.Contains(kv.Value)).Select(kv => kv.Key).ToList()) NodeComponents.Remove(k);
    }

    // Walks the imported tree depth first. `path` is the node's child indices from the root ("0/2/1"), the key under
    // which CreateComponents stored its component. `accumulated` = the placements of the ancestors since the nearest
    // one that has a component (identity directly below a component).
    private void AddNode(EvalContext ctx, ImportedNode node, string path, Mat4d accumulated, string parentComponent)
    {
        var comp = NodeComponents.TryGetValue(path, out var own) ? own : parentComponent;
        // Nodes without their own component (when the tree was flattened) bake the placement into geometry.
        var bake = NodeComponents.ContainsKey(path) ? Mat4d.Identity : accumulated * node.Transform;
        foreach (var b in node.Bodies)
        {
            if (b.Shape != null)
            {
                var s = bake.IsIdentity ? b.Shape : ctx.Kernel.Transform(b.Shape, bake);
                var body = ctx.AddBody(s, comp, color: b.Color, name: b.Name.Length > 0 ? b.Name : node.Name);
                // (set before anything else sees the body; the references need the body's own tessellation)
                body.SourceFaceColors = FaceColorsOf(ctx, body, b);
                if (b.Note != null) _notes[body.Key] = b.Note;
            }
            else AddMeshBody(ctx, bake.IsIdentity ? b.Mesh : b.Mesh.Transformed(bake), comp, b.Color, b.Name.Length > 0 ? b.Name : node.Name, b.Material, b.Part);
        }
        int i = 0;
        foreach (var child in node.Children) AddNode(ctx, child, $"{path}/{i++}", bake, comp);
    }

    /// <summary>
    /// The file's face colours of an exact body (the import mesh has the shape's face order), held by references to the
    /// faces of the body's own tessellation.
    /// </summary>
    private static List<(TopoRef, Imaging.ColorRgba)>? FaceColorsOf(EvalContext ctx, EvalBody body, ImportedBody source)
    {
        // Face i of the import mesh is face i of the shape, so the indices carry over when the counts agree. Only faces
        // whose colour differs from the body's overall colour are stored; the body colour covers the rest.
        if (!source.Mesh.Faces.Any(f => f.Color != null)) return null;
        var mesh = ctx.MeshOf(body);
        if (mesh.Faces.Count != source.Mesh.Faces.Count) return null;
        var list = new List<(TopoRef, Imaging.ColorRgba)>();
        for (int i = 0; i < mesh.Faces.Count; i++)
            if (source.Mesh.Faces[i].Color is { } c && (source.Color == null || !c.Equals(source.Color.Value))) list.Add((TopoRef.Face(mesh, i), c));
        return list.Count > 0 ? list : null;
    }

    [System.Text.Json.Serialization.JsonIgnore] private IPoseSource? _poseSource;

    private void AddMeshBody(EvalContext ctx, ShapeMesh mesh, string comp, Imaging.ColorRgba? color, string name, Materials.PbrMaterial? material = null, int part = -1)
    {
        if (ConvertMeshes && (ctx.Kernel.Capabilities & KernelCaps.FromMesh) != 0)
        {
            // Textured or vertex-coloured meshes keep the source mesh so the solid's tessellations get its UVs/colours.
            bool appearance = material?.HasTextures == true || mesh.Colors.Count > 0;
            try { ctx.AddBody(ImportCache.FromMesh(ctx.Kernel, mesh), comp, color: color, name: name, material: material, sourceMesh: appearance ? mesh : null); return; }
            catch (KernelException e) { ctx.Warning($"{name}: kept as a mesh ({e.Message})."); }
        }
        // Display meshes of animated files can be re-posed by the animation player.
        ctx.AddReferenceBody(mesh, comp, color, name, material, part >= 0 ? _poseSource : null, part);
    }

    /// <summary>
    /// Creates components in the document mirroring an imported assembly tree (called once when the file is inserted).
    /// Everything goes under one component named after the file: a file with a single top-level product is that
    /// component (its sub-assemblies and parts below it); several top-level products become its children.
    /// <paramref name="imported"/> is null for mesh files (STL/OBJ), whose bodies all go into the file's component.
    /// </summary>
    public void CreateComponents(Document doc, ImportedDocument? imported)
    {
        NodeComponents.Clear();
        var parent = doc.FindComponent(ComponentId)?.Id ?? doc.Root.Id;
        var stem = Path.GetFileNameWithoutExtension(FileName);
        if (string.IsNullOrWhiteSpace(stem)) stem = "Import";
        var name = stem; int k = 2;
        while (doc.Components.Any(c => c.ParentId == parent && c.Name == name)) name = $"{stem} {k++}";
        var roots = imported?.Roots ?? new List<ImportedNode>();
        if (roots.Count == 1) { Create(roots[0], "0", parent, name); return; }
        var file = Add(name, parent, Mat4d.Identity);
        NodeComponents[FileKey] = file.Id;
        int r = 0;
        foreach (var root in roots) Create(root, r++.ToString(), file.Id, null);

        ComponentData Add(string n, string parentId, Mat4d transform)
        {
            var comp = new ComponentData { Id = Util.IdGen.New("c"), Name = n, ParentId = parentId, Transform = transform, IsImported = true };
            doc.Components.Add(comp);
            return comp;
        }

        void Create(ImportedNode node, string path, string parentId, string? asName)
        {
            var comp = Add(asName ?? (string.IsNullOrWhiteSpace(node.Name) ? stem : node.Name), parentId, node.Transform);
            NodeComponents[path] = comp.Id;
            int i = 0;
            foreach (var c in node.Children) Create(c, $"{path}/{i++}", comp.Id, null);
        }
    }

    public override string Summary() => $"Insert {FileName}";
}

/// <summary>Caches expensive imports per attachment so re-evaluation (and undo) does not re-read files.</summary>
public static class ImportCache
{
    private static readonly ConcurrentDictionary<string, ImportedDocument> Docs = new();
    private static readonly ConditionalWeakTableCache MeshShapes = new();

    // Keyed by kernel, attachment id and tessellation options: an attachment's bytes never change, but each kernel
    // makes its own shapes, and bodies the kernel can only take as meshes are triangulated with the options. When the
    // options change, the entries of the same file made with other options are dropped (one tessellation per file
    // stays cached).
    public static ImportedDocument Step(IGeometryKernel kernel, string attachmentId, byte[] bytes, string fileName, TessellationOptions tess)
    {
        var key = StepKey(kernel, attachmentId, tess);
        if (Docs.TryGetValue(key, out var cached)) return cached;
        var file = StepKey(kernel, attachmentId, null);
        foreach (var k in Docs.Keys)
            if (k.StartsWith(file, StringComparison.Ordinal) && k != key) Docs.TryRemove(k, out _);
        return Docs.GetOrAdd(key, _ =>
        {
            var path = AttachmentFiles.Materialize(attachmentId, bytes, Path.GetExtension(fileName));
            var doc = kernel.ImportStep(path, tess);
            doc.FileName = fileName;
            return doc;
        });
    }

    // "kernel|attachment|" then the options (records print all their values); null gives the prefix of every entry
    // of that file.
    private static string StepKey(IGeometryKernel kernel, string attachmentId, TessellationOptions? tess) =>
        $"{kernel.Name}|{attachmentId}|{tess}";

    /// <summary>glTF/GLB import (kernel-independent: meshes, materials, textures).</summary>
    public static ImportedDocument Gltf(string attachmentId, byte[] bytes, string fileName, GltfImportOptions? options = null)
    {
        options ??= new GltfImportOptions();
        return Docs.GetOrAdd($"gltf|{attachmentId}|{options.Animation}|{options.Time.ToString("R", System.Globalization.CultureInfo.InvariantCulture)}",
            _ => GltfReader.Read(bytes, fileName, options));
    }

    /// <summary>Stores an already-read STEP import result in the cache, so a later <see cref="Step"/> call with the same
    /// options returns it without reading the file.</summary>
    public static void Put(IGeometryKernel kernel, string attachmentId, TessellationOptions tess, ImportedDocument doc) => Docs[StepKey(kernel, attachmentId, tess)] = doc;

    public static Shape FromMesh(IGeometryKernel kernel, ShapeMesh mesh) => MeshShapes.Get(kernel, mesh);

    public static void Clear() => Docs.Clear();

    private sealed class ConditionalWeakTableCache
    {
        // Mesh → solid made from it. Weak keys: an entry goes when its mesh is collected. One entry per mesh, so a
        // shape made by another kernel is replaced on the next request.
        private readonly System.Runtime.CompilerServices.ConditionalWeakTable<ShapeMesh, Shape> _table = new();
        public Shape Get(IGeometryKernel kernel, ShapeMesh mesh)
        {
            lock (_table)
            {
                if (_table.TryGetValue(mesh, out var s) && ReferenceEquals(s.Kernel, kernel)) return s;
                s = kernel.FromMesh(mesh);
                _table.AddOrUpdate(mesh, s);
                return s;
            }
        }
    }
}

/// <summary>Writes attachment bytes to a temp file once (kernels import from paths).</summary>
public static class AttachmentFiles
{
    private static readonly string Dir = Path.Combine(Path.GetTempPath(), "TarazedCad", "attachments");

    public static string Materialize(string id, byte[] bytes, string extension)
    {
        Directory.CreateDirectory(Dir);
        // File name = the attachment id reduced to letters and digits. An existing file of the right size is reused
        // (attachments never change); a missing or different-sized one is (re)written.
        var safe = string.Concat(id.Where(char.IsLetterOrDigit));
        var path = Path.Combine(Dir, safe + (string.IsNullOrEmpty(extension) ? ".bin" : extension));
        if (!File.Exists(path) || new FileInfo(path).Length != bytes.Length) File.WriteAllBytes(path, bytes);
        return path;
    }
}
