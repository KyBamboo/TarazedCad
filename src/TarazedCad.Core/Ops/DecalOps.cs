using TarazedCad.Core.Data;
using TarazedCad.Core.RenderBridge;
using TarazedCad.Core.Rna;
using TarazedCad.Imaging;
using TarazedCad.Kernel;
using TarazedCad.Util;

namespace TarazedCad.Core.Ops;

[Operator("body.decal", "Decal", Description = "Put text or an image on a side of the selected bodies for renders: chip markings, silkscreen, printed labels, logos. Render-only (no geometry): use sketch Text + Emboss for lettering that is machined or printed.", Icon = "decal")]
public sealed class DecalAddOp : Operator
{
    [Prop("Bodies")] public List<string> Bodies { get; set; } = new();
    [Prop("Text", Description = "Text to print; \\n starts a new line.")] public string Text { get; set; } = "";
    [Prop("Image", Subtype = PropSubtype.FilePath, Description = "PNG, JPEG, WebP or KTX2 artwork used instead of text (on Windows also AVIF, HEIC, BMP, TIFF, ...).")] public string Image { get; set; } = "";
    [Prop("Side", Description = "Auto (selected face, else Top), Top, Bottom, Front, Back, Left, Right or ±X/±Y/±Z.")] public string Side { get; set; } = "Auto";
    [Prop("Height", Subtype = PropSubtype.Distance, Min = 0.01, Max = 1e5, Description = "Text: capital-letter height. Image: image height.")] public double Size { get; set; } = 2;
    [Prop("Width", Subtype = PropSubtype.Distance, Min = 0, Max = 1e5, Description = "0 keeps the artwork's proportions.")] public double Width { get; set; }
    [Prop("Offset X", Subtype = PropSubtype.Distance, Min = -1e6, Max = 1e6)] public double OffsetX { get; set; }
    [Prop("Offset Y", Subtype = PropSubtype.Distance, Min = -1e6, Max = 1e6)] public double OffsetY { get; set; }
    [Prop("Rotation", Subtype = PropSubtype.Angle, Min = -1e3, Max = 1e3)] public double Rotation { get; set; }
    [Prop("Color", Subtype = PropSubtype.Color)] public ColorRgba Color { get; set; } = ColorRgba.White;
    [Prop("Finish")] public DecalFinish Finish { get; set; } = DecalFinish.Ink;
    [Prop("Font")] public DecalFont Font { get; set; } = DecalFont.Sans;
    [Prop("Opacity", Min = 0, Max = 1, Subtype = PropSubtype.Factor)] public double Opacity { get; set; } = 1;
    [Prop("Depth", Subtype = PropSubtype.Distance, Min = 0, Max = 1e5)] public double Depth { get; set; } = 0.5;
    [Prop("Name")] public string Name { get; set; } = "";

    /// <summary>Id of the decal created last (one per body).</summary>
    public List<string> Created { get; } = new();

    public override OpStatus Invoke(OpContext ctx, OpEvent? ev)
    {
        if (string.IsNullOrEmpty(Text) && string.IsNullOrEmpty(Image))
        {
            // Interactive: start with editable placeholder text; the decal's properties panel takes it from there.
            Text = "TEXT";
        }
        var st = Execute(ctx);
        if (st == OpStatus.Finished) ctx.Session.Ui?.ShowProperties();
        return st;
    }

