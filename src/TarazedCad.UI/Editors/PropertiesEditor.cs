using TarazedCad.Core.Data;
using TarazedCad.Platform.Win32;
using TarazedCad.Core.Eval;
using TarazedCad.Core.Features;
using TarazedCad.Core.Rna;
using TarazedCad.Rendering;
using TarazedCad.UI.Screen;
using TarazedCad.UI.Toolkit;
using TarazedCad.Util;

namespace TarazedCad.UI.Editors;

/// <summary>Context-sensitive properties (Blender's Properties editor): selection, document, render settings.</summary>
/// <remarks>
/// What is shown depends on the workspace and the active (last picked) selection item, decided afresh every frame in
/// <see cref="Draw"/>: Render workspace → render settings and animation; a body, face or edge → body, "made by"
/// feature, appearance, decals, physical properties and the face/edge facts; a feature or sketch → its
/// inputs read-only plus Edit Feature; a component → its properties; nothing → the exploded view panel. Each section
/// is a collapsible <see cref="Layout.Panel"/>.
/// </remarks>
public sealed class PropertiesEditor : Editor
{
    public PropertiesEditor(Workbench wb) : base(wb) { }
    public override SpaceType Type => SpaceType.Properties;
    public override string Title => "Properties";
    public override string Icon => "gear";

    /// <summary>Feature edited in the "made by" panel but not yet committed as an undo step.</summary>
    private string? _madeByPending;

    /// <summary>
    /// Inputs of the feature that made the body (a box's position and size, an extrude's distance...), edited in place:
    /// each change recomputes; it becomes one undo step when the field is committed or the drag ends.
    /// </summary>
    private void DrawMadeBy(Layout l, Core.Eval.EvalBody body)
    {
        var s = Wb.Session;
        // The commit waits until no widget holds the mouse and no field is being typed in: a whole drag or typing
        // session becomes one undo step, while every intermediate value has already been recomputed.
        if (_madeByPending != null && Ui.Active == 0 && !Ui.IsEditingText)
        {
            var name = s.Doc.FindFeature(_madeByPending)?.Name ?? "feature";
            _madeByPending = null;
            s.Commit($"Edit {name}");
        }
        if (s.Doc.FindFeature(body.CreatedBy) is not { } f || s.ActiveEdit != null || s.ActiveSketchId != null) return;
        if (!l.Panel("madeby", f.Name, true, f.Info.Icon)) return;
        if (Wb.Props.DrawAll(l, f, "madeby:" + f.Id, p => !PropDrawer.IsSelectionProp(p)))
        {
            s.Recompute();
            _madeByPending = f.Id;
            Wb.RequestRedraw();
        }
        if (f.HealthMessage != null) l.Wrapped(f.HealthMessage, f.Health == FeatureHealth.Error ? T.Error : T.Warning);
        if (Ui.Button(l.Row(), "Edit Feature", "edit", ButtonStyle.Normal, tooltip: $"Open {f.Name}'s dialog (all inputs, including what it was made from)"))
            Wb.Call("timeline.edit_feature", new() { ["feature"] = f.Id }, invoke: true);
    }

    /// <summary>Drive values of a joint: edit them (stored, with undo) or open the motion player.</summary>
    private void DrawJointDrive(Layout l, JointFeature j)
    {
        var s = Wb.Session;
        var solved = s.State.Joints.FirstOrDefault(x => x.Id == j.Id);
        if (solved == null || j.Type == Core.Assemble.JointType.Rigid || !l.Panel("jointdrive", "Drive", true, "joint_drive")) return;
        void Field(string label, Core.Assemble.JointDof dof, double value, bool angle)
        {
            var (_, w) = l.PropRow(label);
            var v = value;
            var fmt = angle ? NumberFormat.Angle : NumberFormat.Length(s.Doc.DisplayLengthUnit);
            if (Ui.NumberField(w, "jdrive:" + j.Id + ":" + dof, ref v, fmt) && Math.Abs(v - value) > 1e-12)
                Wb.Call("assembly.drive_joint", new() { ["joint"] = j.Id, ["value"] = JointFeature.Format(v, angle), ["dof"] = dof.ToString() });
        }
        if (solved.HasRotation) Field("Rotation", Core.Assemble.JointDof.Rotation, solved.Values.Rotation, true);
        if (solved.HasSlide) Field(solved.HasSlide2 ? "Slide X" : "Slide", Core.Assemble.JointDof.Slide, solved.Values.Slide, false);
        if (solved.HasSlide2) Field("Slide Y", Core.Assemble.JointDof.Slide2, solved.Values.Slide2, false);
        l.Label("Or drag the orange handle in the viewport.", T.TextDim, FontSize.Small);
        if (Ui.Button(l.Row(), "Animate", "motion", ButtonStyle.Normal, tooltip: "Play the joint between its limits in the player bar"))
            Wb.Call("view3d.motion", new() { ["source"] = j.Id, ["play"] = true });
    }

