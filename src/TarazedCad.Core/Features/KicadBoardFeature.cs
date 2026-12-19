using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json.Serialization;
using TarazedCad.Core.Data;
using TarazedCad.Core.Eval;
using TarazedCad.Core.Expressions;
using TarazedCad.Core.IO.Kicad;
using TarazedCad.Core.Rna;
using TarazedCad.Geometry;
using TarazedCad.Imaging;
using TarazedCad.Kernel;
using TarazedCad.Mathematics;
using TarazedCad.Sketching;

namespace TarazedCad.Core.Features;

/// <summary>Extra commands a feature offers in its context menu (the UI calls the operator with feature = the feature id).</summary>
public interface IFeatureCommands
{
    IEnumerable<(string Label, string Operator, string Icon)> Commands { get; }
}

/// <summary>Which KiCad point becomes the world origin.</summary>
public enum KicadOrigin
{
    /// <summary>Centre of the board outline's bounding box when the board was inserted (kept on updates).</summary>
    BoardCenter,
    /// <summary>The drill/place file origin (setup aux_axis_origin).</summary>
    AuxOrigin,
    GridOrigin,
    /// <summary>KiCad's page origin (raw file coordinates, Y flipped).</summary>
    PageOrigin,
}

/// <summary>
/// A KiCad 6+ board (.kicad_pcb) inserted as live mechanical reference. Evaluates into the board body (Edge.Cuts outline
/// extruded to the board thickness with its drill holes, solder-mask colour), a component per footprint with its STEP
/// or VRML models placed with KiCad's offset/scale/rotation conventions (courtyard placeholder boxes for missing
/// models), and named references for enclosure features: "Outline Top"/"Outline Bottom" sketches, "Board Top"/"Board
/// Bottom" planes, an axis and a sketch per mounting hole ("H1") and per connector ("J1", at the mating face, facing
/// outward), and a "Mounting Holes" point sketch. The board file and the models are embedded in the design;
/// <c>insert.kicad_resync</c> re-reads them, keeping component and reference names so dependent features recompute.
/// </summary>
[Feature("kicad_board", "KiCad Board", Category = "Insert", Icon = "pcb", Order = 12, Hidden = true,
    Description = "A KiCad board inserted from a .kicad_pcb file: board body, footprint components, outline sketches and mounting-hole and connector references.")]
public sealed class KicadBoardFeature : Feature, IDialogNote, IFeatureCommands
{
    public string AttachmentId { get; set; } = "";
    [Prop("File", ReadOnly = true, Order = -60)] public string FileName { get; set; } = "";
    [Prop("Source", ReadOnly = true, Order = -59, Description = "The board file on disk that Update from File reads.")] public string SourcePath { get; set; } = "";
    [Prop("Origin", ReadOnly = true, Order = -58, Description = "KiCad point placed at the design origin (change it with Update from File).")]
    public KicadOrigin OriginMode { get; set; } = KicadOrigin.BoardCenter;
    /// <summary>KiCad board coordinates placed at the world origin (fixed when inserted, so updates keep positions).</summary>
    public Vec2d Origin { get; set; }
    /// <summary>Component holding the board body; footprint components are its children.</summary>
    public string BoardComponentId { get; set; } = "";
    /// <summary>Footprint key (UUID, else reference) → component id.</summary>
    public Dictionary<string, string> FootprintComponents { get; set; } = new();

    public override IEnumerable<string> OwnedComponents() =>
        (BoardComponentId.Length > 0 ? new[] { BoardComponentId } : Array.Empty<string>()).Concat(FootprintComponents.Values);

    public override void ReleaseComponents(ISet<string> ids)
    {
        foreach (var k in FootprintComponents.Where(kv => ids.Contains(kv.Value)).Select(kv => kv.Key).ToList()) FootprintComponents.Remove(k);
    }
    /// <summary>Model path as written in the board file → attachment holding the model file found for it.</summary>
    public Dictionary<string, string> ModelAttachments { get; set; } = new();
    /// <summary>Model path → file the model was read from (for the report).</summary>
    public Dictionary<string, string> ModelSources { get; set; } = new();
    /// <summary>Model paths that were not found when the board was last read.</summary>
    public List<string> MissingModels { get; set; } = new();
    /// <summary>Reference keys seen so far (new ones start hidden, except axes).</summary>
    public List<string> KnownReferences { get; set; } = new();
    /// <summary>Last write time (UTC) of the source file when it was read.</summary>
    public DateTime? SourceTime { get; set; }

