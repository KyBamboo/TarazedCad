using System.Text.Json.Serialization;
using TarazedCad.Core.Features;
using TarazedCad.Core.Rna;
using TarazedCad.Geometry;
using TarazedCad.Imaging;
using TarazedCad.Mathematics;
using TarazedCad.Util;

namespace TarazedCad.Core.Data;

// The saved data of a design ("DNA").
//
// Blender calls the plain data structures it writes to its .blend files "DNA", and the description layer that lets
// the interface and scripts reach that data by name "RNA". TarazedCad borrows both words. Here "DNA" means the classes in
// this folder, starting with Document: ordinary C# objects holding only what the user decided (parameters, the
// timeline of features with their inputs, components and their placements, body names and appearances, render and
// drawing settings, ...). They hold no computed geometry: solids, meshes, sketch profiles and solved positions are
// rebuilt from this data by the evaluator and kept in Eval.EvalState.
//
// Because the document is just data, three things fall out of one JSON serialisation of it (Serialization.Json):
//   - the .apx file (written by IO.ApxArchive, with binary attachments stored beside the JSON);
//   - undo: each undo step is a compact JSON copy of the whole document, and undo deserialises the earlier copy;
//   - history: every committed state is also kept, compressed, so older versions can be restored.
// Every public property is serialised unless it is marked [JsonIgnore], which marks derived or cached values.
// The [Prop] attributes on some properties are a separate matter: they publish those properties to the property
// system (see Rna/Rna.cs) so dialogs, panels and scripts can edit them by name.

/// <summary>
/// The design document (Blender's Main / Fusion's Design). Everything here is "DNA": plain data that is
/// serialised to JSON for files, undo snapshots and history. Evaluated geometry lives in
/// <see cref="Eval.EvalState"/> and is never stored here.
/// </summary>
public sealed class Document
{
    /// <summary>Version of this JSON layout; a file with a higher version (from a newer TarazedCad) is refused.</summary>
    public const int CurrentFormatVersion = 1;
    public int FormatVersion { get; set; } = CurrentFormatVersion;
    public string Name { get; set; } = "Untitled";
    /// <summary>Unit used when displaying lengths (storage is always mm).</summary>
    public string DisplayLengthUnit { get; set; } = "mm";
    public List<UserParameter> Parameters { get; set; } = new();
    /// <summary>The parametric timeline, in evaluation order.</summary>
    public List<Feature> Features { get; set; } = new();
    /// <summary>Timeline marker: number of active features. -1 = after the last feature (rolled forward).</summary>
    public int Marker { get; set; } = -1;
    /// <summary>
    /// Every component of the assembly as a flat list; the tree is given by <see cref="ComponentData.ParentId"/>.
    /// Exactly one entry, the root, has no parent.
    /// </summary>
    public List<ComponentData> Components { get; set; } = new() { ComponentData.CreateRoot() };
    /// <summary>User overrides for bodies (name, visibility, appearance), keyed by body key.</summary>
    public Dictionary<string, BodyMeta> Bodies { get; set; } = new();
    /// <summary>Render workspace settings (style, resolution, samples, lights).</summary>
    public RenderSetup Render { get; set; } = new();
    /// <summary>Animation export settings (turntables, exploded-view and joint-motion videos).</summary>
    public AnimationSetup Animation { get; set; } = new();
    /// <summary>Text and images projected onto bodies (chip markings, silkscreen, labels, logos).</summary>
    public List<DecalData> Decals { get; set; } = new();
    /// <summary>Saved camera positions (including cameras read from imported glTF files).</summary>
    public List<NamedView> Views { get; set; } = new();
    /// <summary>Section analysis: a plane that cuts the view (and optionally renders) open.</summary>
    public SectionSetting Section { get; set; } = new();
    /// <summary>Engineering drawings: sheets, views, dimensions, title block.</summary>
    public Drawings.DrawingData Drawing { get => _drawing; set { _drawing = value ?? new(); _drawing.Owner = this; } }
    private Drawings.DrawingData _drawing = null!;

    // The drawing is linked back to its design so that a drawing following the design's unit can read it.
    public Document() { Drawing = new(); }
    /// <summary>
    /// Free-form document properties (e.g. Revision, Finish): title-block fields and configuration columns.
    /// </summary>
    public Dictionary<string, string> Metadata { get; set; } = new();
    /// <summary>Next index for automatically named model parameters (d1, d2, ...).</summary>
    public int NextModelParam { get; set; } = 1;
    /// <summary>Per-feature-type counters for default names (Extrude1, Extrude2, ...).</summary>
    public Dictionary<string, int> NameCounters { get; set; } = new();
    /// <summary>Visibility of origin planes/axes and sketches in the viewport.</summary>
    public HashSet<string> HiddenItems { get; set; } = new() { "origin" }; // Fusion hides the origin by default
    /// <summary>
    /// The sheet metal rules of the design (thickness, bend radius, K-factor, reliefs), named by its sheet features.
    /// Empty until the first sheet feature is made.
    /// </summary>
    public List<Sheet.SheetMetalRule> SheetMetalRules { get; set; } = new();