    /// <summary>Exploded view settings, steps and commands (shown with the document properties).</summary>
    private void DrawExplodePanel(Layout l)
    {
        var s = Wb.Session;
        var ex = s.Doc.Explode;
        bool any = s.Doc.Components.Count > 1;
        if (!any && ex == null) return;
        if (!l.Panel("explode", ex is { Steps.Count: > 0 } ? $"Exploded View ({ex.Steps.Count})" : "Exploded View", ex != null, "explode")) return;
        if (ex != null)
        {
            // The widgets edit a copy; the real settings only change through the operators below.
            var copy = ex.Clone();
            if (Wb.Props.DrawAll(l, copy, "explode"))
            {
                // Through the operators so the change is an undo step.
                if (Math.Abs(copy.Amount - ex.Amount) > 1e-9) Wb.Call("assembly.explode", new() { ["amount"] = (copy.Amount * 100).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) + "%" });
                else Wb.Call("assembly.trail_lines", new() { ["show"] = copy.ShowTrails, ["render"] = copy.RenderTrails, ["thickness"] = copy.TrailDiameter });
            }
            for (int i = 0; i < ex.Steps.Count; i++)
            {
                var st = ex.Steps[i];
                var row = l.Row();
                var names = string.Join(", ", st.Components.Select(c => s.Doc.FindComponent(c)?.Name ?? "?"));
                Ui.P.TextIn($"{i + 1}. {names}  {Core.Expressions.UnitText.FormatLength(st.Distance, s.Doc.DisplayLengthUnit)}", row.CutRight(row.H + 4).Inset(2, 0), T.Text, HAlign.Left, FontSize.Small);
                if (Ui.Button(row.TakeRight(row.H + 4), "", "delete", ButtonStyle.Flat, tooltip: "Remove this step", idOverride: "exrm:" + st.Id))
                {
                    Wb.Call("assembly.explode_remove_step", new() { ["step"] = st.Id });
                    break;
                }
            }
        }
        var r1 = l.Row();
        var half = (r1.W - 6) / 2;
        if (Ui.Button(new Rect(r1.X, r1.Y, half, r1.H), "Auto Explode", "auto_explode", ButtonStyle.Normal, tooltip: "Explode the top-level components along the main axis"))
            Wb.Call("assembly.auto_explode");
        if (Ui.Button(new Rect(r1.X + half + 6, r1.Y, half, r1.H), "All Levels", "auto_explode", ButtonStyle.Normal, tooltip: "Auto explode every component with bodies"))
            Wb.Call("assembly.auto_explode", new() { ["levels"] = "All" });
        var r2 = l.Row();
        if (Ui.Button(new Rect(r2.X, r2.Y, half, r2.H), "Explode Tool", "explode", ButtonStyle.Normal, tooltip: "Pick parts and drag or type their move"))
            Wb.View3D?.ToggleExplodeTool(true);
        if (Ui.Button(new Rect(r2.X + half + 6, r2.Y, half, r2.H), "Collapse", "explode_reset", ButtonStyle.Normal, ex is { Amount: > 0 }, "Show the assembly collapsed (the steps are kept)"))
            Wb.Call("assembly.explode_reset");
    }

    /// <summary>Decals on a body: one sub-panel each with its properties, plus add/remove.</summary>
    private void DrawDecals(Layout l, string bodyKey)
    {
        var s = Wb.Session;
        var decals = s.Doc.Decals.Where(d => d.BodyKey == bodyKey).ToList();
        if (!l.Panel("decals", decals.Count > 0 ? $"Decals ({decals.Count})" : "Decals", decals.Count > 0, "decal")) return;
        l.Wrapped("Decals are pictures on the surface for renders only. For lettering a shop machines or a printer prints, sketch Text and use Create → Emboss (raised, engraved or cutter-engraved).");
        var row = l.Row();
        var half = (row.W - 6) / 2;
        if (Ui.Button(new Rect(row.X, row.Y, half, row.H), "Add Text", "decal", ButtonStyle.Normal, tooltip: "Put text on this body (markings, silkscreen, labels)"))
            Wb.Call("body.decal", new() { ["bodies"] = new List<string> { bodyKey }, ["text"] = "TEXT", ["side"] = Wb.Session.Selection.Active?.Kind == SelKind.Face ? "Auto" : "Top" });
        if (Ui.Button(new Rect(row.X + half + 6, row.Y, half, row.H), "Add Image...", "import", ButtonStyle.Normal, tooltip: "Put a PNG or JPEG on this body (logos, labels)"))
        {
            var path = s.Ui?.PickFile("Decal Image", false, new[] { ("Images", OperatingSystem.IsWindows() ? "*.png;*.jpg;*.jpeg;*.webp;*.ktx2;*.avif;*.heic;*.bmp;*.tif;*.tiff" : "*.png;*.jpg;*.jpeg;*.webp;*.ktx2") });
            if (path != null) Wb.Call("body.decal", new() { ["bodies"] = new List<string> { bodyKey }, ["image"] = path });
        }
        foreach (var d in decals)
        {
            l.Space(4);
            var head = l.Row();
            Ui.P.TextIn(d.Name, head.Inset(2, 0), T.Text, HAlign.Left, FontSize.Normal);
            if (Ui.Button(head.TakeRight(head.H + 4), "", "delete", ButtonStyle.Flat, tooltip: "Remove this decal", idOverride: "decal:rm:" + d.Id))
            {
                Wb.Call("body.decal_remove", new() { ["decal"] = d.Id });
                break;
            }
            if (Wb.Props.DrawAll(l, d, "decal:" + d.Id)) { s.Commit("Decal"); Wb.RequestRedraw(); }
        }
    }

    private const float LightBall = 30f;     // ball radius (logical px)
    private const float LightRing = 1.55f;   // outer "behind" ring radius, in ball radii
    private int _lightTexture;
    private string? _lightTextureKey;

    /// <summary>
    /// The main light: a lit ball (drag where the light should come from; the ring around it is behind the model),
    /// angle and height fields, and Reset. Same meaning in every style: angle around from the camera's side (negative =
    /// left), height above the horizontal; Realistic and Clay turn and tilt the studio's soft-box rig with it.
    /// </summary>
    private (bool Changed, bool Commit) DrawLight(Layout l, RenderSetup setup)
    {
        if (setup.Style == RenderStyle.Blueprint || setup.EffectiveLight() is not { } eff) return (false, false);
        var (az, el) = eff;
        bool changed = false, commit = false;
        float ring = LightBall * LightRing;
        var (_, w) = l.PropRow("Light", height: 2 * ring + 8);
        var t = Ui.Theme; var p = Ui.P;
        var centre = new Vec2f(w.X + Math.Min(w.W * 0.5f, ring + 24), w.CenterY);
        var hit = new Rect(centre.X - ring, centre.Y - ring, 2 * ring, 2 * ring);
        uint uid = Ui.Id("render:lightball");
        var (hov, held, _) = Ui.Behavior(uid, hit);
        Ui.SetTooltip(uid, "Drag where the main light comes from. On the ball: from the front; in the ring around it: from behind the model.", hit);
        if (held)
        {
            // Mouse to a light direction in camera space (x right, y up, z towards the viewer). (u, v) is the mouse in
            // ball radii from the centre, v up. On the ball the point is on the front of a unit sphere seen straight
            // on, so z = √(1 − r²).
            float u = (Ui.In.Mouse.X - centre.X) / LightBall, v = -(Ui.In.Mouse.Y - centre.Y) / LightBall;
            double r = Math.Sqrt(u * u + v * v);
            double x, y, z;
            if (r <= 1) { x = u; y = v; z = Math.Sqrt(Math.Max(0, 1 - r * r)); }
            else
            {
                // The ring maps the back hemisphere: its inner edge is the side, its outer edge straight behind.
                double sr = 1 - Math.Min(1, (r - 1) / (LightRing - 1));
                x = u / r * sr; y = v / r * sr; z = -Math.Sqrt(Math.Max(0, 1 - sr * sr));
            }
            // Azimuth around the vertical axis (0 = from the camera, positive = from the right) and elevation above the
            // horizontal, in radians; elevation is kept between −10° and 89°.
            double naz = Math.Atan2(x, z), nel = Math.Clamp(Math.Asin(Math.Clamp(y, -1, 1)), -10 * Math.PI / 180, 89 * Math.PI / 180);
            if (Math.Abs(naz - az) > 1e-6 || Math.Abs(nel - el) > 1e-6) { setup.LightAngle = naz; setup.LightHeight = nel; az = naz; el = nel; changed = _lightMoved = true; }
            _lightDragging = true;
        }
        else if (_lightDragging && Ui.Active != uid)
        {
            _lightDragging = false;
            if (_lightMoved) commit = changed = true;
            _lightMoved = false;
        }

        // The ball, shaded the way the style shades, and the light's position on it.
        // The ball image is rendered on the CPU at device resolution and cached as a texture; the key holds everything
        // the shading depends on, so it is only redone when one of those changes.
        int px = Math.Max(16, (int)MathF.Round(2 * LightBall * p.Scale));
        var key = $"{setup.Style}|{az:F4}|{el:F4}|{setup.Cartoon.ShadeBands}|{setup.Cartoon.ShadowBrightness:F3}|{px}";
        if (_lightTexture == 0 || _lightTextureKey != key)
        {
            _lightTexture = p.UpdateTexture(_lightTexture, LightBallPixels(setup, az, el, px), px, px);
            _lightTextureKey = key;
        }
        p.StrokeCircle(centre, ring, 1, hov || held ? t.Accent : t.PanelBorder);
        p.Image(_lightTexture, new Rect(centre.X - LightBall, centre.Y - LightBall, 2 * LightBall, 2 * LightBall), 0, 0, 1, 1, Col.White);
        // The sun marker: the inverse of the mapping above. A light in front (lz ≥ 0) sits on the ball; one behind sits
        // in the ring, further out the more directly behind it is.
        double lx = Math.Sin(az) * Math.Cos(el), ly = Math.Sin(el), lz = Math.Cos(az) * Math.Cos(el);
        Vec2f sun;
        if (lz >= 0) sun = new Vec2f(centre.X + (float)lx * LightBall, centre.Y - (float)ly * LightBall);
        else
        {
            double s = Math.Sqrt(lx * lx + ly * ly);
            double rr = 1 + (1 - s) * (LightRing - 1);
            sun = s > 1e-6 ? new Vec2f(centre.X + (float)(lx / s * rr) * LightBall, centre.Y - (float)(ly / s * rr) * LightBall)
                           : new Vec2f(centre.X, centre.Y - ring);
        }
        p.FillCircle(sun, 5, Col.Hex("#FFC83D"));
        p.StrokeCircle(sun, 5, 1.2f, lz >= 0 ? Col.Hex("#7A5200") : t.Accent);

        // Back to the default placement (only when it has been moved).
        bool custom = setup.LightAngle != null || setup.LightHeight != null;
        if (custom && Ui.Button(new Rect(w.Right - 24, w.Y + 2, 22, 22), "", "undo", ButtonStyle.Flat,
                tooltip: setup.Style.IsIllustrated() ? "Reset the light (front-left, 45° up)" : "Reset the light to the studio's own key light"))
        { setup.LightAngle = null; setup.LightHeight = null; changed = commit = true; }

        // Angle around the model (from the camera's side, negative = left) and height above the horizontal.
        var fmt = NumberFormat.Angle;
        double a = az, h = el;
        // Values in radians, shown in degrees. A typed angle is wrapped into −180°..180°; setting either field also
        // stores the other, so the light no longer follows the style's default placement.
        var (_, r1) = l.PropRow("Light Angle");
        if (Ui.NumberField(r1, "render:lightangle", ref a, fmt with { Min = -720 * Math.PI / 180, Max = 720 * Math.PI / 180 }))
        { setup.LightAngle = Math.IEEERemainder(a, 2 * Math.PI); setup.LightHeight = el; changed = commit = true; }
        var (_, r2) = l.PropRow("Light Height");
        if (Ui.NumberField(r2, "render:lightheight", ref h, fmt with { Min = -10 * Math.PI / 180, Max = 89 * Math.PI / 180 }))
        { setup.LightHeight = h; setup.LightAngle = az; changed = commit = true; }
        return (changed, commit);
    }

    private bool _lightDragging, _lightMoved;

    /// <summary>RGBA pixels of the light ball (straight alpha, anti-aliased rim) lit from (azimuth, elevation) in camera space.</summary>
    private static byte[] LightBallPixels(RenderSetup setup, double az, double el, int n)
    {
        var px = new byte[n * n * 4];
        double lx = Math.Sin(az) * Math.Cos(el), ly = Math.Sin(el), lz = Math.Cos(az) * Math.Cos(el);
        int bands = Math.Clamp(setup.Cartoon.ShadeBands, 2, 6);
        double fill = Math.Clamp(setup.Cartoon.ShadowBrightness, 0, 1);
        for (int j = 0; j < n; j++)
            for (int i = 0; i < n; i++)
            {
                // Pixel centre in ball coordinates, -1..1 with v up; the surface normal of the unit sphere there is
                // (u, v, nz). Alpha ramps from 1 to 0 across one pixel centred on the rim (anti-aliasing).
                double u = (i + 0.5) / n * 2 - 1, v = 1 - (j + 0.5) / n * 2;
                double r = Math.Sqrt(u * u + v * v);
                double alpha = Math.Clamp((1 - r) * n * 0.5 + 0.5, 0, 1);
                if (alpha <= 0) continue;
                double nz = Math.Sqrt(Math.Max(0, 1 - Math.Min(1, r * r)));
                // Lambert term N·L, clamped to 0 on the side facing away from the light.
                double ndl = u * lx + v * ly + nz * lz;
                double lit = Math.Max(0, ndl);
                double R, G, B;
                switch (setup.Style)
                {
                    case RenderStyle.Cartoon:
                    {
                        // Toon shading: the light quantised into the style's number of flat bands, the darkest band
                        // at the style's shadow brightness.
                        double q = Math.Min(1, Math.Floor(lit * bands) / (bands - 1));
                        double k = fill + (1 - fill) * q;
                        R = 0.95 * k; G = 0.62 * k; B = 0.32 * k;
                        break;
                    }
                    case RenderStyle.Technical:
                    {
                        // "Half Lambert" (N·L mapped from -1..1 to 0..1): soft, with no black side, in cool tones.
                        double tt = 0.5 + 0.5 * ndl;
                        R = 0.42 + 0.5 * tt; G = 0.47 + 0.42 * tt; B = 0.62 + 0.2 * tt;
                        break;
                    }
                    case RenderStyle.Sketch:
                    {
                        double g = 0.3 + 0.65 * lit;
                        R = g; G = g * 0.98; B = g * 0.93;
                        break;
                    }
                    default:
                    {
                        // Soft studio look: key plus a little fill and a highlight.
                        // The highlight is Blinn-Phong: the half vector between the light and the view direction
                        // (0, 0, 1), dotted with the normal and raised to the power 60.
                        double hx = lx, hy = ly, hz = lz + 1; double hl = Math.Sqrt(hx * hx + hy * hy + hz * hz);
                        double spec = hl > 1e-9 ? Math.Pow(Math.Max(0, (u * hx + v * hy + nz * hz) / hl), 60) : 0;
                        double g = 0.16 + 0.78 * Math.Pow(lit, 0.8) + 0.5 * spec;
                        R = G = B = Math.Min(1, g);
                        if (setup.Style == RenderStyle.Clay) { R *= 0.96; G *= 0.92; B *= 0.86; }
                        break;
                    }
                }
                // The shades above are display values, written straight into 8 bits (no linear-to-sRGB conversion).
                int o = (j * n + i) * 4;
                px[o] = (byte)Math.Clamp(R * 255, 0, 255); px[o + 1] = (byte)Math.Clamp(G * 255, 0, 255); px[o + 2] = (byte)Math.Clamp(B * 255, 0, 255);
                px[o + 3] = (byte)(alpha * 255);
            }
        return px;
    }

    /// <summary>
    /// Render settings: the style and its few adjustments up front (quality, environment, brightness, size, the style's
    /// own lines/bands/colours), everything else under a closed "Advanced" disclosure.
    /// </summary>
    private void DrawRenderSettings(Layout l, Core.Session.CadSession s)
    {
        var setup = s.Doc.Render;
        bool changed = false;
        var styles = Enum.GetValues<RenderStyle>();
        var (_, sw) = l.PropRow("Style");
        int si = Array.IndexOf(styles, setup.Style);
        int ni = Ui.Dropdown(sw, "render:style", si, styles.Select(x => x.ToString()).ToList(), "How the render looks");
        if (ni != si && ni >= 0) { setup.Style = styles[ni]; changed = true; }
        l.Wrapped(setup.Style.Describe());
        if (!setup.Style.IsIllustrated())
        {
            var presets = PhotoBoxEnvironment.Presets.ToList();
            var (_, ew) = l.PropRow("Environment");
            int ei = presets.IndexOf(setup.Environment);
            int ne = Ui.Dropdown(ew, "env:preset", ei, presets, "Studio lighting and backdrop");
            if (ne != ei && ne >= 0) { setup.Environment = presets[ne]; changed = true; }
        }
        changed |= Wb.Props.DrawAll(l, setup, "render", p => p.Meta.Group != "Advanced" && p.Name != nameof(RenderSetup.Style));
        var light = DrawLight(l, setup);
        // The light's two properties are hidden from the list above (they are edited with the ball), so handled apart.
        if (light.Changed)
        {
            // While the ball is dragged the render restarts after a short pause; one undo step when it is let go.
            if (light.Commit) s.Commit("Render light");
            Wb.RenderView.LightChanged();
        }
        if (setup.StyleSetupObject is { } options) changed |= Wb.Props.DrawAll(l, options, "render:" + setup.Style);
        if (l.Disclosure("render.advanced", "Advanced"))
            changed |= Wb.Props.DrawAll(l, setup, "render.adv", p => p.Meta.Group == "Advanced");
        if (changed)
        {
            // Display settings (brightness, tone mapping) re-tone the current image; the rest need a new render.
            s.Commit("Render settings");
            Wb.RenderView.SettingsChanged();
        }
    }

    /// <summary>
    /// Appearance of the selected bodies (and faces' bodies): a closed section of their properties that A or "Appearance…"
    /// opens. It goes away with the selection.
    /// </summary>
    private void DrawAppearance(Layout l, Core.Session.CadSession s)
    {
        // Selected faces are painted on their own; selected bodies whole. (A face's body is not painted with it.)
        var faces = s.Selection.OfKind(SelKind.Face).Where(x => s.State.Body(x.Key) != null).Select(x => (x.Key, x.Index)).Distinct().ToList();
        var bodies = s.Selection.OfKind(SelKind.Body).Select(x => x.Key).Distinct().Where(k => s.State.Body(k) != null).ToList();
        if (bodies.Count == 0 && faces.Count == 0) return;
        if (Wb.ExpandAppearance)
        {
            // Asked for (A, "Appearance…"): the section opens and the panel scrolls to it. With a face selected the
            // body's and the feature's rows stand above it, and it would open below the bottom of the panel.
            Wb.ExpandAppearance = false; l.OpenPanel("appearance");
            _scrollTo = l.Y - _contentTop;
        }
        if (l.Panel("appearance", "Appearance", false, "appearance")) AppearanceUi.Draw(l, Wb, bodies, faces);
    }

    // Where the panel's content starts on the screen this frame (it moves with the scrolling), and a place in the
    // content to scroll to once the frame's scrolling is closed (null: none).
    private float _contentTop;
    private float? _scrollTo;

    /// <summary>Mass properties of the last body shown and the shape they belong to (redone when it changes).</summary>
    private (Kernel.Shape Shape, Kernel.MassProperties Mp)? _mass;

    public override void Draw(Rect r)
    {
        P.FillRect(r, T.Panel);
        var s = Wb.Session;
        // The whole panel is one scrolling Layout; its final Y gives the content height for EndScroll.
        var off = Ui.BeginScroll(r, "props");
        var l = new Layout(Ui, r.Inset(10, 0).CutRight(8), r.Y + 8 - off);
        _contentTop = r.Y + 8 - off;
        var sel = s.Selection.Active;
        if (Wb.Workspace == Workspace.Render)
        {
            // Bodies selected in Design keep their Appearance section here, above the render settings.
            if (sel?.Kind is SelKind.Body or SelKind.Face) DrawAppearance(l, s);
            if (l.Panel("render", "Render Settings", true, "render")) DrawRenderSettings(l, s);
            Wb.RenderView.DrawAnimationPanel(l);
        }
        else if (sel?.Kind is SelKind.Body or SelKind.Face or SelKind.Edge && s.State.Body(sel.Key) is { } body)
        {
            var meta = s.Doc.Meta(body.Key);
            if (l.Panel("body", "Body", true, "body"))
            {
                if (Wb.Props.DrawAll(l, meta, "bodymeta:" + body.Key)) { s.Commit("Body properties"); Wb.RequestRedraw(); }
                l.Label($"Key: {body.Key}", T.TextDim, FontSize.Small);
                l.Label($"Created by: {s.Doc.FindFeature(body.CreatedBy)?.Name ?? body.CreatedBy}", T.TextDim, FontSize.Small);
            }
            DrawMadeBy(l, body);
            DrawAppearance(l, s);
            DrawDecals(l, body.Key);
            if (body.Shape != null && l.Panel("mass", "Physical Properties", true, "inspect"))
            {
                // Computed once per shape (exact B-rep mass properties of imported curved parts take tens of ms).
                if (_mass is not { } cached || !ReferenceEquals(cached.Shape, body.Shape)) _mass = cached = (body.Shape, s.Kernel.MassProperties(body.Shape));
                var mp = cached.Mp;
                var unit = s.Doc.DisplayLengthUnit;
                l.Label($"Volume: {VolumeText(mp.Volume, unit)}");
                l.Label($"Area: {AreaText(mp.SurfaceArea, unit)}");
                var k = Util.Units.Get(unit).ToBase;
                var dec = unit == "mm" ? "F2" : "F4";
                // The kernel gives the centroid in the body's component coordinates; shown in world coordinates.
                var centroid = Core.Eval.EvalContext.ComponentToWorld(s.Doc, s.State, body.ComponentId).TransformPoint(mp.Centroid);
                l.Label($"Centroid: ({(centroid.X / k).ToString(dec, System.Globalization.CultureInfo.InvariantCulture)}, {(centroid.Y / k).ToString(dec, System.Globalization.CultureInfo.InvariantCulture)}, {(centroid.Z / k).ToString(dec, System.Globalization.CultureInfo.InvariantCulture)}) {unit}");
                var mat = Core.RenderBridge.RenderService.MaterialFor(s.Doc, body);
                l.Label($"Appearance: {mat.Name}", T.TextDim);
            }
            // Face and edge facts come from the body's tessellation (its triangle mesh with face and edge records), where
            // a selection's Index points. Shown in the design's display unit.
            // While a feature's dialog is picking faces or edges, the index is one of the body as it was before that
            // feature (what the view picks from), not of the previewed result shown: read on the result, a picked
            // top edge 48 mm long was described as a line of 18 mm (an edge of the preview with the same number).
            var indexed = Wb.PickFilter is { } pf && (pf.Contains(SelKind.Face) || pf.Contains(SelKind.Edge)) ? s.InputState.Body(sel.Key) ?? body : body;
            if (sel.Kind == SelKind.Face && sel.Index >= 0 && l.Panel("face", "Face", true, "plane"))
            {
                var mesh = indexed.Mesh(s.Kernel, s.Evaluator.Tessellation);
                if (sel.Index < mesh.Faces.Count)
                {
                    var f = mesh.Faces[sel.Index];
                    l.Label($"Type: {f.Kind}");
                    l.Label($"Area: {AreaText(mesh.FaceArea(sel.Index), s.Doc.DisplayLengthUnit)}");
                    // A cylinder or a ball by its diameter (as holes and shafts are called out); other round faces, whose
                    // one radius is not the whole story (a cone's, a ring's), by that radius.
                    if (f.Kind is Geometry.SurfaceKind.Cylinder or Geometry.SurfaceKind.Sphere && f.Radius > 0) l.Label($"Diameter: {Core.Expressions.UnitText.FormatExact(2 * f.Radius, s.Doc.DisplayLengthUnit)}");
                    else if (f.Kind != Geometry.SurfaceKind.Plane && f.Radius > 0) l.Label($"Radius: {Core.Expressions.UnitText.FormatExact(f.Radius, s.Doc.DisplayLengthUnit)}");
                }
            }
            if (sel.Kind == SelKind.Edge && sel.Index >= 0 && l.Panel("edge", "Edge", true, "line"))
            {
                var mesh = indexed.Mesh(s.Kernel, s.Evaluator.Tessellation);
                if (sel.Index < mesh.Edges.Count)
                {
                    var e = mesh.Edges[sel.Index];
                    l.Label($"Type: {e.Kind}");
                    // (Straight and round edges exactly, not by their drawn line, which falls short on a circle.)
                    var (length, exact) = Core.Inspect.Measuring.LengthOf(e);
                    l.Label($"Length: {(exact ? "" : "≈ ")}{Core.Expressions.UnitText.FormatLength(length, s.Doc.DisplayLengthUnit)}");
                    if (e.Kind == Geometry.CurveKind.Circle) l.Label($"Diameter: {Core.Expressions.UnitText.FormatExact(2 * e.Radius, s.Doc.DisplayLengthUnit)}");
                }
            }
        }
        else if (sel?.Kind is SelKind.Feature or SelKind.Sketch or SelKind.ConstructionPlane or SelKind.ConstructionAxis && s.Doc.FindFeature(sel.Key) is { } f)
        {
            // Read-only here; Edit Feature opens its dialog (a body's "made by" panel edits its feature's inputs in place).
            if (l.Panel("feat", f.Info.DisplayName, true, f.Info.Icon))
            {
                l.Label(f.Name);
                l.Wrapped(f.Summary());
                if (f.HealthMessage != null) l.Wrapped(f.HealthMessage, f.Health == FeatureHealth.Error ? T.Error : T.Warning);
                Wb.Props.DrawAll(l, f, "featro:" + f.Id, p => !PropDrawer.IsSelectionProp(p) && !p.Meta.ViewOnly, readOnly: true);
                // Settings that only change how the result is drawn (Wall Infill's Show Inside) can be changed right
                // here: nothing is built again for them, so there is no reason to open the dialog and roll back.
                if (s.ActiveEdit == null && s.ActiveSketchId == null && Wb.Props.DrawAll(l, f, "featview:" + f.Id, p => p.Meta.ViewOnly))
                {
                    s.Recompute();
                    s.Commit($"Edit {f.Name}");
                    Wb.RequestRedraw();
                }
                if (Ui.Button(l.Row(), "Edit Feature", "edit", ButtonStyle.Primary)) Wb.Call("timeline.edit_feature", new() { ["feature"] = f.Id }, invoke: true);
            }
            if (f is JointFeature joint) DrawJointDrive(l, joint);
        }
        else if (sel?.Kind == SelKind.Component && s.Doc.FindComponent(sel.Key) is { } comp)
        {
            if (l.Panel("comp", "Component", true, "component"))
            {
                // Grounding re-solves the joints.
                if (Wb.Props.DrawAll(l, comp, "comp:" + comp.Id)) { s.Recompute(); s.Commit("Component properties"); }
                var t = comp.Transform.Translation;
                l.Label($"Position: ({t.X:F2}, {t.Y:F2}, {t.Z:F2}) mm", T.TextDim);
            }
        }
        else
        {
            // Nothing selected: document settings live in the Browser (Document Settings); assemblies keep the exploded view here.
            float y0 = l.Y;
            DrawExplodePanel(l);
            if (l.Y == y0) l.Wrapped("Select a body, face, feature, sketch or component to see its properties. Name, units, interface and KiCad settings are under Document Settings in the Browser.");
        }
        Ui.EndScroll(r, "props", l.Y + off - r.Y + 10);
        if (_scrollTo is { } to) { _scrollTo = null; Ui.ScrollTo("props", to); Ui.NeedsRedraw = true; }
    }

    /// <summary>An area in mm² written in the square of the display unit ("645.16 mm²" → "1 in²").</summary>
    internal static string AreaText(double mm2, string unit)
    {
        var k = Util.Units.Get(unit).ToBase;
        return (mm2 / (k * k)).ToString(unit == "mm" ? "F3" : "F4", System.Globalization.CultureInfo.InvariantCulture) + $" {unit}²";
    }

    /// <summary>A volume in mm³ written in the cube of the display unit.</summary>
    internal static string VolumeText(double mm3, string unit)
    {
        var k = Util.Units.Get(unit).ToBase;
        return (mm3 / (k * k * k)).ToString(unit == "mm" ? "F3" : "F4", System.Globalization.CultureInfo.InvariantCulture) + $" {unit}³";
    }
}