    [Prop("Components", Order = 0, Description = "A component per footprint with its 3D models (or placeholders).")] public bool Components { get; set; } = true;
    [Prop("Placeholders", Order = 1, ShowIf = "Components", Description = "Boxes from the courtyard (else fab layer or pads) for footprints whose 3D model is missing.")]
    public bool Placeholders { get; set; } = true;
    [Prop("Placeholder Height", Subtype = PropSubtype.Distance, Order = 2, ShowIf = "Components", Description = "0 = half the smaller courtyard side (like KiCad's placeholder).")]
    public Expr PlaceholderHeight { get; set; } = "0 mm";
    [Prop("Minimum Hole", Subtype = PropSubtype.Distance, Order = 3, Description = "Smaller drills are not cut into the board body (mounting holes always are).")]
    public Expr MinHole { get; set; } = "0.6 mm";
    [Prop("Vias", Order = 4, Description = "Also drill the through vias (many small holes: slower).")] public bool Vias { get; set; }
    [Prop("Copper Pads", Order = 5, Description = "Show pad copper (ENIG) on both faces: display only, for renders.")] public bool CopperPads { get; set; }
    [Prop("Connector Prefixes", Order = 5, Description = "Reference prefixes (comma-separated) whose footprints get a connector axis and sketch, e.g. J, P.")]
    public string ConnectorPrefixes { get; set; } = "J,P";
    [Prop("3D Model Folders", Order = 6, Description = "Folders for ${KICAD*_3DMODEL_DIR} model paths, ';'-separated. The board's folder and the KICAD*_3DMODEL_DIR environment variables are searched too. Run Update from File after changing it.")]
    public string ModelFolders { get; set; } = "";

    [JsonIgnore] public IEnumerable<(string Label, string Operator, string Icon)> Commands => new[] { ("Update from File", "insert.kicad_resync", "refresh") };

    public override string? MissingInput() => string.IsNullOrEmpty(AttachmentId) ? "No board file attached." : null;

    public override string Summary() => $"KiCad board {FileName}";

    [JsonIgnore]
    public string? DialogNote
    {
        get
        {
            var parts = new List<string>();
            if (SourceTime is { } t) parts.Add($"Read {t.ToLocalTime():yyyy-MM-dd HH:mm}.");
            if (ModelAttachments.Count > 0) parts.Add($"{ModelAttachments.Count} 3D model file(s) embedded.");
            if (MissingModels.Count > 0)
                parts.Add($"Missing models ({MissingModels.Count}, placeholders): " + string.Join(", ", MissingModels.Select(Path.GetFileName).Take(6)) + (MissingModels.Count > 6 ? ", …" : "") + ".");
            return parts.Count == 0 ? null : string.Join(" ", parts);
        }
    }

    // ------------------------------------------------------------------ naming

    public string BoardName => string.IsNullOrEmpty(FileName) ? "Board" : Path.GetFileNameWithoutExtension(FileName);
    public string RefKey(string name) => DerivedReferences.Key(Id, name);

    public const string OutlineTop = "Outline Top", OutlineBottom = "Outline Bottom", BoardTop = "Board Top", BoardBottom = "Board Bottom", HolesSketch = "Mounting Holes";