    /// <summary>Exploded view (presentation only; null until the first explode step).</summary>
    public ExplodeData? Explode { get; set; }
    /// <summary>Design variants (configuration table); null until the first configuration or column is added.</summary>
    public ConfigurationTable? Configurations { get; set; }

    /// <summary>
    /// Binary attachments (imported STEP files and similar). Kept out of the JSON so undo snapshots stay
    /// small; persisted by the .apx archive. Append-only during a session.
    /// </summary>
    [JsonIgnore] public Dictionary<string, byte[]> Attachments { get; set; } = new();

    /// <summary>
    /// Features of kinds nothing here knows (an add-on's, read where the add-on is not: the browser version has only Flow),
    /// kept exactly as they were in the file and written back unchanged, in their place, when the design is saved.
    /// They are not worked out here. Not part of undo: every state of the session shares them.
    /// </summary>
    [JsonIgnore] public List<KeptFeature> Kept { get; set; } = new();

    /// <summary>
    /// What is on show of the lanes other than the design's: null = everything (scripts and tests, which have no
    /// window), "" = the design alone, a lane's name = the design and that lane (its workspace is open). It decides
    /// only what is drawn, listed and exported (<see cref="Ops.ExportOp.BodyIsVisible"/>); every lane is evaluated.
    /// Not saved: it is how the design is being looked at, set by the session (<see cref="Session.CadSession.ShownLane"/>).
    /// </summary>
    [JsonIgnore] public string? ShownLane { get; set; }
    /// <summary>The lane of the feature that made a body ("" for the design, and for a body whose feature is gone).</summary>
    public string LaneOf(Eval.EvalBody body) => FindFeature(body.CreatedBy)?.Lane ?? "";

    /// <summary>Index one past the last active feature.</summary>
    [JsonIgnore] public int ActiveCount => Marker < 0 || Marker > Features.Count ? Features.Count : Marker;
    /// <summary>
    /// True while the marker is before the end of the timeline (later features exist but are not evaluated).
    /// </summary>
    [JsonIgnore] public bool IsRolledBack => ActiveCount < Features.Count;

    // Linear scans with exact id comparison; callers that also accept feature names match those case-insensitively.
    public Feature? FindFeature(string id) => Features.FirstOrDefault(f => f.Id == id);
    public T? FindFeature<T>(string id) where T : Feature => Features.FirstOrDefault(f => f.Id == id) as T;
    public int IndexOf(string featureId) => Features.FindIndex(f => f.Id == featureId);
    public ComponentData Root => Components.First(c => c.ParentId == null);
    public ComponentData? FindComponent(string id) => Components.FirstOrDefault(c => c.Id == id);

    /// <summary>
    /// The overrides of a body, created empty on first use (so callers can assign fields straight away).
    /// </summary>
    public BodyMeta Meta(string bodyKey)
    {
        if (!Bodies.TryGetValue(bodyKey, out var m)) Bodies[bodyKey] = m = new BodyMeta { Key = bodyKey };
        return m;
    }

    /// <summary>Generates the next default name for a feature type, e.g. "Extrude3".</summary>
    public string NextName(string baseName)
    {
        NameCounters.TryGetValue(baseName, out var n);
        n++;
        NameCounters[baseName] = n;
        return baseName + n;
    }

    /// <summary>Allocates a model parameter name (d1, d2, ...) that is unused by user or model parameters.</summary>
    public string NextModelParamName()
    {
        var used = new HashSet<string>(Parameters.Select(p => p.Name), StringComparer.OrdinalIgnoreCase);
        foreach (var f in Features)
            foreach (var e in f.Expressions())
                if (e.ParamName != null) used.Add(e.ParamName);
        // The counter only moves forward, so a deleted feature's names (d3) are not handed out again; the loop also
        // skips names a user parameter already took.
        string name;
        do name = "d" + NextModelParam++; while (used.Contains(name));
        return name;
    }

    /// <summary>
    /// Inserts a feature at the timeline marker (Fusion behaviour), assigning id, default name and model
    /// parameter names. Returns the insertion index. The marker advances past the new feature.
    /// </summary>
    public int InsertFeature(Feature f, int? index = null)
    {
        if (string.IsNullOrEmpty(f.Id)) f.Id = IdGen.New("f");
        if (string.IsNullOrEmpty(f.Name)) f.Name = NextName(FeatureRegistry.InfoFor(f.GetType()).DisplayName.Replace(" ", ""));
        foreach (var e in f.Expressions())
            if (e.ParamName == null) e.ParamName = NextModelParamName();
        f.OnInserted(this);
        // What is hidden as it goes in (Feature.HiddenWhenMade): a Join or Cut that chooses its own bodies leaves it alone.
        if (f.HiddenWhenMade == null)
        {
            var hidden = Bodies.Values.Where(m => !m.Visible).Select(m => m.Key).Concat(Components.Where(c => !c.Visible).Select(c => c.Id)).ToList();
            if (hidden.Count > 0) f.HiddenWhenMade = hidden;
        }
        // A feature goes into its own lane: the design's features first, then each add-on workspace's (Flow).
        // Asked for a place outside its lane (the marker stands in another one), it takes the nearest end of its own.
        var (start, count) = LaneRange(f.Lane);
        var at = Math.Clamp(index ?? f.PreferredIndex(this) ?? ActiveCount, start, start + count);
        Features.Insert(at, f);
        // When rolled back, the marker moves to just after the new feature (or one further along when the feature went
        // in before it, so the same features stay active); reaching the end normalises to -1 ("at the end") so later
        // appends stay active.
        if (Marker >= 0) Marker = at < Marker ? Marker + 1 : Math.Min(at + 1, Features.Count);
        if (Marker == Features.Count) Marker = -1;
        return at;
    }

