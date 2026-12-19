using TarazedCad.Core.Data;
using TarazedCad.Core.Eval;
using TarazedCad.Core.Features;
using TarazedCad.Core.Ops;
using TarazedCad.UI.Screen;
using TarazedCad.UI.Toolkit;

namespace TarazedCad.UI.Editors;

/// <summary>Fusion's Browser: the design tree (origin, bodies, sketches, construction, components) with visibility toggles.</summary>
/// <remarks>
/// The tree is not stored anywhere: every frame <see cref="Draw"/> walks the document (and the evaluated state, for
/// bodies) and emits one 22 px <see cref="Row"/> per node, indented 14 px per depth, from the top down. A node's
/// children are drawn only when Row reports it expandable and open, so the code nests the way the tree does.
/// The only state kept is which nodes are folded (by key, e.g. "bodies:" + component id) and a rename in progress.
/// Each row is given what its clicks do (select, eye toggle, double-click, rename, context menu). Most of these are
/// operator calls; the eyes of the origin, sketches and construction items flip an entry of the document's hidden
/// list directly.
/// </remarks>
public sealed class BrowserEditor : Editor
{
    /// <summary>Keys of folded nodes (others are open); Origin, Named Views and Document Settings start folded.</summary>
    private readonly HashSet<string> _collapsed = new() { "origin", "views", "settings" };

    /// <summary>Opens Document Settings in the tree (Document Settings command, Browser row).</summary>
    /// <param name="section">A section of the settings to open as well, by its panel's id ("features").</param>
    public void ExpandDocumentSettings(string? section = null) { _collapsed.Remove("doc"); _collapsed.Remove("settings"); _openSection = section; }
    private string? _openSection;