/// <summary>Document Settings (in the Browser): name, units, interface preferences and KiCad model folders.</summary>
/// <remarks>
/// Two kinds of setting live here. Name and units belong to the document: they are saved in the design file and each
/// change is an undo step (Commit). Interface, preview delay, autosave, KiCad folders and slicer are preferences of
/// this computer: they are kept in preferences.json (Prefs.Save), not in the design, and are not undoable.
/// </remarks>
internal static class DocumentSettingsUi
{
    /// <summary>This computer's graphics cards, asked once: their names, and which Windows counts as power saving and as high performance.</summary>
    private static (List<string> Names, (string? PowerSaving, string? HighPerformance) ByPreference)? _cards;
    /// <summary>Whether the graphics card setting was changed in this run, and whether Windows took it.</summary>
    private static bool _cardChanged, _cardWritten;

    public static void Draw(Layout l, Workbench wb)
    {
        var ui = l.Ui; var t = ui.Theme; var s = wb.Session;
        var (_, w) = l.PropRow("Name");
        var name = s.Doc.Name;
        if (ui.TextField(w, "doc:name", ref name) && name != s.Doc.Name) { s.Doc.Name = name; s.Commit("Rename design"); }
        // Display unit only: geometry stays in millimetres; fields and labels convert when they show a length.
        var units = new[] { "mm", "cm", "m", "in", "ft" };
        var (_, uw) = l.PropRow("Units");
        var cur = Array.IndexOf(units, s.Doc.DisplayLengthUnit);
        var nu = ui.Dropdown(uw, "doc:units", cur, units);
        if (nu != cur && nu >= 0) { s.Doc.DisplayLengthUnit = units[nu]; s.Commit("Units"); }
        l.Label($"{s.Doc.Features.Count} features · {s.State.Bodies.Count} bodies" + (s.Result != null ? $" · {s.Result.TotalMilliseconds:F0} ms" : ""), t.TextDim, FontSize.Small);
        if (l.Panel("theme", "Interface", false, "display"))
        {
            var (_, tw) = l.PropRow("Theme");
            var idx = ui.Theme == Theme.Dark ? 1 : 0;
            var ni = ui.Segmented(tw, "theme", idx, new[] { "Light", "Dark" });
            if (ni != idx) wb.SetTheme(ni == 1 ? Theme.Dark : Theme.Light);
            var (_, nw) = l.PropRow("Navigation");
            var nav = (int)wb.Prefs.Navigation;
            // Mouse navigation style of the 3D view (which buttons orbit, pan and zoom); the index is the enum value.
            var nn = ui.Segmented(nw, "nav", nav, new[] { "Fusion", "Blender" });
            if (nn != nav) wb.Prefs.Navigation = (NavigationStyle)nn;
            var (_, dw) = l.PropRow("Preview delay");
            var delay = wb.Prefs.LivePreviewDelay;
            if (ui.NumberField(dw, "pref:livedelay", ref delay, new NumberFormat("s", 2, 0.1, 0, 10))) { wb.Prefs.LivePreviewDelay = delay; wb.Prefs.Save(); }
            // The ViewCube and dragged numbers: cursor hidden and held, so the drag does not stop at the screen's edge.
            var (_, ew) = l.PropRow("Endless drag");
            int endless = wb.Prefs.EndlessDrag ? 0 : 1;
            int ne = ui.Segmented(ew, "pref:endless", endless, new[] { "On", "Off" });
            if (ne != endless) { wb.Prefs.EndlessDrag = ne == 0; wb.Prefs.Save(); }
            // Sketching: no perspective while a sketch is drawn, and an angled view of the result when it is left.
            var (_, sw) = l.PropRow("Sketch view");
            int flat = wb.Prefs.SketchFlatView ? 0 : 1;
            int nf = ui.Segmented(sw, "pref:sketchview", flat, new[] { "Flat, then angled", "Turn only" });
            if (nf != flat) { wb.Prefs.SketchFlatView = nf == 0; wb.Prefs.Save(); }
            var (_, aw) = l.PropRow("Autosave");
            var mins = wb.Prefs.AutosaveMinutes;
            if (ui.NumberField(aw, "pref:autosave", ref mins, new NumberFormat("min", 1, 0.5, 0, 120))) { wb.Prefs.AutosaveMinutes = mins; wb.Prefs.Save(); }
        }
        if (l.Panel("viewcube", "View Cube", false, "home")) ViewCubeUi.Draw(l, wb);
        // The library (desktop): its folder, and Change... (the system's folder chooser). Changing moves no files.
        if (wb.Library is { } lib && l.Panel("library", "Library", false, "folder"))
        {
            var (_, fw) = l.PropRow("Folder");
            var change = new Rect(fw.Right - 78, fw.Y, 78, fw.H);
            var pathRect = new Rect(fw.X, fw.Y, Math.Max(10, fw.W - 84), fw.H);
            ui.P.PushClip(pathRect);
            ui.P.TextIn(lib.Root, pathRect, t.Text, HAlign.Left, FontSize.Small);
            ui.P.PopClip();
            ui.SetTooltip(ui.Id("pref:libraryroot"), lib.Root, pathRect);
            ui.Behavior(ui.Id("pref:libraryroot"), pathRect);
            if (ui.Button(change, "Change…", tooltip: "Choose another folder for the library", idOverride: "pref:librarychange")) wb.Post(wb.ChooseLibraryFolder);
            if (string.IsNullOrEmpty(wb.Prefs.LibraryRoot)) l.Wrapped("Not chosen yet: the first save into the library uses this folder.", t.TextDim);
            l.Wrapped("Changing the folder does not move any files: designs saved in the old folder stay there and open as designs outside the library.", t.TextDim);
        }
        if (l.Panel("features", "Features", false, "gear")) FeaturesUi.Draw(l, wb);
        if (l.Panel("gpu", "Graphics card", false, "display"))
        {
            // Which card the 3D view and the renderer run on, on a computer with more than one. TarazedCad cannot pick
            // one itself (OpenGL has no way to): it asks Windows, which decides when the program starts.
            l.Wrapped($"Running on: {Platform.OpenGL.GL.Renderer}");
            if (!GraphicsCards.IsSupported) l.Wrapped("Choosing between graphics cards is done through Windows; on this system it is the driver's choice.", t.TextDim);
            else
            {
                _cards ??= (GraphicsCards.Names(), GraphicsCards.AskByPreference());
                var (names, (saving, performance)) = _cards.Value;
                var choices = new[] { "Any (Windows decides)", "Power saving" + (saving != null ? ": " + saving : ""), "High performance" + (performance != null ? ": " + performance : "") };
                var (_, gw) = l.PropRow("Use");
                int now = Enum.TryParse<GraphicsCardChoice>(wb.Prefs.GraphicsCard, out var have) ? (int)have : 0;
                int pick = ui.Dropdown(gw, "pref:gpu", now, choices);
                if (pick != now && pick >= 0)
                {
                    wb.Prefs.GraphicsCard = ((GraphicsCardChoice)pick).ToString();
                    wb.Prefs.Save();
                    _cardWritten = Environment.ProcessPath is { } program && GraphicsCards.Store(program, (GraphicsCardChoice)pick);
                    _cardChanged = true;
                }
                if (_cardChanged)
                {
                    l.Wrapped(_cardWritten ? "Takes effect when TarazedCad is started again." : "Windows did not take the setting (its list of programs could not be written).", _cardWritten ? t.TextDim : t.Warning);
                    if (_cardWritten && ui.Button(l.Row(), "Restart now")) { Workbench.RestartRequested = true; wb.Quit(); }
                }
                if (names.Count == 1) l.Wrapped($"This computer has one graphics card ({names[0]}): there is nothing to choose between.", t.TextDim);
                else if (names.Count > 1) l.Wrapped("Graphics cards here: " + string.Join("; ", names) + ". Whether a program is moved is up to Windows and the drivers: \"Running on\" above says where it is.", t.TextDim);
            }
        }
        if (l.Panel("kicad", "KiCad", false, "pcb"))
        {
            // Where ${KICADn_3DMODEL_DIR} models are found for every board (boards add their own folders); run Update from File to re-read.
            var (_, kw) = l.PropRow("3D models");
            var folders = wb.Prefs.KicadModelFolders;
            if (ui.TextField(kw, "pref:kicadmodels", ref folders, placeholder: "C:\\Program Files\\KiCad\\…\\3dmodels; …") && folders != wb.Prefs.KicadModelFolders)
            {
                wb.Prefs.KicadModelFolders = folders.Trim();
                Core.Ops.KicadModels.PreferenceFolders = wb.Prefs.KicadModelFolders;
                wb.Prefs.Save();
            }
            l.Wrapped("Also searched: the board's folder, its 3D Model Folders and KICADn_3DMODEL_DIR.");
        }
        if (l.Panel("print3d", "3D Print", false, "print3d"))
        {
            // The slicer 3D Print opens: a program chosen here, or the first one installed.
            var (_, sw) = l.PropRow("Slicer");
            var slicer = wb.Prefs.Slicer;
            if (ui.TextField(sw, "pref:slicer", ref slicer, placeholder: "Automatic") && slicer != wb.Prefs.Slicer)
            {
                wb.Prefs.Slicer = slicer.Trim().Trim('"');
                Core.Ops.Slicers.PreferencePath = wb.Prefs.Slicer;
                wb.Prefs.Save();
            }
            var installed = Core.Ops.Slicers.Installed();
            var chosen = Core.Ops.Slicers.Resolve(wb.Prefs.Slicer, installed, out _);
            if (chosen != null) l.Wrapped($"Uses {chosen.Name}: {chosen.Path}", t.TextDim);
            else l.Wrapped(wb.Prefs.Slicer.Length > 0 ? $"Not found: {wb.Prefs.Slicer}" : "No slicer installed.", t.Warning);
            if (installed.Count > 1) l.Wrapped("Installed: " + string.Join(", ", installed.Select(a => a.Name)) + ".", t.TextDim);
            l.Wrapped("Empty: the first installed of " + string.Join(", ", Core.Ops.Slicers.Known.Select(k => k.Name)) + ". Or paste the path of a slicer's program.", t.TextDim);
        }
    }
}