    public override OpStatus Execute(OpContext ctx)
    {
        var targets = new List<(string Key, DecalSide Side)>();
        DecalSide? explicitSide = null;
        if (!string.IsNullOrWhiteSpace(Side) && !Side.Equals("auto", StringComparison.OrdinalIgnoreCase))
        {
            try { explicitSide = DecalService.ParseSide(Side); }
            catch (FormatException e) { return Fail(ctx, e.Message); }
        }
        // Targets: named bodies (Top unless a side was given), else the selection. A selected face sets the side
        // automatically from its normal (the bounding-box side it faces), so clicking a face puts the decal there.
        if (Bodies.Count > 0)
            foreach (var b in Bodies) targets.Add((SelectItemOp.ResolveKey(ctx, b), explicitSide ?? DecalSide.Top));
        else
            foreach (var item in ctx.Selection.Items)
            {
                if (item.Kind == SelKind.Body) targets.Add((item.Key, explicitSide ?? DecalSide.Top));
                else if (item.Kind == SelKind.Face && ctx.Session.State.Body(item.Key) is { } body)
                {
                    var side = explicitSide ?? DecalSide.Top;
                    if (explicitSide == null && item.Index >= 0)
                    {
                        var mesh = body.Mesh(ctx.Session.Kernel, ctx.Session.Evaluator.Tessellation);
                        if (item.Index < mesh.Faces.Count) side = DecalService.SideFor(mesh.FaceNormal(item.Index));
                    }
                    targets.Add((item.Key, side));
                }
            }
        targets = targets.DistinctBy(t => t.Key).Where(t => ctx.Session.State.HasBody(t.Key)).ToList();
        if (targets.Count == 0) return Fail(ctx, "Select a body or a face to put the decal on.");

        string? attachment = null, fileName = null;
        if (!string.IsNullOrEmpty(Image))
        {
            if (!File.Exists(Image)) return Fail(ctx, $"Image not found: {Image}");
            // Check the format, then decode once (result discarded) so a corrupt file fails here
            // rather than at render time. The bytes are embedded once and shared by every decal made by this call.
            var bytes = File.ReadAllBytes(Image);
            if (!ImageTexture.IsSupportedImage(bytes)) return Fail(ctx, OperatingSystem.IsWindows() ? "Decal images must be PNG, JPEG, WebP, KTX2 or a format Windows has a codec for." : "Decal images must be PNG, JPEG, WebP or KTX2.");
            try { _ = ImageTexture.Decode(bytes); }
            catch (Exception e) when (e is InvalidDataException or NotSupportedException or IndexOutOfRangeException) { return Fail(ctx, $"Cannot read {Path.GetFileName(Image)}: {e.Message}"); }
            attachment = IdGen.New("a");
            ctx.Doc.Attachments[attachment] = bytes;
            fileName = Path.GetFileName(Image);
        }
        else if (string.IsNullOrWhiteSpace(Text)) return Fail(ctx, "Give the decal some text or an image.");

        Created.Clear();
        foreach (var (key, side) in targets)
        {
            var d = new DecalData
            {
                Id = IdGen.New("d"), BodyKey = key, Text = Text, ImageAttachment = attachment, ImageFileName = fileName,
                Side = side, Size = Size, Width = Width, OffsetX = OffsetX, OffsetY = OffsetY, Rotation = Rotation,
                Color = Color, Finish = Finish, Font = Font, Opacity = Opacity, Depth = Depth,
                Name = !string.IsNullOrWhiteSpace(Name) ? Name : DefaultName(ctx.Doc, attachment != null ? fileName! : Text),
            };
            ctx.Doc.Decals.Add(d);
            Created.Add(d.Id);
        }
        ctx.Session.Ui?.Redraw();
        return OpStatus.Finished;
    }

    // First line of the text (or the image file name), cut to 24 characters, numbered when taken ("LOGO 2").
    private static string DefaultName(Document doc, string source)
    {
        var first = source.Replace("\\n", " ").Split('\n')[0].Trim();
        if (first.Length > 24) first = first[..24] + "…";
        var name = first.Length > 0 ? first : "Decal";
        if (doc.Decals.All(d => d.Name != name)) return name;
        for (int i = 2; ; i++) if (doc.Decals.All(d => d.Name != $"{name} {i}")) return $"{name} {i}";
    }

    public override string UndoLabel => "Decal";
}

[Operator("body.decal_remove", "Remove Decal", Description = "Remove a decal by name or id, or every decal on the selected bodies.", Icon = "delete")]
public sealed class DecalRemoveOp : Operator
{
    [Prop("Decal")] public string Decal { get; set; } = "";
    public override OpStatus Execute(OpContext ctx)
    {
        int n;
        if (!string.IsNullOrEmpty(Decal))
            n = ctx.Doc.Decals.RemoveAll(d => d.Id == Decal || string.Equals(d.Name, Decal, StringComparison.OrdinalIgnoreCase));
        else
        {
            var keys = ctx.Selection.OfKind(SelKind.Body, SelKind.Face).Select(s => s.Key).ToHashSet();
            if (keys.Count == 0) return Fail(ctx, "Name a decal or select bodies.");
            n = ctx.Doc.Decals.RemoveAll(d => keys.Contains(d.BodyKey));
        }
        if (n == 0) return Fail(ctx, "No matching decal.");
        ctx.Session.Ui?.Redraw();
        return OpStatus.Finished;
    }
    public override string UndoLabel => "Remove Decal";
}