    /// <summary>
    /// Where a lane's features stand in <see cref="Features"/>: the index of its first and how many there are. The
    /// features of a lane are always together, the design's ("") first. A lane with none yet starts where its first
    /// feature would go: after the design for the design, at the end for any other.
    /// </summary>
    public (int Start, int Count) LaneRange(string lane)
    {
        int first = Features.FindIndex(f => f.Lane == lane);
        if (first >= 0) return (first, Features.Count(f => f.Lane == lane));
        return (lane.Length == 0 ? 0 : Features.Count, 0);
    }

    /// <summary>
    /// Puts the features in lane order (the design's first, then each other lane in the order it first appears),
    /// keeping the order within a lane. A design saved before lanes existed has them mixed; nothing else does. A
    /// feature of the design never takes an input from another lane, so moving the other lanes behind it changes no
    /// result. Returns whether anything moved; if it did, the marker goes to the end.
    /// </summary>
    public bool SortLanes()
    {
        var lanes = new List<string> { "" };
        foreach (var f in Features) if (!lanes.Contains(f.Lane)) lanes.Add(f.Lane);
        if (lanes.Count == 1) return false;
        var sorted = Features.OrderBy(f => lanes.IndexOf(f.Lane)).ToList();   // OrderBy is stable
        if (sorted.SequenceEqual(Features)) return false;
        Features = sorted;
        Marker = -1;
        return true;
    }

    /// <summary>Removes a feature; the marker shifts so the same features stay active.</summary>
    public void RemoveFeature(string id)
    {
        var i = IndexOf(id);
        if (i < 0) return;
        Features.RemoveAt(i);
        if (Marker > i) Marker--;
        if (Marker >= Features.Count) Marker = -1;
    }
}

/// <summary>User parameter (Fusion "Change Parameters" dialog).</summary>
public sealed class UserParameter
{
    [Prop("Name", Subtype = PropSubtype.Name)] public string Name { get; set; } = "";
    [Prop("Expression")] public string Expression { get; set; } = "0";
    /// <summary>
    /// What the expression must evaluate to; a bare number is taken as mm for lengths, degrees for angles.
    /// </summary>
    [Prop("Unit")] public UnitKind Unit { get; set; } = UnitKind.Length;
    [Prop("Comment")] public string Comment { get; set; } = "";
    [Prop("Favorite")] public bool Favorite { get; set; }
    /// <summary>Evaluated value in base units (mm, radians), filled in by each recompute; not saved.</summary>
    [JsonIgnore] public double Value { get; set; } = double.NaN;
    [JsonIgnore] public string? Error { get; set; }
}

/// <summary>A component (with its single occurrence transform) in the assembly tree.</summary>
public sealed class ComponentData
{
    public string Id { get; set; } = "";
    [Prop("Name", Subtype = PropSubtype.Name)] public string Name { get; set; } = "";
    /// <summary>Id of the parent component; null only for the root.</summary>
    public string? ParentId { get; set; }
    /// <summary>Occurrence placement relative to the parent component.</summary>
    /// <remarks>
    /// Maps this component's coordinates (mm) to the parent's, column-vector convention:
    /// p_parent = Transform * p_local.
    /// Joints may replace it with a solved placement in the evaluated state.
    /// </remarks>
    public Mat4d Transform { get; set; } = Mat4d.Identity;
    [Prop("Visible")] public bool Visible { get; set; } = true;
    /// <summary>Grounded components stay where they are; joints move the other components to them (the root is always grounded).</summary>
    [Prop("Grounded", Description = "Fixed in place: joints move the other components to it.")] public bool Grounded { get; set; }
    /// <summary>True when the component came from an import (its bodies are reference geometry unless converted).</summary>
    public bool IsImported { get; set; }

    public static ComponentData CreateRoot() => new() { Id = "root", Name = "Root", ParentId = null };
}