/// <summary>
/// The Appearance section of a selected body's properties (Fusion's Appearance dialog as a panel): a category filter and
/// the material swatches; clicking one applies it to the selected bodies and faces' bodies.
/// </summary>
internal static class AppearanceUi
{
    private static string s_category = "All";
    private static string s_hex = "";

    /// <summary>The plain colours offered as swatches, by name (Core's list).</summary>
    public static (string Name, string Hex)[] Colours => Core.RenderBridge.FaceAppearance.Colours;

    /// <summary>Where each thing to click was drawn last: "col:#RRGGBB" a colour, "mat:Name" a material,
    /// "unpaint:body:paint" the button that takes a paint off, "smooth" and "similar" the two selection buttons.
    /// A test clicks there.</summary>
    internal static readonly Dictionary<string, Rect> Drawn = new();

    /// <summary>What a click will paint, in words: "Body1", "3 faces of Body1", "Body1 and 2 faces of Body2".</summary>
    public static string Target(Workbench wb, IReadOnlyList<string> bodies, IReadOnlyList<(string Body, int Face)> faces)
    {
        var s = wb.Session;
        string Name(string key) => s.Doc.Bodies.TryGetValue(key, out var m) && m.Name != null ? m.Name : s.State.Body(key)?.DefaultName ?? key;
        var parts = new List<string>();
        if (bodies.Count == 1) parts.Add(Name(bodies[0])); else if (bodies.Count > 1) parts.Add($"{bodies.Count} bodies");
        foreach (var g in faces.GroupBy(f => f.Body)) parts.Add($"{g.Count()} face{(g.Count() == 1 ? "" : "s")} of {Name(g.Key)}");
        return string.Join(" and ", parts);
    }