[Operator("render.setup", "Render Settings", Description = "Change render settings from scripts: style, quality, environment, size, samples, exposure, tone mapping, ground reflections, environment rotation, line width, device.", Icon = "render")]
public sealed class RenderSetupOp : Operator
{
    [Prop("Style", Description = "realistic, clay, cartoon, technical, blueprint or sketch.")] public Rendering.RenderStyle? Style { get; set; }
    [Prop("Quality", Description = "draft, medium, high or final.")] public RenderQuality? Quality { get; set; }
    [Prop("Line Width", Description = "Outline width of the current illustrated style (pixels at 800 px image height).")] public double? LineWidth { get; set; }
    [Prop("Environment")] public string? Environment { get; set; }
    [Prop("Width")] public int? Width { get; set; }
    [Prop("Height")] public int? Height { get; set; }
    [Prop("Samples")] public int? Samples { get; set; }
    [Prop("Exposure")] public double? Exposure { get; set; }
    [Prop("Tone Mapping")] public ToneMapping? ToneMapping { get; set; }
    [Prop("Ground Reflections", Description = "0..1, or −1 for the environment's own setting.")] public double? FloorReflectivity { get; set; }
    [Prop("Environment Rotation", Subtype = PropSubtype.Angle)] public double? EnvironmentRotation { get; set; }
    [Prop("Light Angle", Subtype = PropSubtype.Angle, Description = "Main light azimuth relative to the camera: 0 = from the camera's side, negative = left, ±180° = behind.")] public double? LightAngle { get; set; }
    [Prop("Light Height", Subtype = PropSubtype.Angle, Description = "Main light elevation above the horizontal.")] public double? LightHeight { get; set; }
    [Prop("Reset Light", Description = "Back to the style's or the studio preset's own light placement.")] public bool ResetLight { get; set; }
    [Prop("Floor Gap", Subtype = PropSubtype.Distance)] public double? FloorGap { get; set; }
    [Prop("Scene Lights")] public bool? SceneLights { get; set; }
    [Prop("Scene Light Scale")] public double? SceneLightScale { get; set; }
    [Prop("Denoise")] public bool? Denoise { get; set; }
    [Prop("Device", Description = "auto, cpu or gpu: where Realistic and Clay are path traced (auto: the faster one here, measured; gpu falls back to the CPU, saying why, when no OpenGL 4.3 compute context is available).")]
    public Rendering.RenderDevice? Device { get; set; }

    public override OpStatus Execute(OpContext ctx)
    {
        // Only the arguments given are applied (all are nullable), each clamped to the range the Render Settings
        // panel allows. Setting Quality sets the sample count; Custom is ignored since it is "whatever Samples is".
        var r = ctx.Doc.Render;
        if (Style is { } st) r.Style = st;
        if (Quality is { } q && q != RenderQuality.Custom) r.Quality = q;
        if (LineWidth is { } lw)
        {
            lw = Math.Clamp(lw, 0, 20);
            switch (r.Style)
            {
                case Rendering.RenderStyle.Cartoon: r.Cartoon.LineWidth = lw; break;
                case Rendering.RenderStyle.Technical: r.Technical.LineWidth = lw; break;
                case Rendering.RenderStyle.Blueprint: r.Blueprint.LineWidth = lw; break;
                case Rendering.RenderStyle.Sketch: r.Sketch.LineWidth = lw; break;
                default: return Fail(ctx, "Line width applies to the illustrated styles (cartoon, technical, blueprint, sketch).");
            }
        }
        if (Environment != null)
        {
            var match = Rendering.PhotoBoxEnvironment.Presets.FirstOrDefault(p => string.Equals(p, Environment, StringComparison.OrdinalIgnoreCase));
            if (match == null) return Fail(ctx, $"Unknown environment '{Environment}'. Available: {string.Join(", ", Rendering.PhotoBoxEnvironment.Presets)}.");
            r.Environment = match;
        }
        if (Width is { } w) r.Width = Math.Clamp(w, 16, 8192);
        if (Height is { } h) r.Height = Math.Clamp(h, 16, 8192);
        if (Samples is { } sp) r.Samples = Math.Clamp(sp, 1, 100000);
        if (Exposure is { } e) r.Exposure = Math.Clamp(e, 0.01, 100);
        if (ToneMapping is { } t) r.ToneMapping = t;
        if (FloorReflectivity is { } f) r.FloorReflectivity = f < 0 ? -1 : Math.Clamp(f, 0, 1);
        if (EnvironmentRotation is { } er) r.EnvironmentRotation = er;
        // Radians. IEEERemainder wraps the azimuth into [-π, π] (so 270° becomes -90°); the elevation is kept between
        // 10° below the horizon and 89° (just short of straight overhead).
        if (ResetLight) { r.LightAngle = null; r.LightHeight = null; }
        if (LightAngle is { } la) r.LightAngle = Math.IEEERemainder(la, 2 * Math.PI);
        if (LightHeight is { } lh) r.LightHeight = Math.Clamp(lh, -10 * Math.PI / 180, 89 * Math.PI / 180);
        if (Denoise is { } dn) r.Denoise = dn;
        if (Device is { } dev) r.Device = dev;
        if (FloorGap is { } fg) r.FloorGap = Math.Max(0, fg);
        if (SceneLights is { } sl) r.SceneLights = sl;
        if (SceneLightScale is { } ss) r.SceneLightScale = Math.Max(0, ss);
        return OpStatus.Finished;
    }
    public override string UndoLabel => "Render Settings";
}