/// <summary>User overrides stored per body key.</summary>
/// <remarks>
/// Bodies themselves are not saved (they are recomputed from the timeline), so anything the user sets on a body lives
/// here, keyed by the body's key, and is looked up by that key wherever the body is drawn, exported or listed.
/// </remarks>
public sealed class BodyMeta
{
    public string Key { get; set; } = "";
    [Prop("Name", Subtype = PropSubtype.Name)] public string? Name { get; set; }
    [Prop("Visible")] public bool Visible { get; set; } = true;
    /// <summary>False = clicks in the 3D viewport pass through the body (it is drawn but not picked).</summary>
    [Prop("Selectable")] public bool Selectable { get; set; } = true;
    /// <summary>Material library name; null = component default.</summary>
    [Prop("Appearance", Subtype = PropSubtype.Material)] public string? Material { get; set; }
    /// <summary>Optional tint overriding the material base colour.</summary>
    public ColorRgba? Color { get; set; }
    [Prop("Opacity", Min = 0, Max = 1, Subtype = PropSubtype.Factor)] public double Opacity { get; set; } = 1;
    /// <summary>
    /// Faces of the body that are painted on their own (a material or a colour for single faces); null = none. The
    /// list is replaced, never changed in place, when paint is added or removed, so its identity tells a changed list
    /// from the same one (see <see cref="RenderBridge.FaceAppearance"/>).
    /// </summary>
    public List<FacePaint>? FacePaint { get; set; }
}

/// <summary>
/// Paint on one face of a body: where the face was when it was painted, and what it is painted with.
/// </summary>
/// <remarks>
/// Bodies are worked out again from the timeline and their faces renumbered, so the paint cannot hold on to a face
/// object. It keeps what is needed to find the face again in the body's own coordinates: the face's number, centre
/// and normal (<see cref="Face"/>), the surface it lies on (<see cref="Kind"/>, <see cref="Origin"/>,
/// <see cref="Direction"/>, <see cref="Radius"/>), a few points on it (<see cref="Points"/>) and the body's box at the
/// time (<see cref="BoxMin"/>, <see cref="BoxMax"/>). <see cref="RenderBridge.FaceAppearance"/> has the rule.
/// </remarks>
public sealed class FacePaint
{
    public TopoRef Face { get; set; }
    public SurfaceKind Kind { get; set; } = SurfaceKind.Other;
    public Vec3d Origin { get; set; }
    public Vec3d Direction { get; set; }
    public double Radius { get; set; }
    /// <summary>Up to twelve points spread over the face (in its triangles).</summary>
    public List<Vec3d> Points { get; set; } = new();
    public Vec3d BoxMin { get; set; }
    public Vec3d BoxMax { get; set; }
    /// <summary>Material library name; null = a plain colour (<see cref="Color"/>).</summary>
    public string? Material { get; set; }
    /// <summary>The plain colour, or with a material its tint; null = the material's own colour.</summary>
    public ColorRgba? Color { get; set; }

    /// <summary>The same paint for a body moved by <paramref name="m"/> (copies, patterns, a body moved to a component).</summary>
    public FacePaint Moved(Mat4d m)
    {
        // The box of the moved box's eight corners.
        var box = new Box3d(BoxMin, BoxMax).Transformed(m);
        return new FacePaint
        {
            Face = new TopoRef(Face.Kind, Face.Index, m.TransformPoint(Face.Hint), m.TransformNormal(Face.HintDir).Normalized()),
            Kind = Kind, Origin = m.TransformPoint(Origin),
            Direction = Kind == SurfaceKind.Plane ? m.TransformNormal(Direction).Normalized() : m.TransformVector(Direction).Normalized(),
            // (a placement does not scale; a scaled copy is found again by its place in the box, not by its radius)
            Radius = Radius, Points = Points.Select(m.TransformPoint).ToList(), BoxMin = box.Min, BoxMax = box.Max, Material = Material, Color = Color,
        };
    }

    /// <summary>What the paint is, as people read it: "Gold", "#FAA84D", "Gold tinted #FAA84D".</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string Label => Material != null ? (Color is { } t ? $"{Material} tinted {t.ToHex()}" : Material) : (Color ?? ColorRgba.White).ToHex();
}

/// <summary>Side of a body's bounding box a decal is placed on (looking at that side from outside).</summary>
public enum DecalSide { Top, Bottom, Front, Back, Left, Right }

/// <summary>Surface finish of a decal's artwork.</summary>
public enum DecalFinish
{
    /// <summary>Screen-printed ink (silkscreen, pad print): satin, non-metallic.</summary>
    Ink,
    /// <summary>Laser marking on a moulded package: rough, light grey by colour.</summary>
    LaserMark,
    /// <summary>Laser engraving through anodising: bright, slightly metallic.</summary>
    Engrave,
    /// <summary>Glossy printed label.</summary>
    Gloss,
    /// <summary>Flat matte print.</summary>
    Matte,
    /// <summary>Metallic foil or plating (gold, silver by colour).</summary>
    Foil,
}

/// <summary>Font family used for text decals.</summary>
public enum DecalFont { Sans, Mono }