    public static void Draw(Layout l, Workbench wb, IReadOnlyList<string> bodies, IReadOnlyList<(string Body, int Face)> faces)
    {
        var ui = l.Ui; var p = ui.P; var t = ui.Theme;
        var s = wb.Session;
        Drawn.Clear();
        // What is about to be painted.
        l.Label(Target(wb, bodies, faces), t.Text, FontSize.Normal);
        // A click on a material or a colour: the selected faces on their own, the selected bodies whole.
        void Paint(string? material, string? hex)
        {
            if (bodies.Count > 0)
            {
                if (material != null) wb.Call("body.appearance", new() { ["bodies"] = bodies.ToList(), ["material"] = material });
                else wb.Call("body.color", new() { ["bodies"] = bodies.ToList(), ["color"] = hex });
            }
            if (faces.Count > 0)
                wb.Call("body.face_appearance", new() { ["faces"] = faces.Select(f => $"{f.Body}:{f.Face}").ToList(), ["material"] = material ?? "", ["color"] = hex ?? "" });
        }
        if (faces.Count > 0)
        {
            // Growing the selection: a tube is several faces, a polyhedron's hollows twenty or sixty.
            var row = l.Row();
            var half = (row.W - 6) / 2;
            Drawn["smooth"] = new Rect(row.X, row.Y, half, row.H);
            Drawn["similar"] = new Rect(row.X + half + 6, row.Y, half, row.H);
            if (ui.Button(new Rect(row.X, row.Y, half, row.H), "Smooth Run", "select", ButtonStyle.Normal, tooltip: "Also select every face that joins on smoothly from the selected ones (a pipe's straights and bends)"))
                wb.Call("select.smooth_faces");
            if (ui.Button(new Rect(row.X + half + 6, row.Y, half, row.H), "Similar Faces", "select", ButtonStyle.Normal, tooltip: "Also select every face of the body that is the same kind and size as a selected one (all the dimples, all the holes of one size)"))
                wb.Call("select.similar_faces");
        }

        // ---- plain colours: swatches and a box for any #RRGGBB
        l.Heading("Colour");
        // All the swatches on one line where the panel is wide enough for them at 20 px or more; otherwise 26 px
        // swatches on as many lines as it takes.
        float sw = MathF.Floor((l.Width + 4) / Colours.Length - 4);
        if (sw < 20) sw = 26; else sw = Math.Min(sw, 26);
        int perLine = Math.Max(1, (int)((l.Width + 4) / (sw + 4)));
        for (int i = 0; i < Colours.Length; i += perLine)
        {
            var rr = l.Row(sw);
            for (int c = 0; c < perLine && i + c < Colours.Length; c++)
            {
                var (name, hex) = Colours[i + c];
                var cr = new Rect(rr.X + c * (sw + 4), rr.Y, sw, sw);
                var id = ui.Id("col:" + hex);
                Drawn["col:" + hex] = cr;
                var (hov, _, clicked) = ui.Behavior(id, cr);
                p.FillRoundRect(cr, 5, Col.Hex(hex));
                p.StrokeRoundRect(cr, 5, hov ? 2 : 1, hov ? t.Accent : Col.Black.WithAlpha(0.25f));
                ui.SetTooltip(id, $"{name}  {hex}\nClick to paint {Target(wb, bodies, faces)}", cr);
                if (clicked) Paint(null, hex);
            }
        }
        {
            var (_, hw) = l.PropRow("Other");
            var text = s_hex;
            if (ui.TextField(hw, "app:hex", ref text, placeholder: "#RRGGBB"))
            {
                s_hex = text.Trim();
                if (s_hex.Length > 0)
                {
                    if (Core.Ops.FaceArgs.Colour(s_hex) is not { } typed) s.Report(Core.Ops.ReportLevel.Warning, Core.Ops.FaceArgs.NotAColour(s_hex));
                    else Paint(null, typed.ToHex());
                }
            }
        }

        // ---- the faces of these bodies that are painted on their own, by paint, each with a button to take it off
        foreach (var key in bodies.Concat(faces.Select(f => f.Body)).Distinct().ToList())
        {
            var b = s.State.Body(key);
            if (b == null) continue;
            var painted = Core.RenderBridge.FaceAppearance.For(s.Doc, b, b.Mesh(s.Kernel, s.Evaluator.Tessellation));
            if (painted == null) continue;
            var rows = painted.Groups.Where(g => g.User).Select(g => (g.Label, Text: $"{g.Faces.Length} face{(g.Faces.Length == 1 ? "" : "s")}", (Materials.PbrMaterial?)g.Material)).ToList();
            if (painted.Lost > 0) rows.Add(("not found", $"{painted.Lost} face{(painted.Lost == 1 ? "" : "s")} no longer there", null));
            if (rows.Count == 0) continue;
            l.Heading($"Painted faces of {Target(wb, new[] { key }, Array.Empty<(string, int)>())}");
            foreach (var (label, text, mat) in rows)
            {
                var rr = l.Row();
                if (mat != null) Swatch(p, new Vec2f(rr.X + 10, rr.CenterY), 8, mat);
                // A swatch's colour is listed by its name too ("Sheet Orange #FAA84D: 5 faces").
                var named = Colours.FirstOrDefault(c => c.Hex.Equals(label, StringComparison.OrdinalIgnoreCase)).Name;
                var shown = named != null ? $"{named} {label}" : label;
                p.TextIn(label == "not found" ? text : $"{shown}: {text}", new Rect(rr.X + 24, rr.Y, rr.W - 24 - rr.H - 4, rr.H), label == "not found" ? t.TextDim : t.Text, HAlign.Left, FontSize.Small);
                Drawn[$"unpaint:{key}:{label}"] = new Rect(rr.Right - rr.H, rr.Y, rr.H, rr.H);
                if (ui.IconButton(new Rect(rr.Right - rr.H, rr.Y, rr.H, rr.H), "delete", "Take this paint off its faces", id: $"unpaint:{key}:{label}"))
                    wb.Call("body.clear_face_appearance", new() { ["bodies"] = new List<string> { key }, ["paint"] = label });
            }
        }

        // ---- materials
        l.Heading("Material");
        var cats = new[] { "All" }.Concat(MaterialLibrary.Categories).ToList();
        var (_, cw) = l.PropRow("Category");
        var ni = ui.Dropdown(cw, "app:cat", cats.IndexOf(s_category), cats);
        if (ni >= 0) s_category = cats[ni];
        var current = bodies.Select(b => s.State.Body(b)).Where(b => b != null)
            .Select(b => Core.RenderBridge.RenderService.MaterialFor(s.Doc, b!).Name).Distinct().ToList();
        if (bodies.Count > 0) l.Label(current.Count == 1 ? $"Current: {current[0]}" : $"{bodies.Count} bodies", t.TextDim, FontSize.Small);
        // A grid of 78 px swatch cells: as many columns as fit, stretched to fill the width; one layout row per line.
        var mats = MaterialLibrary.All.Where(m => s_category == "All" || m.Category == s_category).ToList();
        const float cell = 78;
        int perRow = Math.Max(1, (int)(l.Width / cell));
        var cw2 = l.Width / perRow;
        var what = Target(wb, bodies, faces);
        for (int row = 0; row * perRow < mats.Count; row++)
        {
            var rr = l.Row(cell);
            for (int c = 0; c < perRow && row * perRow + c < mats.Count; c++)
            {
                var m = mats[row * perRow + c];
                var cr = new Rect(rr.X + c * cw2 + 2, rr.Y, cw2 - 4, cell);
                var id = ui.Id("mat:" + m.Name);
                Drawn["mat:" + m.Name] = cr;
                var (hov, _, clicked) = ui.Behavior(id, cr);
                bool isCurrent = faces.Count == 0 && current.Count == 1 && current[0] == m.Name;
                if (hov || isCurrent) p.FillRoundRect(cr, 6, isCurrent ? t.Accent.WithAlpha(40) : t.RowHover);
                Swatch(p, new Vec2f(cr.CenterX, cr.Y + 26), 21, m);
                p.TextIn(m.Name, new Rect(cr.X + 2, cr.Y + 50, cr.W - 4, 26), t.Text, HAlign.Center, FontSize.Small);
                ui.SetTooltip(id, $"{m.Name}\n{m.Category} · metallic {m.Metallic:F1} · roughness {m.Roughness:F2}\nClick to paint {what}", cr);
                if (clicked) Paint(m.Name, null);
            }
        }
    }