    /// <summary>
    /// True when the reference is a connector prefix followed by nothing or a digit ("J3" for prefix J, but not "JP1",
    /// which has prefix "JP").
    /// </summary>
    public bool IsConnector(KicadFootprint fp)
    {
        if (fp.IsMountingHole) return false;
        foreach (var raw in ConnectorPrefixes.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            if (fp.Reference.StartsWith(raw, StringComparison.OrdinalIgnoreCase) && (fp.Reference.Length == raw.Length || char.IsDigit(fp.Reference[raw.Length])))
                return true;
        return false;
    }

    /// <summary>Mounting-hole references: mounting-hole footprints (named by reference) and NPTH drills of 2 mm or more.</summary>
    public static List<(string Name, KicadFootprint Footprint, Vec2d Center, double Diameter)> MountingHoles(KicadBoard board, KicadGeometry geo)
    {
        var list = new List<(string, KicadFootprint, Vec2d, double)>();
        var used = new HashSet<string>(StringComparer.Ordinal);
        string Unique(string n) { var s = n; int k = 2; while (!used.Add(s)) s = $"{n}_{k++}"; return s; }
        foreach (var fp in board.Footprints)
        {
            if (fp.IsMountingHole)
            {
                // The largest drill (by its smaller axis, so a slot counts by its width) gives the centre and diameter;
                // the drill may be offset from the pad centre, rotated with the pad.
                var pad = fp.Pads.Where(p => p.HasHole).OrderByDescending(p => Math.Min(p.Drill.X, p.Drill.Y)).FirstOrDefault();
                var c = pad != null ? fp.ToBoard(pad.At) + KicadBoard.Rotate(pad.DrillOffset, pad.Angle) : fp.Position;
                list.Add((Unique(fp.Reference), fp, geo.ToWorld(c), pad != null ? Math.Min(pad.Drill.X, pad.Drill.Y) : 0));
                continue;
            }
            var npth = fp.Pads.Where(p => p.Type == KicadPadType.NpThroughHole && p.HasHole && Math.Min(p.Drill.X, p.Drill.Y) >= 2 - 1e-9).ToList();
            for (int i = 0; i < npth.Count; i++)
            {
                var p = npth[i];
                var c = fp.ToBoard(p.At) + KicadBoard.Rotate(p.DrillOffset, p.Angle);
                // A bare hole footprint is named by its reference; holes of other parts (connector pegs) get ".n" so they
                // never collide with the part's own connector reference.
                list.Add((Unique(npth.Count == 1 && fp.Pads.Count == 1 ? fp.Reference : $"{fp.Reference}.{i + 1}"), fp, geo.ToWorld(c), Math.Min(p.Drill.X, p.Drill.Y)));
            }
        }
        return list;
    }

    // ------------------------------------------------------------------ evaluation

    public override void Evaluate(EvalContext ctx)
    {
        if (!ctx.Doc.Attachments.TryGetValue(AttachmentId, out var bytes))
            throw new FeatureException($"The board file '{FileName}' is missing from the design.");
        KicadBoard board;
        try { board = KicadCache.Board(AttachmentId, bytes); }
        catch (KicadFormatException e) { throw new FeatureException(e.Message); }
        var geo = new KicadGeometry(board, Origin);
        var regions = geo.Outline(out var problems);
        foreach (var p in problems.Take(2)) ctx.Warning(p);
        if (regions.Count == 0) throw new FeatureException($"{FileName} has no closed board outline on Edge.Cuts.");
        var boardComp = ctx.Doc.FindComponent(BoardComponentId) != null ? BoardComponentId : ComponentId;
        // Board bodies are all named, so they do not use up default body numbers: bodies made after the board stay
        // "Body1", "Body2", ... however many parts the board gains or loses on an update.
        int bodyCounter = ctx.State.BodyCounter;

        // ---- board body ----
        // Board body = outline extruded from z = 0 to the board thickness (mm, board component coordinates). Holes
        // lying cleanly inside the outline go into the profile itself (one extrude); the rest are drilled out
        // afterwards.
        double t = geo.Thickness;
        var holes = geo.Holes(ctx.Length(MinHole, "Minimum hole"), Vias);
        var (profile, subtract) = KicadGeometry.PlaceHoles(regions, holes);
        Shape body;
        try { body = ctx.Kernel.Extrude(new PlanarProfile(Frame3d.XY, profile), 0, t); }
        catch (KernelException)
        {
            // The kernel could not take every hole in one profile: extrude the outline and drill afterwards.
            body = ctx.Kernel.Extrude(new PlanarProfile(Frame3d.XY, regions), 0, t);
            subtract = holes;
        }
        if (subtract.Count > 0)
        {
            try
            {
                var tools = subtract.Select(h => ctx.Kernel.Extrude(new PlanarProfile(Frame3d.XY, new Region2d(h.Loop).Normalized()), -1, t + 1)).ToList();
                body = ctx.Kernel.Boolean(BooleanOp.Subtract, body, new[] { tools.Count == 1 ? tools[0] : ctx.Kernel.Compound(tools) });
            }
            catch (KernelException e) { ctx.Warning($"{subtract.Count} hole(s) crossing the outline or each other could not be cut: {e.Message}"); }
        }
        // Named keys ("<id>.board", "<id>.board.2", ...) rather than numbered ones (footprint bodies are keyed by their
        // footprint too), so every body keeps its key when the board gains or loses parts on an update. An outline with
        // several separate pieces gives one body per piece.
        var mask = MaskColor(board);
        var lumps = ctx.Kernel.Solids(body);
        if (lumps.Count <= 1) ctx.AddBody(body, boardComp, $"{Id}.board", mask, BoardName);
        else for (int i = 0; i < lumps.Count; i++) ctx.AddBody(lumps[i], boardComp, i == 0 ? $"{Id}.board" : $"{Id}.board.{i + 1}", mask, $"{BoardName} {i + 1}");

        if (CopperPads) AddCopper(ctx, board, geo, boardComp);

        // ---- footprints ----
        var bodyBoxes = new Dictionary<KicadFootprint, (Box3d Box, Mat4d ToBoard)>();
        if (Components)
        {
            var phHeight = ctx.Length(PlaceholderHeight, "Placeholder height");
            var boardToWorld = ctx.ComponentToWorld(boardComp);
            var worldToBoard = boardToWorld.Inverse();
            foreach (var fp in board.Footprints)
            {
                // A footprint with its own component is placed by that component's transform, so its models go in
                // unmoved. Without one (deleted, or not yet created) the models go into the board component with the
                // footprint's placement baked into their geometry.
                string? comp = FootprintComponents.TryGetValue(fp.Key, out var c) && ctx.Doc.FindComponent(c) != null ? c : null;
                var bake = comp == null ? geo.FootprintPlacement(fp) : Mat4d.Identity;
                comp ??= boardComp;
                var local = Box3d.Empty;
                bool anyModel = false, missing = false;
                int n = 0;
                foreach (var m in fp.Models)
                {
                    if (m.Hidden) continue;
                    if (!ModelAttachments.TryGetValue(m.Path, out var att) || !ctx.Doc.Attachments.TryGetValue(att, out var mb)) { missing = true; continue; }
                    try
                    {
                        AddModel(ctx, fp, m, att, mb, comp, bake, ref n, ref local);
                        anyModel = true;
                    }
                    // One unreadable vendor model must not take the whole board down: warn and use a placeholder.
                    catch (Exception e) when (e is not OutOfMemoryException and not OperationCanceledException)
                    {
                        ctx.Warning($"{fp.Reference}: model {Path.GetFileName(ModelSources.GetValueOrDefault(m.Path, m.Path))} could not be read ({e.Message}).");
                        missing = true;
                    }
                }
                if (!anyModel && Placeholders && WantsPlaceholder(fp, missing))
                    AddPlaceholder(ctx, fp, comp, bake, phHeight, ref local);
                // Box of the footprint's bodies in its own coordinates plus the matrix taking it to board-component
                // coordinates; connector references are built from it.
                if (!local.IsEmpty) bodyBoxes[fp] = (local, worldToBoard * ctx.ComponentToWorld(comp) * bake);
            }
        }

        // ---- references ----
        AddReferences(ctx, board, geo, regions, boardComp, bodyBoxes);
        ctx.State.BodyCounter = bodyCounter;
    }

    /// <summary>Pad copper of each side as one display mesh just off the board face (rect, round-rect, circle, oval; THT annuli).</summary>
    private void AddCopper(EvalContext ctx, KicadBoard board, KicadGeometry geo, string boardComp)
    {
        var top = new List<Region2d>(); var bottom = new List<Region2d>();
        var drills = geo.Holes(0, false).ToLookup(h => (h.Footprint, h.Pad));
        foreach (var fp in board.Footprints)
            foreach (var pad in fp.Pads)
            {
                if (pad.Type == KicadPadType.NpThroughHole || pad.Size.X <= 0 || pad.Size.Y <= 0) continue;
                bool all = pad.Layers.Contains("*.Cu");
                bool onTop = all || pad.Layers.Contains("F.Cu"), onBottom = all || pad.Layers.Contains("B.Cu");
                if (!onTop && !onBottom) continue;
                var c = fp.ToBoard(pad.At);
                Vec2d W(double x, double y) => geo.ToWorld(c + KicadBoard.Rotate(new Vec2d(x, y), pad.Angle));
                double hx = pad.Size.X / 2, hy = pad.Size.Y / 2;
                Loop2d outer;
                if (pad.Shape == "circle") outer = Loop2d.Circle(geo.ToWorld(c), hx);
                else if (pad.Shape is "oval" or "roundrect")
                {
                    double r = pad.Shape == "oval" ? Math.Min(hx, hy) * 0.999 : Math.Min(hx, hy) * 0.5; // KiCad's default ratio 0.25 of the smaller side
                    var pts = new List<Vec2d> { W(-hx, hy), W(hx, hy), W(hx, -hy), W(-hx, -hy) };
                    if (Polygon2d.SignedArea(pts) < 0) pts.Reverse();
                    outer = CutoutGeometry.RoundedPolygon(pts, r);
                }
                else
                {
                    var pts = new List<Vec2d> { W(-hx, -hy), W(hx, -hy), W(hx, hy), W(-hx, hy) };
                    if (Polygon2d.SignedArea(pts) < 0) pts.Reverse();
                    outer = new Loop2d(Enumerable.Range(0, 4).Select(i => (Curve2d)new LineSeg2d(pts[i], pts[(i + 1) % 4])).ToList());
                }
                var holes = new List<Loop2d>();
                if (pad.HasHole)
                {
                    var dc = geo.ToWorld(c + KicadBoard.Rotate(pad.DrillOffset, pad.Angle));
                    holes.AddRange(drills[(fp, pad.Number)].Where(h => Vec2d.Distance(h.Center, dc) < 1e-9).Select(h => h.Loop).Take(1));
                }
                var region = new Region2d(outer, holes).Normalized();
                if (onTop) top.Add(region);
                if (onBottom) bottom.Add(region);
            }
        // Each side becomes one flat triangle mesh 0.02 mm off the board face (so it does not flicker against the board
        // surface when drawn). The bottom triangles' winding is reversed so their front side faces -Z.
        var gold = ColorRgba.FromSrgb8(212, 175, 92);
        foreach (var (regions, z, name) in new[] { (top, geo.Thickness + 0.02, "Pads (top)"), (bottom, -0.02, "Pads (bottom)") })
        {
            if (regions.Count == 0) continue;
            bool up = z > 0;
            var mesh = new ShapeMesh();
            mesh.Faces.Add(new MeshFace { Kind = SurfaceKind.Plane, Origin = new Vec3d(0, 0, z), Direction = up ? Vec3d.UnitZ : -Vec3d.UnitZ, Name = name });
            var n = up ? Vec3d.UnitZ : -Vec3d.UnitZ;
            foreach (var r in regions)
            {
                var (verts, idx) = r.Triangulate(0.01);
                int b0 = mesh.Positions.Count;
                foreach (var v in verts) mesh.AddVertex(new Vec3d(v.X, v.Y, z), n);
                for (int i = 0; i + 2 < idx.Count; i += 3)
                    if (up) mesh.AddTriangle(b0 + idx[i], b0 + idx[i + 1], b0 + idx[i + 2], 0);
                    else mesh.AddTriangle(b0 + idx[i], b0 + idx[i + 2], b0 + idx[i + 1], 0);
            }
            ctx.State.BodyCounter++;
            ctx.State.AddBody(new EvalBody($"{Id}.copper.{(up ? "top" : "bottom")}", null, boardComp, Id, ctx.State.BodyCounter, mesh) { SourceColor = gold, SourceName = name });
        }
    }

    private static bool WantsPlaceholder(KicadFootprint fp, bool modelMissing)
    {
        if (fp.IsMountingHole || fp.BoardOnly) return false;
        if (modelMissing) return true;
        // Footprints without any model entry: real parts (copper pads) get a box, holes and graphics do not.
        return fp.Models.Count == 0 && fp.Pads.Any(p => p.Type is KicadPadType.Smd or KicadPadType.ThroughHole);
    }

    private string BodyKey(KicadFootprint fp, string suffix) => $"{Id}.fp.{fp.Key}.{suffix}";

    private void AddModel(EvalContext ctx, KicadFootprint fp, KicadModelRef m, string att, byte[] bytes, string comp, Mat4d bake, ref int n, ref Box3d local)
    {
        var placement = bake * KicadGeometry.ModelMatrix(m);
        var source = ModelSources.GetValueOrDefault(m.Path, m.Path);
        var ext = Path.GetExtension(source).ToLowerInvariant();
        var label = Path.GetFileNameWithoutExtension(source);
        if (ext is ".wrl" or ".vrml")
        {
            foreach (var part in KicadCache.Vrml(att, bytes))
            {
                var mesh = part.Mesh.Transformed(placement);
                ctx.State.BodyCounter++;
                var b = new EvalBody(BodyKey(fp, (n++).ToString(CultureInfo.InvariantCulture)), null, comp, Id, ctx.State.BodyCounter, mesh)
                { SourceColor = part.Color, SourceName = $"{fp.Reference} {label}" };
                ctx.State.AddBody(b);
                local.Add(mesh.Bounds());
            }
            return;
        }
        var imported = ImportCache.Step(ctx.Kernel, att, bytes, label + (ext is ".stp" or ".step" or ".p21" ? ext : ".step"), ctx.Tessellation);
        foreach (var (node, world) in imported.Walk())
            foreach (var ib in node.Bodies)
            {
                var M = placement * world;
                var name = $"{fp.Reference} {(ib.Name.Length > 0 ? ib.Name : node.Name.Length > 0 ? node.Name : label)}";
                var key = BodyKey(fp, (n++).ToString(CultureInfo.InvariantCulture));
                if (ib.Shape != null && IsSimilarity(M))
                {
                    var s = M.IsIdentity ? ib.Shape : ctx.Kernel.Transform(ib.Shape, M);
                    ctx.AddBody(s, comp, key, ib.Color, name);
                    local.Add(ctx.Kernel.Bounds(s));
                }
                else
                {
                    // Non-uniform KiCad scale (rare) or a mesh-only body: a display body with the exact placement.
                    var mesh = ib.Mesh.Transformed(M);
                    ctx.State.BodyCounter++;
                    ctx.State.AddBody(new EvalBody(key, null, comp, Id, ctx.State.BodyCounter, mesh) { SourceColor = ib.Color, SourceName = name });
                    local.Add(mesh.Bounds());
                }
            }
    }

    // True when the matrix is a rotation/translation with one uniform scale (axes equally long and mutually square):
    // such a placement can be applied to an exact kernel shape. Relative tolerance 1e-9.
    private static bool IsSimilarity(Mat4d m)
    {
        var x = m.AxisX; var y = m.AxisY; var z = m.AxisZ;
        double lx = x.Length, ly = y.Length, lz = z.Length;
        double tol = 1e-9 * Math.Max(1, lx);
        return Math.Abs(lx - ly) < tol && Math.Abs(lx - lz) < tol && Math.Abs(Vec3d.Dot(x, y)) < tol * lx && Math.Abs(Vec3d.Dot(x, z)) < tol * lx && Math.Abs(Vec3d.Dot(y, z)) < tol * lx;
    }

    /// <summary>Footprint extents in its component's XY: courtyard, else fab outline, else pads.</summary>
    public static Box2d FootprintExtents(KicadFootprint fp)
    {
        var box = Box2d.Empty;
        foreach (var curves in new[] { fp.Courtyard, fp.Fab })
        {
            foreach (var c in curves) foreach (var p in c.Polyline(0.05)) box.Add(KicadGeometry.LocalToComponent(fp, p));
            if (!box.IsEmpty) return box;
        }
        foreach (var pad in fp.Pads)
        {
            if (pad.Type == KicadPadType.NpThroughHole) continue;
            var rel = pad.Angle - fp.Angle;
            foreach (var (sx, sy) in new[] { (-1, -1), (1, -1), (1, 1), (-1, 1) })
                box.Add(KicadGeometry.LocalToComponent(fp, pad.At + KicadBoard.Rotate(new Vec2d(sx * pad.Size.X / 2, sy * pad.Size.Y / 2), rel)));
        }
        return box;
    }

    private void AddPlaceholder(EvalContext ctx, KicadFootprint fp, string comp, Mat4d bake, double height, ref Box3d local)
    {
        var e = FootprintExtents(fp);
        if (e.IsEmpty) return;
        double w = e.Max.X - e.Min.X, d = e.Max.Y - e.Min.Y;
        if (w < 1e-3 || d < 1e-3) return;
        double h = height > 0 ? height : Math.Clamp(0.5 * Math.Min(w, d), 0.2, 15);
        var frame = new Frame3d(new Vec3d(e.Min.X, e.Min.Y, 0), Vec3d.UnitX, Vec3d.UnitY);
        var shape = ctx.Kernel.Box(bake.IsIdentity ? frame : frame.Transformed(bake), w, d, h);
        ctx.AddBody(shape, comp, BodyKey(fp, "placeholder"), ColorRgba.FromSrgb8(96, 98, 104), $"{fp.Reference} (placeholder)");
        local.Add(new Box3d(new Vec3d(e.Min.X, e.Min.Y, 0), new Vec3d(e.Max.X, e.Max.Y, h)).Transformed(bake));
    }

    /// <summary>Solder-mask colour from the stackup (KiCad's named colours or #RRGGBB[AA]); green when unspecified.</summary>
    public static ColorRgba MaskColor(KicadBoard board)
    {
        var name = board.MaskColor(KicadSide.Top) ?? board.MaskColor(KicadSide.Bottom);
        if (name != null && name.StartsWith('#') && name.Length >= 7
            && byte.TryParse(name.AsSpan(1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var r)
            && byte.TryParse(name.AsSpan(3, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var g)
            && byte.TryParse(name.AsSpan(5, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b))
            return ColorRgba.FromSrgb8(r, g, b);
        // KiCad's standard colours (pcbnew/board_stackup_manager/stackup_predefined_prms.cpp).
        return (name ?? "Green").Trim().ToLowerInvariant() switch
        {
            "red" => ColorRgba.FromSrgb8(128, 0, 0),
            "blue" => ColorRgba.FromSrgb8(0, 0, 128),
            "purple" => ColorRgba.FromSrgb8(80, 0, 80),
            "black" => ColorRgba.FromSrgb8(20, 20, 20),
            "white" => ColorRgba.FromSrgb8(200, 200, 200),
            "yellow" => ColorRgba.FromSrgb8(128, 128, 0),
            _ => ColorRgba.FromSrgb8(60, 150, 80),
        };
    }

    // ------------------------------------------------------------------ references

    private void AddReferences(EvalContext ctx, KicadBoard board, KicadGeometry geo, List<Region2d> regions, string boardComp,
        Dictionary<KicadFootprint, (Box3d Box, Mat4d ToBoard)> bodies)
    {
        var w = ctx.ComponentToWorld(boardComp);
        double t = geo.Thickness;
        var bounds = Box2d.Empty;
        foreach (var r in regions) bounds.Add(r.Bounds());
        double size = Math.Max(30, (bounds.Max - bounds.Min).Length * 0.6);
        var topFrame = new Frame3d(new Vec3d(0, 0, t), Vec3d.UnitX, Vec3d.UnitY);
        var bottomFrame = new Frame3d(Vec3d.Zero, Vec3d.UnitX, -Vec3d.UnitY); // normal −Z: away from the board
        ctx.State.Construction[RefKey(BoardTop)] = new ConstructionEval { Kind = ConstructionKind.Plane, Plane = topFrame.Transformed(w), Size = size };
        ctx.State.Construction[RefKey(BoardBottom)] = new ConstructionEval { Kind = ConstructionKind.Plane, Plane = bottomFrame.Transformed(w), Size = size };

        // The bottom frame's Y axis is world -Y, so board points map into bottom-sketch coordinates as (x, -y).
        var outline = regions.SelectMany(r => r.Holes.Prepend(r.Outer)).SelectMany(l => l.Segments).ToList();
        Vec2d BottomLocal(Vec2d p) => new(p.X, -p.Y);
        AddSketch(ctx, RefKey(OutlineTop), topFrame.Transformed(w), outline, Array.Empty<Vec2d>());
        AddSketch(ctx, RefKey(OutlineBottom), bottomFrame.Transformed(w), outline.Select(c => c.Transformed(BottomLocal)).ToList(), Array.Empty<Vec2d>());

        // Mounting holes: axis up through the hole from the board bottom, a sketch on the bottom face with the centre point
        // (point 1) and the hole circle, and all centres in "Mounting Holes".
        var mounts = MountingHoles(board, geo);
        foreach (var (name, _, c, dia) in mounts)
        {
            ctx.State.Construction[RefKey(name)] = new ConstructionEval { Kind = ConstructionKind.Axis, Axis = new Axis3d(new Vec3d(c.X, c.Y, 0), Vec3d.UnitZ).Transformed(w), Size = Math.Max(8, t + 6) };
            var f = new Frame3d(new Vec3d(c.X, c.Y, 0), Vec3d.UnitX, -Vec3d.UnitY).Transformed(w);
            AddSketch(ctx, RefKey(name), f, dia > 0 ? new List<Curve2d> { new CircleSeg2d(Vec2d.Zero, dia / 2) } : new List<Curve2d>(), new[] { Vec2d.Zero });
        }
        if (mounts.Count > 0)
            AddSketch(ctx, RefKey(HolesSketch), bottomFrame.Transformed(w), new List<Curve2d>(), mounts.Select(m => BottomLocal(m.Center)).ToList());

        // Connectors: axis at the centre of the body's outer face, pointing out of the board edge (edge-mounted parts) or
        // away from the board side (vertical parts); a sketch on that face with the centre point (point 1) and the body outline.
        foreach (var fp in board.Footprints)
        {
            if (!IsConnector(fp)) continue;
            var (origin, dir, rect) = ConnectorFrame(fp, geo, regions, bodies.TryGetValue(fp, out var bb) ? bb : null);
            var axis = new Axis3d(origin, dir);
            ctx.State.Construction[RefKey(fp.Reference)] = new ConstructionEval { Kind = ConstructionKind.Axis, Axis = axis.Transformed(w), Size = 15 };
            var frame = FaceFrame(origin, dir);
            var curves = new List<Curve2d>();
            if (rect.Max.X - rect.Min.X > 1e-3 && rect.Max.Y - rect.Min.Y > 1e-3) curves.AddRange(Loop2d.Rectangle(rect.Min, rect.Max).Segments);
            AddSketch(ctx, RefKey(fp.Reference), frame.Transformed(w), curves, new[] { Vec2d.Zero });
        }
    }

    /// <summary>Frame on a face with outward normal <paramref name="n"/>: X to the right seen from outside with Z up, Y up.</summary>
    private static Frame3d FaceFrame(Vec3d origin, Vec3d n)
    {
        // For a vertical n, Z × n is zero: an upward or downward face uses world X instead.
        var x = Vec3d.Cross(Vec3d.UnitZ, n);
        x = x.Length < 1e-6 ? Vec3d.UnitX : x.Normalized();
        return new Frame3d(origin, x, Vec3d.Cross(n, x));
    }

    /// <summary>
    /// Connector reference in board coordinates: centre of the body's outermost face along the mating direction, the
    /// direction, and the body outline seen from outside (rectangle in the face frame).
    /// </summary>
    public static (Vec3d Origin, Vec3d Direction, Box2d Outline) ConnectorFrame(KicadFootprint fp, KicadGeometry geo, List<Region2d> regions, (Box3d Box, Mat4d ToBoard)? body)
    {
        var place = geo.FootprintPlacement(fp);
        List<Vec3d> corners;
        if (body is { } b)
            corners = Corners(b.Box).Select(b.ToBoard.TransformPoint).ToList();
        else
        {
            var e = FootprintExtents(fp);
            if (e.IsEmpty) e = new Box2d(new Vec2d(-0.5, -0.5), new Vec2d(0.5, 0.5));
            corners = Corners(new Box3d(new Vec3d(e.Min.X, e.Min.Y, 0), new Vec3d(e.Max.X, e.Max.Y, 0))).Select(place.TransformPoint).ToList();
        }
        // Mating direction: a connector whose body overhangs the board outline (or whose origin is within 3 mm of an
        // edge) faces out through the nearest edge; any other connector faces up from its board side.
        var center = corners.Aggregate(Vec3d.Zero, (a, p) => a + p) * (1.0 / corners.Count);
        var originW = place.Translation;
        bool Inside(Vec3d p) => regions.Any(r => r.Contains(new Vec2d(p.X, p.Y)));
        var outside = corners.Where(p => !Inside(p)).ToList();
        Vec3d dir;
        var probe = outside.Count > 0 ? outside.Aggregate(Vec3d.Zero, (a, p) => a + p) * (1.0 / outside.Count) : originW;
        var edge = KicadGeometry.NearestEdge(regions, new Vec2d(probe.X, probe.Y));
        if (edge is { } ed && (outside.Count > 0 || KicadGeometry.NearestEdge(regions, new Vec2d(originW.X, originW.Y))?.Distance <= 3))
        {
            // Snap to the footprint's own axes when the edge is within 10° of one (connectors sit square to the edge).
            var n2 = ed.Normal;
            double a = fp.Angle * Math.PI / 180;
            foreach (var axis in new[] { new Vec2d(Math.Cos(a), Math.Sin(a)), new Vec2d(-Math.Sin(a), Math.Cos(a)) })
                foreach (var s in new[] { axis, -axis })
                    if (Vec2d.Dot(s, n2) > Math.Cos(10 * Math.PI / 180)) n2 = s;
            dir = new Vec3d(n2.X, n2.Y, 0).Normalized();
        }
        else dir = fp.Side == KicadSide.Top ? Vec3d.UnitZ : -Vec3d.UnitZ;
        // Origin = the body box's centre pushed out along dir to its furthest corner, i.e. onto the outer face.
        double ext = corners.Max(p => Vec3d.Dot(p - center, dir));
        var origin = center + dir * ext;
        var frame = FaceFrame(origin, dir);
        var rect = Box2d.Empty;
        foreach (var p in corners) rect.Add(frame.ToLocal(p));
        return (origin, dir, rect);
    }

    private static IEnumerable<Vec3d> Corners(Box3d b)
    {
        for (int i = 0; i < 8; i++)
            yield return new Vec3d((i & 1) == 0 ? b.Min.X : b.Max.X, (i & 2) == 0 ? b.Min.Y : b.Max.Y, (i & 4) == 0 ? b.Min.Z : b.Max.Z);
    }

    private static void AddSketch(EvalContext ctx, string key, Frame3d frame, List<Curve2d> curves, IReadOnlyList<Vec2d> points)
    {
        var m = new SketchModel();
        foreach (var p in points) m.AddPoint(p);
        if (curves.Count > 0)
            SketchImporter.Import(m, curves.Select(c => new SketchImportCurve { Curve = c }).ToList(), null,
                new SketchImportOptions { JoinTolerance = 1e-5, RemoveDuplicates = true });
        var solve = m.Solve();
        ctx.State.Sketches[key] = new SketchEval { Frame = frame, Model = m, Regions = m.FindRegions(), Solve = solve, Visible = !ctx.Doc.HiddenItems.Contains(key) };
    }
}

/// <summary>Parsed boards and VRML models per attachment (attachments never change once written).</summary>
public static class KicadCache
{
    private static readonly ConcurrentDictionary<string, KicadBoard> Boards = new();
    private static readonly ConcurrentDictionary<string, List<VrmlPart>> Models = new();

    public static KicadBoard Board(string attachmentId, byte[] bytes) => Boards.GetOrAdd(attachmentId, _ => KicadBoard.Read(bytes));

    public static List<VrmlPart> Vrml(string attachmentId, byte[] bytes) => Models.GetOrAdd(attachmentId, _ => VrmlReader.Read(bytes, out List<string> _));

    public static void Clear() { Boards.Clear(); Models.Clear(); }
}