/// <summary>
/// A decal: text or an image projected onto one side of a body (Fusion's Insert → Decal). Placement is relative to the
/// body's bounding box so it follows parametric changes: the artwork is centred on the chosen side, moved by the offsets
/// along that side's right/up directions and rotated about its normal. It is pure appearance — geometry is unchanged.
/// </summary>
public sealed class DecalData
{
    public string Id { get; set; } = "";
    [Prop("Name", Subtype = PropSubtype.Name)] public string Name { get; set; } = "Decal";
    /// <summary>Body the decal is applied to.</summary>
    public string BodyKey { get; set; } = "";
    [Prop("Visible")] public bool Visible { get; set; } = true;
    [Prop("Text", Description = "Text to print (\\n starts a new line). Ignored when an image is attached.", ShowIf = "!ImageFileName")] public string Text { get; set; } = "";
    /// <summary>Attachment id of an image (PNG/JPEG) used instead of text.</summary>
    public string? ImageAttachment { get; set; }
    [Prop("Image", ReadOnly = true, ShowIf = "ImageFileName")] public string? ImageFileName { get; set; }
    [Prop("Font", ShowIf = "!ImageFileName")] public DecalFont Font { get; set; } = DecalFont.Sans;
    [Prop("Side")] public DecalSide Side { get; set; } = DecalSide.Top;
    [Prop("Offset X", Subtype = PropSubtype.Distance, Min = -1e6, Max = 1e6, Description = "Along the side's right direction.")] public double OffsetX { get; set; }
    [Prop("Offset Y", Subtype = PropSubtype.Distance, Min = -1e6, Max = 1e6, Description = "Along the side's up direction.")] public double OffsetY { get; set; }
    [Prop("Height", Subtype = PropSubtype.Distance, Min = 0.01, Max = 1e5, Description = "Text: capital-letter height of one line. Image: height of the image.")] public double Size { get; set; } = 2;
    [Prop("Width", Subtype = PropSubtype.Distance, Min = 0, Max = 1e5, Description = "0 keeps the artwork's proportions; otherwise stretches or condenses it to this width.")] public double Width { get; set; }
    // Radians (base unit of angle properties); the ±1000 limit is about ±159 turns, i.e. effectively unlimited.
    [Prop("Rotation", Subtype = PropSubtype.Angle, Min = -1e3, Max = 1e3)] public double Rotation { get; set; }
    [Prop("Color", Subtype = PropSubtype.Color)] public ColorRgba Color { get; set; } = ColorRgba.White;
    [Prop("Finish")] public DecalFinish Finish { get; set; } = DecalFinish.Ink;
    [Prop("Opacity", Min = 0, Max = 1, Subtype = PropSubtype.Factor)] public double Opacity { get; set; } = 1;
    [Prop("Depth", Subtype = PropSubtype.Distance, Min = 0, Max = 1e5, Description = "How far below the side surfaces still receive the decal (raise it for curved or stepped surfaces).")] public double Depth { get; set; } = 0.5;

    public DecalData Clone() => (DecalData)MemberwiseClone();
}

/// <summary>Render workspace settings saved with the design.</summary>
public sealed class RenderSetup
{
    // ---- basic
    [Prop("Style", Description = "Realistic (path traced), Clay, or an illustrated look: Cartoon, Technical, Blueprint, Sketch.")]
    public Rendering.RenderStyle Style { get; set; } = Rendering.RenderStyle.Realistic;
    // Quality is a view of Samples, not stored: the four presets map to fixed sample counts (32/128/512/2048) and any
    // other count reads back as Custom. Setting Custom leaves Samples alone.
    [JsonIgnore]
    [Prop("Quality", Description = "Draft, Medium, High or Final (samples per pixel). Custom: set Samples under Advanced.")]
    public RenderQuality Quality
    {
        get => Samples switch { 32 => RenderQuality.Draft, 128 => RenderQuality.Medium, 512 => RenderQuality.High, 2048 => RenderQuality.Final, _ => RenderQuality.Custom };
        set { if (value != RenderQuality.Custom) Samples = SamplesFor(value); }
    }
    [Prop("Environment", Hidden = true)] public string Environment { get; set; } = "Photo Booth";
    [Prop("Width", Min = 16, Max = 8192, Subtype = PropSubtype.Pixel)] public int Width { get; set; } = 1280;
    [Prop("Height", Min = 16, Max = 8192, Subtype = PropSubtype.Pixel)] public int Height { get; set; } = 800;
    [Prop("Brightness", Min = 0.01, Max = 100, Step = 0.05, ShowIf = "Style=Realistic|Clay", Description = "Exposure multiplier (re-tones the finished image, no re-render).")]
    public double Exposure { get; set; } = 1.0;
    /// <summary>
    /// Main light azimuth (radians) relative to the camera: 0 = from the camera's side, negative = from the left,
    /// ±π = from behind. Null = the style's default (illustrated: −45°) or the studio preset's key light.
    /// Realistic and Clay turn the whole soft-box rig with it. Set with the light ball in Render Settings.
    /// </summary>
    [Prop("Light Angle", Subtype = PropSubtype.Angle, Hidden = true)] public double? LightAngle { get; set; }
    /// <summary>Main light elevation above the horizontal (radians); null = the style's (45°) or the preset's. Realistic and Clay tilt the rig.</summary>
    [Prop("Light Height", Subtype = PropSubtype.Angle, Hidden = true)] public double? LightHeight { get; set; }