    /// <summary>Cheap shaded-sphere swatch approximating the material (base colour, metal, roughness, glass).</summary>
    public static void Swatch(IPainter p, Vec2f c, float radius, Materials.PbrMaterial m)
    {
        var (r8, g8, b8, _) = m.BaseColor.ToSrgb8();
        var baseCol = new Col(r8, g8, b8);
        var dark = baseCol.Mul(m.Metallic > 0.5f ? 0.35f : 0.55f);
        // Fake shading lit from the top left: ten filled circles from large and dark to small and light, each smaller
        // one shifted further towards the top left, where the white highlight dot sits (smaller and brighter for
        // smoother materials). Glass is drawn see-through; emissive materials get a yellow ring.
        int steps = 10;
        for (int i = steps; i >= 1; i--)
        {
            var t = i / (float)steps;
            var col = Col.Lerp(baseCol.Lighten(0.15f), dark, t);
            if (m.Transmission > 0.5f) col = col.WithAlpha(0.35f + 0.4f * t);
            p.FillCircle(new Vec2f(c.X - radius * 0.18f * (1 - t), c.Y - radius * 0.18f * (1 - t)), radius * t, col);
        }
        var spec = m.Roughness < 0.3f ? 0.9f : m.Roughness < 0.6f ? 0.5f : 0.15f;
        p.FillCircle(new Vec2f(c.X - radius * 0.35f, c.Y - radius * 0.38f), radius * (0.12f + m.Roughness * 0.25f), Col.White.WithAlpha(spec));
        if (m.Emission.Luminance > 0.01f) p.StrokeCircle(c, radius + 2, 2, Col.Hex("#FFE58A"));
        p.StrokeCircle(c, radius, 1, Col.Black.WithAlpha(0.25f));
    }
}