    /// <summary>The sheet metal rule whose values are open under its row, or null.</summary>
    private string? _sheetRule;
    /// <summary>Opens the Sheet Metal Rules in the tree with a rule's values shown (the named one; else the one open before, or the first).</summary>
    public void ExpandSheetRules(string? name)
    {
        _collapsed.Remove("doc"); _collapsed.Remove("sheetrules");
        var rules = Wb.Session.Doc.SheetMetalRules;
        _sheetRule = rules.FirstOrDefault(r => string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase))?.Name
            ?? rules.FirstOrDefault(r => string.Equals(r.Name, _sheetRule, StringComparison.OrdinalIgnoreCase))?.Name ?? rules.FirstOrDefault()?.Name;
        _scroll = 0;
    }
    internal string? OpenSheetRule => _sheetRule;

    private void ToggleOpen(string key) { if (!_collapsed.Remove(key)) _collapsed.Add(key); }
    private string? _renaming;
    private string _renameText = "";

    public BrowserEditor(Workbench wb) : base(wb) { }
    public override SpaceType Type => SpaceType.Browser;
    public override string Title => "Browser";
    public override string Icon => "menu";

    private float _y;
    private Rect _area;
    private float _scroll;

    // Which groups are folded and how far the tree is scrolled belong to the design: each tab has its own.
    private sealed record TabTree(HashSet<string> Folded, HashSet<string> Seen, float Scroll, string? Section);

    public override object? SaveTabState() => new TabTree(new(_collapsed), new(_seenGroups), _scroll, _openSection);

    public override void RestoreTabState(object? state)
    {
        _renaming = null;
        _collapsed.Clear();
        _seenGroups.Clear();
        _fileState.Clear();
        if (state is TabTree tree)
        {
            _collapsed.UnionWith(tree.Folded); _seenGroups.UnionWith(tree.Seen); _scroll = tree.Scroll; _openSection = tree.Section;
        }
        else
        {
            _collapsed.UnionWith(new[] { "origin", "views", "settings" }); _scroll = 0; _openSection = null;
        }
    }


    public override void Draw(Rect r)
    {
        _area = r;
        P.FillRect(r, T.Panel);
        _scroll = Ui.BeginScroll(r, "browser");
        _y = r.Y + 4 - _scroll;
        var s = Wb.Session;
        var doc = s.Doc;

        Row("doc", 0, doc.Name + (s.IsDirty ? " *" : ""), "component", expandable: true, onClick: () => s.Selection.Clear(), bold: true, trailing: doc.DisplayLengthUnit);
        if (Open("doc"))
        {
            // (Not while Configurations is switched off in Settings > Features: the design keeps its table, the switch is put away.)
            if (Core.Registry.FeatureSets.PanelOn("Configurations") && doc.Configurations is { Rows.Count: > 0 } cfg)
                Row("configs", 1, $"Configuration: {cfg.ActiveName}", "config", onClick: () => Ui.OpenMenu("brcfg", Ui.In.Mouse, ConfigUi.SwitchMenu(Wb)),
                    onDouble: () => Wb.ShowConfigurations(), trailing: $"{cfg.Rows.Count + 1} variants", context: () => ConfigUi.SwitchMenu(Wb));
            if (Row("settings", 1, $"Document Settings  ·  {doc.DisplayLengthUnit}", "gear", expandable: true, onClick: () => ToggleOpen("settings")) && Open("settings"))
            {
                // Name, units, interface and KiCad settings, edited in place in the tree.
                // A property Layout indented to depth 2 that starts at the tree's current y; the tree continues below
                // wherever the settings ended.
                var l = new Layout(Ui, new Rect(_area.X + 2 + 2 * 14 + 4, _y + 2, _area.W - 10 - 2 * 14 - 8, 10000), _y + 2) { RowH = 22, Spacing = 3 };
                if (_openSection != null) { l.OpenPanel(_openSection); _openSection = null; }
                DocumentSettingsUi.Draw(l, Wb);
                _y = l.Y + 4;
            }
            if (Row("views", 1, "Named Views", "camera", expandable: true) && Open("views"))
                foreach (var v in doc.Views)
                    Row("view:" + v.Name, 2, v.Name, "camera", onDouble: () => Wb.View3D?.RestoreNamedView(v));
            // The sheet metal rules of the design (there are none until the first sheet feature or rule is made):
            // each with its thickness; a double-click opens the rule to change it.
            // A click on a rule opens its values under its row, to be changed in place (SheetRulesUi); "Add rule" is
            // under the rows. SHEET METAL > Sheet Metal Rule... and the button beside a Rule field come here.
            if (doc.SheetMetalRules.Count > 0 && Row("sheetrules", 1, "Sheet Metal Rules", "sheet_rule", expandable: true, onClick: () => ToggleOpen("sheetrules")) && Open("sheetrules"))
            {
                Layout Fields() => new(Ui, new Rect(_area.X + 2 + 3 * 14 + 4, _y + 2, _area.W - 10 - 3 * 14 - 8, 10000), _y + 2) { RowH = 22, Spacing = 3 };
                foreach (var rule in doc.SheetMetalRules.ToList())
                {
                    bool chosen = string.Equals(_sheetRule, rule.Name, StringComparison.OrdinalIgnoreCase);
                    var name = rule.Name;
                    Row("sheetrule:" + name, 2, name, "sheet_rule", selected: chosen, onClick: () => _sheetRule = chosen ? null : name, trailing: rule.Thickness);
                    if (!chosen) continue;
                    var l = Fields();
                    _sheetRule = SheetRulesUi.Draw(l, Wb, name);
                    _y = l.Y + 4;
                }
                var add = Fields();
                if (SheetRulesUi.DrawAdd(add, Wb) is { } added) _sheetRule = added;
                _y = add.Y + 4;
            }
            OriginRows();
            ComponentContents(doc.Root, 1);
        }
        Ui.EndScroll(r, "browser", _y + _scroll - r.Y + 8);
    }

    private bool Open(string key) => !_collapsed.Contains(key);

    private void OriginRows()
    {
        var doc = Wb.Session.Doc;
        bool vis = !doc.HiddenItems.Contains("origin");
        if (Row("origin", 1, "Origin", "point", expandable: true, eye: vis, onEye: () => Toggle("origin")) && Open("origin"))
        {
            foreach (var (name, icon) in new[] { ("XY", "plane"), ("XZ", "plane"), ("YZ", "plane"), ("X", "axis"), ("Y", "axis"), ("Z", "axis") })
            {
                var kind = icon == "plane" ? SelKind.OriginPlane : SelKind.OriginAxis;
                var item = new SelItem(kind, name);
                Row("origin:" + name, 2, name, icon, selected: Wb.Session.Selection.Contains(item), onClick: () => Select(item));
            }
        }
    }

    private void Toggle(string key)
    {
        var h = Wb.Session.Doc.HiddenItems;
        if (!h.Remove(key)) h.Add(key);
        Wb.RequestRedraw();
    }

    /// <summary>
    /// One component's subtree: its bodies, KiCad board references, then (root only) sketches, construction, joints
    /// and the exploded view, then each child component, recursively one level deeper.
    /// </summary>
    private void ComponentContents(ComponentData comp, int depth)
    {
        var s = Wb.Session;
        var doc = s.Doc;
        // Bodies come from the evaluated state (what the timeline produced up to the marker), not from the document.
        // (Not those an add-on workspace draws while that workspace is closed: Flow's pictures are not the design's.)
        var bodies = s.State.Bodies.Where(b => b.ComponentId == comp.Id && (doc.ShownLane == null || doc.LaneOf(b) is not { Length: > 0 } lane || lane == doc.ShownLane)).ToList();
        if (bodies.Count > 0 && Row("bodies:" + comp.Id, depth, "Bodies", "body", expandable: true) && Open("bodies:" + comp.Id))
        {
            foreach (var b in bodies)
            {
                var item = new SelItem(SelKind.Body, b.Key);
                var meta = doc.Bodies.GetValueOrDefault(b.Key);
                var visible = meta?.Visible ?? true;
                var name = Wb.BodyName(b);
                // A body drawn by a feature that carries a mark (a flow study out of date) shows the mark too; a body
                // with a note of its own from the feature that made it (a STEP solid built loosely) shows that.
                var maker = doc.FindFeature(b.CreatedBy) as IFeatureMark;
                var note = b.IsReference ? null : maker?.BodyNote(b.Key);
                var (badge, badgeTip) = b.IsReference ? (maker?.MarkIcon, maker?.MarkIcon != null ? maker.MarkTip : null) : note != null ? ("warning", note) : ((string?)null, (string?)null);
                Row("body:" + b.Key, depth + 1, name, b.IsReference ? "file" : "body", selected: s.Selection.Contains(item), eye: visible,
                    onEye: () => Wb.Call("body.visibility", new() { ["bodies"] = new List<string> { b.Key } }),
                    onClick: () => Select(item), renameKey: "body:" + b.Key, onRename: n => Wb.Call("body.rename", new() { ["body"] = b.Key, ["name"] = n }),
                    context: () => BodyMenu(b), swatch: Wb.BodyColor(b), badge: badge, badgeTip: badgeTip);
            }
        }
        foreach (var kf in doc.Features.Take(doc.ActiveCount).OfType<KicadBoardFeature>().Where(k => k.BoardComponentId == comp.Id))
            ReferenceRows(kf, depth);
        // Only features before the timeline marker are listed (Take(ActiveCount)): rolled-back ones do not exist yet.
        if (comp.ParentId == null)
        {
            var sketches = doc.Features.Take(doc.ActiveCount).OfType<SketchFeature>().ToList();
            if (sketches.Count > 0 && Row("sketches", depth, "Sketches", "sketch", expandable: true) && Open("sketches"))
                foreach (var sk in sketches)
                {
                    var item = new SelItem(SelKind.Sketch, sk.Id);
                    bool vis = !doc.HiddenItems.Contains(sk.Id);
                    Row("sketch:" + sk.Id, depth + 1, sk.Name, "sketch", selected: s.Selection.Contains(item), eye: vis, onEye: () => Toggle(sk.Id),
                        onClick: () => Select(item), onDouble: () => Wb.Call("sketch.edit", new() { ["sketch"] = sk.Id }),
                        renameKey: "feat:" + sk.Id, onRename: n => Wb.Call("timeline.rename", new() { ["feature"] = sk.Id, ["name"] = n }),
                        context: () => FeatureMenu(sk), error: sk.Health == FeatureHealth.Error);
                }
            var cons = doc.Features.Take(doc.ActiveCount).Where(f => f is ConstructionPlaneFeature or ConstructionAxisFeature or ConstructionPointFeature).ToList();
            if (cons.Count > 0 && Row("construction", depth, "Construction", "plane", expandable: true) && Open("construction"))
                foreach (var f in cons)
                {
                    var kind = f is ConstructionPlaneFeature ? SelKind.ConstructionPlane : SelKind.ConstructionAxis;
                    var item = new SelItem(kind, f.Id);
                    bool vis = !doc.HiddenItems.Contains(f.Id);
                    Row("cons:" + f.Id, depth + 1, f.Name, f.Info.Icon, selected: s.Selection.Contains(item), eye: vis, onEye: () => Toggle(f.Id),
                        onClick: () => Select(item), onDouble: () => Wb.Call("timeline.edit_feature", new() { ["feature"] = f.Id }, invoke: true),
                        context: () => FeatureMenu(f), error: f.Health == FeatureHealth.Error);
                }
        }
        if (comp.ParentId == null) AssemblyRows(depth);
        bool board = doc.Features.OfType<KicadBoardFeature>().Any(k => k.BoardComponentId == comp.Id);
        foreach (var child in doc.Components.Where(c => c.ParentId == comp.Id))
        {
            // A board's footprint components start folded (a board has many parts).
            if (board && _seenGroups.Add("comp:" + child.Id)) _collapsed.Add("comp:" + child.Id);
            var item = new SelItem(SelKind.Component, child.Id);
            // A linked model's component: the link icon, and its mark (newer version / source gone) with the reason as tooltip.
            var link = doc.Features.OfType<LinkedModelFeature>().FirstOrDefault(l => l.TopComponentId == child.Id);
            if (Row("comp:" + child.Id, depth, child.Name, link != null ? "link" : "component", expandable: true, selected: s.Selection.Contains(item), eye: child.Visible,
                    onEye: () => Wb.Call("component.visibility", new() { ["component"] = child.Id }), onClick: () => Select(item),
                    renameKey: "comp:" + child.Id, onRename: n => Wb.Call("component.rename", new() { ["component"] = child.Id, ["name"] = n }),
                    trailing: child.Grounded ? "grounded" : BoardFileChanged(child.Id) ? "file changed" : null, context: () => ComponentMenu(child),
                    badge: link != null ? TimelineBar.LinkMark(link) : null, badgeTip: link?.StateTip)
                && Open("comp:" + child.Id))
                ComponentContents(child, depth + 1);
        }
    }

    // ---------------- references published by a feature (KiCad board) ----------------

    private readonly HashSet<string> _seenGroups = new();
    private readonly Dictionary<string, (DateTime Checked, bool Changed)> _fileState = new();

    /// <summary>True when the board file behind a KiCad board component was saved after it was read (checked every 2 s).</summary>
    private bool BoardFileChanged(string componentId)
    {
        var kf = Wb.Session.Doc.Features.OfType<KicadBoardFeature>().FirstOrDefault(k => k.BoardComponentId == componentId);
        if (kf == null || kf.SourceTime == null || kf.SourcePath.Length == 0) return false;
        var key = kf.Id + "|" + kf.SourceTime.Value.Ticks;
        if (_fileState.TryGetValue(key, out var st) && (DateTime.UtcNow - st.Checked).TotalSeconds < 2) return st.Changed;
        bool changed;
        try { changed = File.Exists(kf.SourcePath) && File.GetLastWriteTimeUtc(kf.SourcePath) > kf.SourceTime.Value.AddSeconds(1); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { changed = false; }
        _fileState[key] = (DateTime.UtcNow, changed);
        return changed;
    }

    /// <summary>The board's named references: outline sketches, board planes, mounting-hole and connector axes/sketches.</summary>
    private void ReferenceRows(KicadBoardFeature kf, int depth)
    {
        var s = Wb.Session;
        var doc = s.Doc;
        // One row per reference key: a part's axis and its sketch share a key and appear as one row.
        var refs = DerivedReferences.Of(s.State, kf.Id).GroupBy(r => r.Key).ToList();
        if (refs.Count == 0) return;
        var group = "refs:" + kf.Id;
        if (_seenGroups.Add(group) && refs.Count > 40) _collapsed.Add(group); // long lists start folded
        if (!Row(group, depth, "References", "axis", expandable: true, trailing: refs.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
                context: () => FeatureMenu(kf)) || !Open(group)) return;
        // Board-wide references first, then parts in reference order.
        foreach (var g in refs.OrderBy(g => g.Any(x => x.Kind == "Axis") ? 1 : 0).ThenBy(g => g.First().Name, StringComparer.OrdinalIgnoreCase))
        {
            var key = g.Key;
            var kinds = g.Select(x => x.Kind).ToHashSet();
            var (kind, icon) = kinds.Contains("Axis") ? (SelKind.ConstructionAxis, "axis") : kinds.Contains("Plane") ? (SelKind.ConstructionPlane, "plane") : (SelKind.Sketch, "sketch");
            var item = new SelItem(kind, key);
            bool vis = !doc.HiddenItems.Contains(key);
            Row("ref:" + key, depth + 1, g.First().Name, icon, selected: s.Selection.Contains(item), eye: vis, onEye: () => Toggle(key), onClick: () => Select(item),
                trailing: kinds.Count > 1 ? "axis + sketch" : null);
        }
    }

    // ---------------- assembly: joints and the exploded view ----------------

    private void AssemblyRows(int depth)
    {
        var s = Wb.Session;
        var doc = s.Doc;
        string? hovered = null;
        var joints = doc.Features.Take(doc.ActiveCount).OfType<JointFeature>().ToList();
        if (joints.Count > 0 && Row("joints", depth, "Joints", "joint", expandable: true, trailing: joints.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)) && Open("joints"))
            foreach (var j in joints)
            {
                var item = new SelItem(SelKind.Feature, j.Id);
                var top = _y;
                var kind = (j.AsBuilt ? "as-built " : "") + j.Type.ToString().ToLowerInvariant();
                Row("joint:" + j.Id, depth + 1, j.Name, j.AsBuilt ? "joint_asbuilt" : "joint", selected: s.Selection.Contains(item), onClick: () => Select(item),
                    onDouble: () => Wb.Call("timeline.edit_feature", new() { ["feature"] = j.Id }, invoke: true),
                    renameKey: "feat:" + j.Id, onRename: n => Wb.Call("timeline.rename", new() { ["feature"] = j.Id, ["name"] = n }),
                    context: () => JointMenu(j), error: j.Health == FeatureHealth.Error, trailing: kind);
                // Hovering a joint row highlights that joint in the viewport.
                if (Ui.IsMouseOver(new Rect(_area.X + 2, top, _area.W - 10, 22)) && !Ui.In.MouseConsumed) hovered = j.Id;
                if (j.Health == FeatureHealth.Error && j.HealthMessage != null) Ui.SetTooltip(Ui.Id("brow:joint:" + j.Id), j.HealthMessage, new Rect(_area.X + 2, top, _area.W - 10, 22));
            }
        if (Wb.View3D is { } v) v.HoverJoint = hovered;
        var ex = doc.Explode;
        if (ex is { Steps.Count: > 0 } && Row("explode", depth, "Exploded View", "explode", expandable: true, trailing: $"{ex.Amount * 100:0} %",
                context: () => ExplodeMenu()) && Open("explode"))
            for (int i = 0; i < ex.Steps.Count; i++)
            {
                var st = ex.Steps[i];
                var names = string.Join(", ", st.Components.Select(c => doc.FindComponent(c)?.Name ?? "?"));
                // A unit direction along a world axis is named (+X, −Z...); any other direction shows no label.
                var d = st.Direction;
                var dir = Math.Abs(d.X) > 0.999 ? (d.X > 0 ? "+X" : "−X") : Math.Abs(d.Y) > 0.999 ? (d.Y > 0 ? "+Y" : "−Y") : Math.Abs(d.Z) > 0.999 ? (d.Z > 0 ? "+Z" : "−Z") : "";
                var id = st.Id; int number = i + 1;
                Row("exstep:" + st.Id, depth + 1, $"{number}. {st.Name}" + (st.Name == names ? "" : $"  ({names})"), "trail",
                    onClick: () => { s.Selection.Set(st.Components.Select(c => new SelItem(SelKind.Component, c)).ToArray()); Wb.OnSelectionChangedByUser(); },
                    trailing: $"{dir} {st.Distance:0.#}",
                    context: () => new List<MenuEntry> { new("Remove Step", () => Wb.Call("assembly.explode_remove_step", new() { ["step"] = id }), "delete") });
            }
    }

    private IReadOnlyList<MenuEntry> JointMenu(JointFeature j)
    {
        var list = new List<MenuEntry>
        {
            new("Edit Joint", () => Wb.Call("timeline.edit_feature", new() { ["feature"] = j.Id }, invoke: true), "edit"),
        };
        if (j.Type != Core.Assemble.JointType.Rigid && j.Health != FeatureHealth.Error)
            list.Add(new("Animate", () => { Wb.Session.Selection.Set(new SelItem(SelKind.Feature, j.Id)); Wb.Call("view3d.motion", new() { ["source"] = j.Id, ["play"] = true }); }, "motion"));
        list.Add(MenuEntry.Separator);
        list.AddRange(Wb.FeatureContextMenu(j));
        return list;
    }

    private IReadOnlyList<MenuEntry> ComponentMenu(ComponentData c)
    {
        var list = BaseComponentMenu(c);
        // A KiCad board's component offers Update from File.
        if (Wb.Session.Doc.Features.OfType<KicadBoardFeature>().FirstOrDefault(k => k.BoardComponentId == c.Id) is { } kf)
            list.Insert(0, new("Update from File", () => Wb.Call("insert.kicad_resync", new() { ["feature"] = kf.Id }), "refresh"));
        // A linked model's component offers the link's own commands (Update, Break Link, Open Source, Replace Source).
        if (Wb.Session.Doc.Features.OfType<LinkedModelFeature>().FirstOrDefault(l => l.TopComponentId == c.Id) is { } link)
        {
            list.Insert(0, MenuEntry.Separator);
            foreach (var (label, op, icon) in link.Commands.Reverse()) list.Insert(0, new(label, () => Wb.Call(op, new() { ["feature"] = link.Id }), icon));
        }
        return list;
    }

    private List<MenuEntry> BaseComponentMenu(ComponentData c) => new List<MenuEntry>
    {
        new(c.Grounded ? "Unground" : "Ground", () => Wb.Call("component.ground", new() { ["component"] = c.Id, ["grounded"] = !c.Grounded }), "ground"),
        new("Rename", () => { _renaming = "comp:" + c.Id; _renameText = c.Name; Ui.FocusText("rename:comp:" + c.Id, c.Name); }, "rename"),
        new("Show/Hide", () => Wb.Call("component.visibility", new() { ["component"] = c.Id }), "eye"),
        MenuEntry.Separator,
        new("Explode Step…", () => { Wb.Session.Selection.Set(new SelItem(SelKind.Component, c.Id)); Wb.View3D?.ToggleExplodeTool(true); }, "explode"),
        MenuEntry.Separator,
        new("Delete", () => Wb.Call("component.delete", new() { ["components"] = new List<string> { c.Id } }), "delete", "Del"),
    };

    private IReadOnlyList<MenuEntry> ExplodeMenu()
    {
        var ex = Wb.Session.Doc.Explode;
        return new List<MenuEntry>
        {
            new("Play", () => Wb.Call("view3d.motion", new() { ["source"] = "explode", ["play"] = true }), "play"),
            new("Explode Fully", () => Wb.Call("assembly.explode", new() { ["amount"] = "100%" }), "explode"),
            new("Collapse", () => Wb.Call("assembly.explode_reset"), "explode_reset"),
            new("Trail Lines", () => Wb.Call("assembly.trail_lines", new() { ["show"] = !(ex?.ShowTrails ?? true), ["render"] = ex?.RenderTrails ?? false }), "trail", Checked: ex?.ShowTrails ?? true),
            MenuEntry.Separator,
            new("Delete All Steps", () => Wb.Call("assembly.explode_reset", new() { ["clear"] = true }), "delete"),
        };
    }

    /// <summary>Click selects the item alone; Ctrl or Shift click adds it to or removes it from the selection.</summary>
    private void Select(SelItem item)
    {
        var sel = Wb.Session.Selection;
        // A command that is waiting for a pick (Create Sketch asking for its plane) takes a click here as it takes
        // one in the view: an origin plane that lies inside a body is far easier to click in this list.
        if (Wb.Session.ActiveModal is IModalPickOperator pick && pick.PickKinds.Contains(item.Kind))
        {
            Wb.Session.HandleModal(new OpEvent { Type = "mouse_down", Key = "LeftMouse", Hover = item });
            Wb.RequestRedraw();
            return;
        }
        if (Ui.In.Ctrl || Ui.In.Shift) sel.Toggle(item); else sel.Set(item);
        Wb.OnSelectionChangedByUser();
    }

    internal IReadOnlyList<MenuEntry> BodyMenu(EvalBody b)
    {
        var list = new List<MenuEntry>
        {
            new("Rename", () => { _renaming = "body:" + b.Key; _renameText = Wb.BodyName(b); Ui.FocusText("rename:body:" + b.Key, _renameText); }, "rename"),
            new("Move/Copy", () => MoveBodies(b.Key), "move", "M"),
        };
        // The right-clicked body, or all the selected bodies when it is one of them (as Move/Copy takes them): made
        // into a component; and a flat pattern's body written out as DXF.
        var sel = Wb.Session.Selection;
        var keys = sel.Contains(new SelItem(SelKind.Body, b.Key)) ? sel.OfKind(SelKind.Body).Select(i => i.Key).Distinct().ToList() : new List<string> { b.Key };
        if (Wb.ConvertToComponent(keys) is { } convert) list.Add(convert);
        if (Wb.ExportFlatPatternOf(new[] { b.Key }) is { } flat) list.Add(flat);
        list.AddRange(new MenuEntry[]
        {
            new("Appearance…", () => { Wb.Session.Selection.Set(new SelItem(SelKind.Body, b.Key)); Wb.ShowAppearance(); }, "appearance"),
            new("Show/Hide", () => Wb.Call("body.visibility", new() { ["bodies"] = new List<string> { b.Key } }), "eye"),
            new("Isolate", () => Wb.Isolate(b.Key), "select"),
            new("Properties", () => { Wb.Session.Selection.Set(new SelItem(SelKind.Body, b.Key)); Wb.Call("inspect.properties"); }, "inspect"),
            ConfigUi.BodyMenu(Wb, b.Key),
            MenuEntry.Separator,
            new("Delete", () => Wb.Call("body.delete", new() { ["bodies"] = new List<string> { b.Key } }), "delete"),
        });
        return list;
    }

    /// <summary>Move/Copy on the right-clicked body, or on all selected bodies when it is one of them.</summary>
    private void MoveBodies(string key)
    {
        var sel = Wb.Session.Selection;
        var item = new SelItem(SelKind.Body, key);
        if (!sel.Contains(item)) sel.Set(item);
        else sel.Set(sel.OfKind(SelKind.Body).ToArray());
        Wb.Call("feature.move", invoke: true);
    }

    internal IReadOnlyList<MenuEntry> FeatureMenu(Feature f) => Wb.FeatureContextMenu(f);

    /// <summary>Draws one tree row and handles its interactions. Returns true when the row is expandable and open.</summary>
    private bool Row(string key, int depth, string label, string icon, bool expandable = false, bool selected = false, bool? eye = null,
        Action? onEye = null, Action? onClick = null, Action? onDouble = null, string? renameKey = null, Action<string>? onRename = null,
        Func<IReadOnlyList<MenuEntry>>? context = null, bool bold = false, string? trailing = null, Col? swatch = null, bool error = false,
        string? badge = null, string? badgeTip = null)
    {
        const float rowH = 22;
        var r = new Rect(_area.X + 2, _y, _area.W - 10, rowH);
        _y += rowH;
        // Scrolled out of view: only advance y (for the scroll height) and tell the caller whether to descend.
        if (r.Bottom < _area.Y || r.Y > _area.Bottom) return expandable && Open(key);
        var id = Ui.Id("brow:" + key);
        var (hov, _, clicked) = Ui.Behavior(id, r);
        if (selected) P.FillRoundRect(r, 3, T.RowSelected);
        else if (hov) P.FillRoundRect(r, 3, T.RowHover);
        // Left to right: chevron, eye, icon, colour swatch, label, trailing note. The chevron and eye take a click that
        // lands on them; otherwise the click goes to the row as a whole.
        float x = r.X + 4 + depth * 14;
        if (expandable)
        {
            var cr = new Rect(x, r.CenterY - 7, 14, 14);
            Icons.Draw(P, Open(key) ? "chevron_down" : "chevron_right", cr, T.TextDim);
            if (clicked && cr.Inset(-3).Contains(Ui.In.Mouse)) { if (!_collapsed.Remove(key)) _collapsed.Add(key); clicked = false; }
        }
        x += 16;
        if (eye is { } ev)
        {
            var er = new Rect(x, r.CenterY - 8, 16, 16);
            Icons.Draw(P, ev ? "eye" : "eye_off", er, T.IconColor);
            if (clicked && er.Inset(-2).Contains(Ui.In.Mouse)) { onEye?.Invoke(); clicked = false; }
            x += 20;
        }
        Icons.Draw(P, icon, new Rect(x, r.CenterY - 8, 16, 16), T.IconColor);
        x += 20;
        if (swatch is { } sw) { P.FillCircle(new Vec2f(x + 4, r.CenterY), 4, sw); P.StrokeCircle(new Vec2f(x + 4, r.CenterY), 4, 1, T.PanelBorder); x += 12; }
        // A mark at the row's right end (a linked model's newer version or missing source), its reason as the tooltip.
        float badgeW = 0;
        if (badge != null)
        {
            var br = new Rect(r.Right - 18, r.CenterY - 7, 14, 14);
            Icons.Draw(P, badge, br, T.IconColor);
            if (badgeTip != null) Ui.SetTooltip(id, badgeTip, r);
            badgeW = 20;
        }
        var textRect = new Rect(x, r.Y, r.Right - x - (trailing != null ? 40 : 0) - badgeW, r.H);
        if (renameKey != null && _renaming == renameKey)
        {
            if (Ui.TextField(textRect.Inset(0, 1), "rename:" + renameKey, ref _renameText, autoFocus: true)) { onRename?.Invoke(_renameText); _renaming = null; }
            else if (!Ui.IsEditingText) _renaming = null;
        }
        else
        {
            P.TextIn(label, textRect, error ? T.Error : T.Text, HAlign.Left, bold ? FontSize.Normal : FontSize.Normal);
            if (trailing != null) P.TextIn(trailing, r.Inset(6, 0).TakeLeft(r.W - 12 - badgeW), T.TextDim, HAlign.Right, FontSize.Small);
        }
        // Double-click runs the row's own action (edit sketch, edit feature...) or, for rows without one, starts a rename.
        if (clicked)
        {
            if (Ui.In.DoubleClick && renameKey != null && onDouble == null) { _renaming = renameKey; _renameText = label; Ui.FocusText("rename:" + renameKey, label); }
            else if (Ui.In.DoubleClick && onDouble != null) onDouble();
            else onClick?.Invoke();
        }
        if (hov && Ui.In.Pressed[1] && context != null) { Ui.OpenMenu("brctx:" + key, Ui.In.Mouse, context()); }
        return expandable && Open(key);
    }
}