    // ---- style options (one object per style, so each keeps its own colours)
    [Prop("Clay", Hidden = true)] public ClayStyleSetup Clay { get; set; } = new();
    [Prop("Cartoon", Hidden = true)] public CartoonStyleSetup Cartoon { get; set; } = new();
    [Prop("Technical", Hidden = true)] public TechnicalStyleSetup Technical { get; set; } = new();
    [Prop("Blueprint", Hidden = true)] public BlueprintStyleSetup Blueprint { get; set; } = new();
    [Prop("Sketch", Hidden = true)] public SketchStyleSetup Sketch { get; set; } = new();

    // ---- advanced
    [Prop("Samples", Min = 1, Max = 100000, Group = "Advanced", Description = "Path-traced samples per pixel (illustrated styles use about 1.5·√samples anti-aliasing samples).")]
    public int Samples { get; set; } = 128;
    [Prop("Max Bounces", Min = 1, Max = 64, Group = "Advanced", ShowIf = "Style=Realistic|Clay")] public int MaxBounces { get; set; } = 8;
    [Prop("Tone Mapping", Group = "Advanced", ShowIf = "Style=Realistic|Clay")] public Imaging.ToneMapping ToneMapping { get; set; } = Imaging.ToneMapping.Filmic;
    [Prop("Denoise", Group = "Advanced", ShowIf = "Style=Realistic|Clay")] public bool Denoise { get; set; } = true;
    [Prop("Device", Group = "Advanced", ShowIf = "Style=Realistic|Clay", Description = "Where the path tracer runs. Auto: whichever of CPU and GPU is faster on this computer, timed on the first render of a scene this size (the status line says which and by how much); GPU: the GPU (OpenGL 4.3 compute), falling back to the CPU with the reason in the status line; CPU: always the processor.")]
    public Rendering.RenderDevice Device { get; set; } = Rendering.RenderDevice.Auto;
    [Prop("Transparent Background", Group = "Advanced")] public bool TransparentBackground { get; set; }
    /// <summary>Legacy rig rotation (radians); <see cref="LightAngle"/> replaces it when set.</summary>
    [Prop("Environment Rotation", Subtype = PropSubtype.Angle, Hidden = true)] public double EnvironmentRotation { get; set; }
    [Prop("Ground Reflections", Min = 0, Max = 1, Subtype = PropSubtype.Factor, Group = "Advanced", ShowIf = "Style=Realistic|Clay")] public double FloorReflectivity { get; set; } = -1; // -1 = preset default
    [Prop("Scene Lights", Group = "Advanced", ShowIf = "Style=Realistic|Clay", Description = "Light renders with the lamps of imported files (glTF lights) in addition to the studio.")] public bool SceneLights { get; set; } = true;
    [Prop("Scene Light Scale", Min = 0, Max = 1e6, Step = 0.1, Group = "Advanced", Description = "Brightness multiplier for imported lamps (glTF candela/lux are mapped so 1000 lux ≈ a bright studio).", ShowIf = "SceneLights&Style=Realistic|Clay")] public double SceneLightScale { get; set; } = 1;
    [Prop("Floor Gap", Min = 0, Max = 1e5, Subtype = PropSubtype.Distance, Group = "Advanced", Description = "Lowers the studio floor below the model (floating product or exploded-view shots); 0 = the model stands on the floor.")] public double FloorGap { get; set; }
    [Prop("Section Cut", Group = "Advanced", Description = "When a section analysis is on, renders show the cut too (cutaway shots).")] public bool ApplySection { get; set; } = true;
    [Prop("Depth of Field", Group = "Advanced")] public bool DepthOfField { get; set; }
    [Prop("Aperture", Min = 0, Max = 50, Subtype = PropSubtype.Distance, ShowIf = "DepthOfField", Group = "Advanced")] public double Aperture { get; set; } = 2;
    [Prop("Crease Angle", Subtype = PropSubtype.Angle, Min = 0.0175, Max = 3.12, Group = "Advanced", ShowIf = "Style=Cartoon|Technical|Blueprint|Sketch", Description = "Lines where faces meet at more than this angle.")]
    public double CreaseAngle { get; set; } = 30 * Math.PI / 180;
    [Prop("Tangent Edges", Group = "Advanced", ShowIf = "Style=Cartoon|Technical|Blueprint|Sketch", Description = "Also draw lighter lines where faces meet smoothly (fillet boundaries).")]
    public bool TangentEdges { get; set; }
    [Prop("Light Follows Camera", Group = "Advanced", ShowIf = "Style=Cartoon|Technical|Blueprint|Sketch", Description = "The light keeps its place relative to the view as you orbit (off: fixed in the world, angle measured from the front view).")]
    public bool LightFollowsCamera { get; set; } = true;

    /// <summary>Default light of the illustrated styles: from the front-left, 45° up.</summary>
    public const double IllustratedLightAngle = -45 * Math.PI / 180, IllustratedLightHeight = 45 * Math.PI / 180;

    /// <summary>
    /// Where the main light is (radians, relative to the camera) for the current style: the set angles, else the
    /// illustrated default or the studio preset's key light. Null when the preset has no main light.
    /// </summary>
    public (double Angle, double Height)? EffectiveLight()
    {
        if (Rendering.RenderStyles.IsIllustrated(Style)) return (LightAngle ?? IllustratedLightAngle, LightHeight ?? IllustratedLightHeight);
        // Realistic and Clay: build the studio preset with the overrides applied and ask it where its key light is.
        // An unknown preset name throws ArgumentException; that is reported as "no main light".
        Rendering.PhotoBoxEnvironment env;
        try { env = Rendering.PhotoBoxEnvironment.Create(Environment); }
        catch (ArgumentException) { return null; }
        env.EnvironmentRotation = EnvironmentRotation; env.KeyAzimuth = LightAngle; env.KeyElevation = LightHeight;
        return env.KeyAngles();
    }

    public static int SamplesFor(RenderQuality q) => q switch { RenderQuality.Draft => 32, RenderQuality.High => 512, RenderQuality.Final => 2048, _ => 128 };

    /// <summary>The render-layer parameters of the current style.</summary>
    public Rendering.StyleOptions StyleOptions()
    {
        // The renderer takes float degrees; settings here are double radians.
        var o = new Rendering.StyleOptions
        {
            CreaseAngle = (float)(CreaseAngle * 180 / Math.PI), TangentEdges = TangentEdges, LightFollowsCamera = LightFollowsCamera,
            LightAzimuth = (float)((LightAngle ?? IllustratedLightAngle) * 180 / Math.PI),
            LightElevation = (float)((LightHeight ?? IllustratedLightHeight) * 180 / Math.PI),
        };
        switch (Style)
        {
            case Rendering.RenderStyle.Clay: o.ClayColor = Clay.Color; o.KeepGlass = Clay.KeepGlass; break;
            case Rendering.RenderStyle.Cartoon:
                o.LineWidth = (float)Cartoon.LineWidth; o.ShadeBands = Cartoon.ShadeBands; o.Shadows = Cartoon.Shadows; o.Highlights = Cartoon.Highlights;
                o.ShadowBrightness = (float)Cartoon.ShadowBrightness;
                o.Background = Cartoon.Background; o.LineColor = Cartoon.LineColor; break;
            case Rendering.RenderStyle.Technical:
                o.LineWidth = (float)Technical.LineWidth; o.Shading = (float)Technical.Shading; o.Background = Technical.Background; o.LineColor = Technical.LineColor; break;
            case Rendering.RenderStyle.Blueprint:
                o.LineWidth = (float)Blueprint.LineWidth; o.Grid = Blueprint.Grid; o.Background = Blueprint.Paper; o.LineColor = Blueprint.LineColor; break;
            case Rendering.RenderStyle.Sketch:
                o.LineWidth = (float)Sketch.LineWidth; o.Hatching = (float)Sketch.Hatching; o.ColoredPencil = Sketch.ColoredPencil; o.Shadows = Sketch.Shadows;
                o.Background = Sketch.Paper; o.LineColor = Sketch.LineColor; break;
        }
        return o;
    }

    /// <summary>The options object shown under the style (null for Realistic).</summary>
    public object? StyleSetupObject => Style switch
    {
        Rendering.RenderStyle.Clay => Clay, Rendering.RenderStyle.Cartoon => Cartoon, Rendering.RenderStyle.Technical => Technical,
        Rendering.RenderStyle.Blueprint => Blueprint, Rendering.RenderStyle.Sketch => Sketch, _ => null,
    };
}

public enum RenderQuality { Draft, Medium, High, Final, Custom }

public sealed class ClayStyleSetup
{
    [Prop("Clay Color", Subtype = PropSubtype.Color)] public ColorRgba Color { get; set; } = ColorRgba.FromHex("#D9D2C5");
    [Prop("Keep Glass", Description = "Transparent parts stay glass instead of turning to clay.")] public bool KeepGlass { get; set; } = true;
}

public sealed class CartoonStyleSetup
{
    [Prop("Shade Bands", Min = 2, Max = 6, Description = "Hard light levels from shadow to full light.")] public int ShadeBands { get; set; } = 3;
    [Prop("Outline Width", Min = 0, Max = 20, Step = 0.25, Description = "Ink line width in pixels (at 800 px image height; scales with the image).")] public double LineWidth { get; set; } = 2.5;
    [Prop("Shadows", Description = "Ray-traced cast shadows on the parts and the ground.")] public bool Shadows { get; set; } = true;
    [Prop("Shadow Tone", Min = 0, Max = 1, Subtype = PropSubtype.Factor, Description = "How light the shadow band is (0 = black).")] public double ShadowBrightness { get; set; } = 0.42;
    [Prop("Highlights", Description = "Hard white highlights on glossy materials.")] public bool Highlights { get; set; } = true;
    [Prop("Background", Subtype = PropSubtype.Color)] public ColorRgba Background { get; set; } = ColorRgba.FromHex("#F3F1EC");
    [Prop("Line Color", Subtype = PropSubtype.Color)] public ColorRgba LineColor { get; set; } = ColorRgba.FromHex("#1B1A1F");
}

public sealed class TechnicalStyleSetup
{
    [Prop("Line Width", Min = 0, Max = 20, Step = 0.25)] public double LineWidth { get; set; } = 2.0;
    [Prop("Shading", Min = 0, Max = 1, Subtype = PropSubtype.Factor, Description = "Cool-to-warm shading; 0 = flat material colours.")] public double Shading { get; set; } = 1;
    [Prop("Background", Subtype = PropSubtype.Color)] public ColorRgba Background { get; set; } = ColorRgba.White;
    [Prop("Line Color", Subtype = PropSubtype.Color)] public ColorRgba LineColor { get; set; } = ColorRgba.FromHex("#121212");
}

public sealed class BlueprintStyleSetup
{
    [Prop("Line Width", Min = 0, Max = 20, Step = 0.25)] public double LineWidth { get; set; } = 1.6;
    [Prop("Grid")] public bool Grid { get; set; } = true;
    [Prop("Paper", Subtype = PropSubtype.Color)] public ColorRgba Paper { get; set; } = ColorRgba.FromHex("#1C4C8C");
    [Prop("Line Color", Subtype = PropSubtype.Color)] public ColorRgba LineColor { get; set; } = ColorRgba.FromHex("#F2F7FF");
}

public sealed class SketchStyleSetup
{
    [Prop("Line Width", Min = 0, Max = 20, Step = 0.25)] public double LineWidth { get; set; } = 1.8;
    [Prop("Hatching", Min = 0, Max = 1, Subtype = PropSubtype.Factor, Description = "Cross-hatching density in the shade; 0 = outlines only.")] public double Hatching { get; set; } = 0.6;
    [Prop("Shadows", Description = "Hatch cast shadows too.")] public bool Shadows { get; set; } = true;
    [Prop("Colored Pencil", Description = "Hatch in the material colours instead of graphite.")] public bool ColoredPencil { get; set; }
    [Prop("Paper", Subtype = PropSubtype.Color)] public ColorRgba Paper { get; set; } = ColorRgba.FromHex("#F5F0E4");
    [Prop("Line Color", Subtype = PropSubtype.Color)] public ColorRgba LineColor { get; set; } = ColorRgba.FromHex("#2E2D33");
}

/// <summary>
/// Section analysis plane. The base plane is an origin plane (XY, XZ, YZ) or a custom plane (a face or construction
/// plane); the cut sits <see cref="Offset"/> along its normal and removes the side the (possibly flipped) normal points to.
/// </summary>
public sealed class SectionSetting
{
    public bool Enabled { get; set; }
    /// <summary>XY, XZ, YZ or Custom.</summary>
    public string Plane { get; set; } = "XZ";
    /// <summary>
    /// Point on a Custom base plane (world, mm); ignored for the origin planes, which pass through 0,0,0.
    /// </summary>
    public Vec3d Origin { get; set; }
    /// <summary>Normal of a Custom base plane (world); ignored for the origin planes.</summary>
    public Vec3d Normal { get; set; } = -Vec3d.UnitY;
    /// <summary>Signed distance (mm) of the cut from the base plane, along the unflipped base normal.</summary>
    public double Offset { get; set; }
    public bool Flip { get; set; }
    /// <summary>Fill the cut with solid caps (hatched in the viewport).</summary>
    public bool Caps { get; set; } = true;

    /// <summary>Normal of the base plane (before flipping).</summary>
    [JsonIgnore] public Vec3d BaseNormal => Plane switch
    {
        "XY" => Frame3d.XY.ZDir, "XZ" => Frame3d.XZ.ZDir, "YZ" => Frame3d.YZ.ZDir,
        _ => Normal.IsZero() ? Vec3d.UnitZ : Normal.Normalized(),
    };
    [JsonIgnore] public Vec3d BaseOrigin => Plane is "XY" or "XZ" or "YZ" ? Vec3d.Zero : Origin;

    /// <summary>The cutting plane; its normal points at the removed side.</summary>
    [JsonIgnore] public Plane3d CutPlane
    {
        get
        {
            var n = BaseNormal;
            var p = BaseOrigin + n * Offset;
            return new Plane3d(p, Flip ? -n : n);
        }
    }

    public SectionSetting Clone() => (SectionSetting)MemberwiseClone();
}

/// <summary>A saved camera: eye and target points (world, mm), up direction and lens.</summary>
public sealed class NamedView
{
    public string Name { get; set; } = "";
    public Vec3d Eye { get; set; }
    public Vec3d Target { get; set; }
    public Vec3d Up { get; set; } = Vec3d.UnitZ;
    public bool Orthographic { get; set; }
    /// <summary>Vertical field of view in radians (0.6 rad ≈ 34°).</summary>
    public double FovY { get; set; } = 0.6;
}

/// <summary>A feature kept as it was in the file (see <see cref="Document.Kept"/>): its JSON, and the feature it came after.</summary>
/// <param name="After">The id of the feature before it in the file (null: it was the first).</param>
public sealed record KeptFeature(string? After, string Json, string Name, string Kind);
