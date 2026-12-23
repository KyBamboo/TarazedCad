using TarazedCad.Core.Features;
using TarazedCad.Core.Session;
using TarazedCad.UI.Screen;
using TarazedCad.UI.Toolkit;

namespace TarazedCad.UI.Editors;

/// <summary>
/// Floating command dialog for a feature being created or edited (Fusion's command panel). Inputs are
/// auto-generated from the feature's RNA; every change re-evaluates the timeline for a live preview.
/// </summary>
/// <remarks>
/// The feature operator (feature.extrude...) does not finish at once: it opens a <see cref="FeatureEditSession"/>,
/// whose feature is already in the timeline, and the UI shows this dialog for it. The dialog has no list of inputs
/// of its own: each frame it walks the feature's [Prop] properties through the property system and draws one row per
/// visible property with <see cref="PropDrawer"/>. Edits write straight into the feature and call Preview (a
/// recompute without an undo step); OK commits the session as one undo step, Cancel puts the design back.
/// </remarks>
public sealed class FeatureDialog
{
    private readonly Workbench _wb;
    private Vec2f _offset;
    private bool _dragging;
    private Vec2f _dragAnchor;
    public FeatureEditSession? Session { get; private set; }
    public Rect Rect { get; private set; }

    /// <summary>
    /// "See through" (the author's list of 22 Dec, item 6): while a hollow is being made or edited, every body is drawn
    /// see-through, so every wall inside shows. The view only, for the time being: not in the design, not undoable,
    /// off again when this dialog closes or another opens.
    /// </summary>
    public bool SeeThrough { get; set; }
    /// <summary>The opacity every body is drawn with while See through is on (a check box alone: the toolkit has no slider).</summary>
    public const float SeeThroughOpacity = 0.25f;
    /// <summary>Where the See through check box was last drawn (empty when it was not), for tests to click.</summary>
    public Rect SeeThroughBox { get; private set; }
    /// <summary>Whether the dialog offers See through: a hollow being made (a Cylinder, Box, Cone or Dome with Hollow on) or a Shell.</summary>
    public static bool OffersSeeThrough(Feature f) => f is HollowPrimitiveFeature { Hollow: true } or DomeFeatureBase { Hollow: true } or ShellFeature;
    /// <summary>Whether the view is to draw every body see-through just now.</summary>
    public bool SeeingThrough => SeeThrough && Session?.Feature is { } f && OffersSeeThrough(f);

    public FeatureDialog(Workbench wb) { _wb = wb; }

    public void Open(FeatureEditSession s)
    {
        Session = s;
        SeeThrough = false;
        // First empty selection input becomes active (else the first selection input).
        var props = s.Rna.Properties.Where(p => PropDrawer.IsSelectionProp(p) && p.IsVisible(s.Feature)).ToList();
        var empty = props.FirstOrDefault(p => IsEmpty(p.Get(s.Feature)));
        _wb.Props.ActiveSelectionProp = empty ?? props.FirstOrDefault();
        // Inputs already picked (e.g. a profile selected before pressing E): the first value box takes the keyboard,
        // so typing a distance and Enter finishes the command, as in Fusion.
        _wb.Props.FocusRequest = empty == null ? s.Rna.Properties.FirstOrDefault(p => p.IsExpr && p.IsVisible(s.Feature)) : null;
        _wb.SelectionInputChanged();
    }

    internal static bool IsEmpty(object? v) => v switch
    {
        System.Collections.IList l => l.Count == 0,
        PathRef p => p.IsEmpty,
        null => true,
        _ => false,
    };

    /// <summary>After a one-item input is picked: the next empty selection input becomes active (as in Fusion), else it stays.</summary>
    public Core.Rna.RnaProperty? NextEmptyInput(Core.Rna.RnaProperty after)
    {
        if (Session is not { } s) return null;
        var props = s.Rna.Properties.Where(p => PropDrawer.IsSelectionProp(p) && p.IsVisible(s.Feature)).ToList();
        var i = props.FindIndex(p => p.Name == after.Name);
        return props.Skip(i + 1).Concat(props.Take(Math.Max(0, i))).FirstOrDefault(p => IsEmpty(p.Get(s.Feature)));
    }

    public void Close()
    {
        Session = null;
        SeeThrough = false;
        _wb.SetRowPick(null);
        MoveRows.Closed();
        _wb.Props.ActiveSelectionProp = null;
        _wb.SelectionInputChanged();
    }

    /// <param name="keepClear">The view cube's corner: the dialog is never put over it.</param>
    public void Draw(Rect viewport, Rect keepClear = default)
    {
        var s = Session;
        if (s == null) return;
        if (!s.IsOpen) { Close(); return; }
        var ui = _wb.Ui; var p = ui.P; var t = ui.Theme;
        const float w = 330;
        var f = s.Feature;
        // Measure content height with a dry layout pass estimate.
        int rows = s.Rna.Properties.Count(pp => pp.IsVisible(f) && pp.Name != "Name" && !(f is MoveFeature mv0 && MoveRows.Owns(mv0, pp)));
        // (A Move's values, origin and Align rows are rows of their own after its inputs: see MoveRows.)
        if (f is MoveFeature moved && MoveRows.For(moved)) rows += MoveRows.Rows(moved);
        // (A Route Pipe's points are rows of their own in place of the one line of text: see RoutePipeRows.)
        if (f is RoutePipeFeature routed) rows += RoutePipeRows.Rows(routed) - 1;
        // (The inner walls of a hollow Cylinder or Dome likewise: see WallRows.)
        if (f is IInnerWalls walled && s.Rna.Find(nameof(IInnerWalls.InnerWalls))?.IsVisible(f) == true) rows += WallRows.Rows(walled) - 1;
        // (See through, while a hollow is being made: one row.)
        if (OffersSeeThrough(f)) rows += 1;
        var msg = s.Message ?? (f as IDialogNote)?.DialogNote;
        // A note that offers a change at a click (IDialogNoteAction) has its button under the text, inside the box.
        var noteAction = s.Message == null && msg != null ? (f as IDialogNoteAction)?.NoteAction : null;
        // Messages and notes wrap: the box grows with the text (at least the original 38 px).
        float msgH = msg == null ? 0 : Math.Max(38, p.TextWrapped(msg, new Rect(0, 0, w - 24 - 32, 10000), t.Text, FontSize.Small, draw: false) + 8);
        if (noteAction != null) msgH += 30;
        // Height = title bar and gap (40) + one row and spacing per visible input + message box + OK/Cancel strip (44).
        // The estimate assumes every input takes one standard row.
        float full = 40 + rows * (t.RowHeight + 4) + 12 + (msg != null ? msgH + 6 : 0) + 44;
        // A dialog taller than the view (many inputs, a short window) is cut to the view and its inputs scroll
        // between the title and the OK/Cancel strip, which both stay in sight.
        float h = Math.Min(full, Math.Max(160, viewport.H - 8));
        // Docked at the right of the viewport under the view cube, so it covers no more of the model than before and
        // never the cube; a dialog too tall to fit there whole goes beside the cube (to its left) where there is room,
        // else stays under it and its inputs scroll. Moved by the user's drag offset and kept inside the viewport;
        // dragged onto the cube, it is put beside or under it.
        float under = keepClear.IsEmpty ? viewport.Y + 16 : keepClear.Bottom + 8;
        bool beside = !keepClear.IsEmpty && viewport.Bottom - 4 - under < full && keepClear.X - 12 - w >= viewport.X + 4;
        var x = (beside ? keepClear.X - 12 - w : viewport.Right - w - 16) + _offset.X;
        var y = (beside ? viewport.Y + 16 : under) + _offset.Y;
        x = Math.Clamp(x, viewport.X + 4, Math.Max(viewport.X + 4, viewport.Right - w - 4));
        y = Math.Clamp(y, viewport.Y + 4, Math.Max(viewport.Y + 4, viewport.Bottom - h - 4));
        var placed = new Rect(x, y, w, h).KeptOff(keepClear, viewport);
        // It is cut to what is left of the view below where it stands (its inputs scroll).
        h = Math.Min(h, Math.Max(160, viewport.Bottom - 4 - placed.Y));
        bool scrolls = h < full - 0.5f;
        Rect = placed.WithHeight(h);
        // Layer 50: the viewport underneath does not see clicks on the dialog. Every return below restores the layer.
        ui.Block(Rect, 50);
        var prev = ui.Layer; ui.Layer = 50;

        p.Shadow(Rect, 8, 16, t.Shadow);
        p.FillRoundRect(Rect, 8, t.FloatingPanel);
        p.StrokeRoundRect(Rect, 8, 1, t.PanelBorder);
        // Title bar (draggable).
        var title = new Rect(Rect.X, Rect.Y, w, 34);
        p.FillRoundRect(title, 8, t.Accent, Corners.Top);
        Icons.Draw(p, f.Info.Icon, new Rect(title.X + 10, title.CenterY - 9, 18, 18), Col.White);
        float buttons = f is IFeatureCommands ? 56 : 30;
        p.TextIn(s.Title.ToUpperInvariant(), new Rect(title.X + 34, title.Y, w - 40 - buttons, title.H), Col.White, HAlign.Left, FontSize.Normal);
        var tid = ui.Id("dlg:title");
        var (thov, theld, _) = ui.Behavior(tid, title.CutRight(buttons));
        // Dragging the title bar: the offset follows the mouse relative to where the press grabbed it.
        if (theld && !_dragging && ui.In.Pressed[0]) { _dragging = true; _dragAnchor = ui.In.Mouse - _offset; }
        if (_dragging) { _offset = ui.In.Mouse - _dragAnchor; if (!ui.In.Down[0]) _dragging = false; }
        if (ui.IconButton(new Rect(title.Right - 30, title.Y + 5, 24, 24), "close", "Cancel (Esc)", tint: Col.White)) { Cancel(); ui.Layer = prev; return; }
        // A feature with commands of its own (a linked model's Update / Break Link / Open Source / Replace Source, a
        // KiCad board's Update from File): the same menu as its right-click, from a button in the title bar. A command
        // closes the dialog first (as Cancel: the command is its own undo step).
        if (f is IFeatureCommands fc && ui.IconButton(new Rect(title.Right - 56, title.Y + 5, 24, 24), "menu", "Commands", tint: Col.White))
        {
            var id = f.Id;
            ui.OpenMenu("dlg:commands", new Vec2f(title.Right - 56, title.Bottom), fc.Commands.Select(c => new MenuEntry(c.Label, () => { Cancel(); _wb.Call(c.Operator, new() { ["feature"] = id }); }, c.Icon)).ToList());
        }

        // The inputs: everything between the title bar and the OK/Cancel strip.
        var body = new Rect(Rect.X, title.Bottom, w, Math.Max(0, h - 34 - 44));
        const string scrollId = "dlg:inputs";
        float off = scrolls ? ui.BeginScroll(body, scrollId) : 0;
        // (Every way out of the inputs below ends the scrolling region first: it holds a clip.)
        void EndBody(float contentHeight) { if (scrolls) ui.EndScroll(body, scrollId, contentHeight); }
        var l = new Layout(ui, new Rect(Rect.X + 12, 0, w - 24 - (scrolls ? 8 : 0), 0), title.Bottom + 8 - off);
        bool changed = false;
        var endKeyBefore = ui.TextEndKey; // another panel's field (the console) may have ended editing this frame
        _wb.Props.LiveDelay = Math.Max(0, _wb.Prefs.LivePreviewDelay); // typed values preview after a pause
        // One row per visible input, in declaration order. Visibility depends on other inputs (the ShowIf of [Prop]),
        // so the set of rows is worked out again every frame.
        WallRows.Drawn.Clear(); // (what a test may click is what this frame draws)
        MoveRows.Drawn.Clear();
        foreach (var prop in s.Rna.Properties)
        {
            if (!prop.IsVisible(f) || prop.Name == "Name") continue;
            if (f is RoutePipeFeature route && prop.Name == nameof(RoutePipeFeature.Points)) { changed |= RoutePipeRows.Draw(ui, l, route, "dlg:" + f.Id + ":route"); continue; }
            if (f is IInnerWalls inner && prop.Name == nameof(IInnerWalls.InnerWalls)) { changed |= WallRows.Draw(ui, l, inner, "dlg:" + f.Id + ":walls", _wb.Props.LiveDelay); continue; }
            if (f is MoveFeature mv && MoveRows.Owns(mv, prop)) continue;
            changed |= _wb.Props.Draw(l, f, prop, "dlg:" + f.Id);
        }
        if (f is MoveFeature move && MoveRows.For(move)) changed |= MoveRows.Draw(_wb, l, s, move, "dlg:" + f.Id);
        // See through: a check box of the dialog's own, not an input of the feature (nothing is previewed again).
        SeeThroughBox = Rect.Empty;
        if (OffersSeeThrough(f))
        {
            var r = l.Row();
            var lw = r.W * 0.42f;
            SeeThroughBox = new Rect(r.X + lw, r.Y, r.W - lw, r.H);
            bool on = SeeThrough;
            if (ui.Checkbox(SeeThroughBox, "See through", ref on, "For the time being: every body is drawn see-through, so every wall inside shows. The view only: not kept in the design, and off again when this dialog closes."))
            {
                SeeThrough = on;
                _wb.RequestRedraw();
            }
        }
        _wb.Props.LiveDelay = 0;
        if (changed)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            s.Preview();
            if (f is RoutePipeFeature) RoutePipeRows.WholeMs = clock.Elapsed.TotalMilliseconds;
        }
        // (Values of a Route Pipe waiting for the hand to let go: frames keep coming so the wait is seen to end.)
        else if (f is RoutePipeFeature && RoutePipeRows.Behind) _wb.RequestRedraw();
        // Fusion: Enter in a value box finishes the command and Escape cancels it; the box has taken its value above.
        // A value that does not evaluate (or a feature that fails) keeps the dialog open so the error stays visible.
        if (endKeyBefore == null && ui.TextEndKey is { } endKey)
        {
            if (endKey == "Escape") { EndBody(0); Cancel(); ui.Layer = prev; return; }
            if (endKey is "Enter" or "KeypadEnter" && s.Health != FeatureHealth.Error) { EndBody(0); Commit(); ui.Layer = prev; return; }
        }
        if (msg != null)
        {
            var mr = new Rect(Rect.X + 12, l.Y + 2, w - 24, msgH);
            var col = s.Health == FeatureHealth.Error ? t.Error : s.Health == FeatureHealth.Warning ? t.Warning : t.TextDim;
            // While the preview is worked out apart from the window the box says so, in the accent colour: the view
            // still shows the preview of an earlier change.
            if (s.Working != null) col = t.Accent;
            p.FillRoundRect(mr, 4, col.WithAlpha(28));
            Icons.Draw(p, s.Working != null ? "clock" : s.Health == FeatureHealth.Error ? "error" : s.Health == FeatureHealth.Warning ? "warning" : "info", new Rect(mr.X + 6, mr.CenterY - 8, 16, 16), col);
            p.TextWrapped(msg, new Rect(mr.X + 28, mr.Y + 3, mr.W - 32, mr.H - (noteAction != null ? 30 : 0)), t.Text, FontSize.Small);
            // The note's button: sets the input as its list would, and the preview follows at once.
            if (noteAction is { } na && ui.Button(new Rect(mr.X + 28, mr.Bottom - 28, Math.Min(mr.W - 36, 7 * na.Label.Length + 24), 24), na.Label, tooltip: "Sets " + (s.Rna.Find(na.Property)?.Label ?? na.Property) + " to " + na.Value + ". OK keeps it (one undo step); Cancel leaves it as it was."))
            {
                s.Rna.Find(na.Property)?.Set(f, na.Value);
                s.Preview();
                _wb.RequestRedraw();
            }
            l.Y += msgH + 6;
        }
        EndBody(l.Y + off - body.Y + 6);
        var br = new Rect(Rect.X + 12, Rect.Bottom - 38, w - 24, 28);
        var (okR, cancelR) = (new Rect(br.Right - 170, br.Y, 80, br.H), new Rect(br.Right - 84, br.Y, 84, br.H));
        if (ui.Button(okR, "OK", style: ButtonStyle.Primary, tooltip: "Commit (Enter)")) { Commit(); ui.Layer = prev; return; }
        if (ui.Button(cancelR, "Cancel", tooltip: "Discard (Esc)")) { Cancel(); ui.Layer = prev; return; }
        // A feature of a set that is switched off (Settings > Features) can still be edited; one quiet line says so.
        if (OffNote(f) is { } offNote)
            p.TextIn(p.Fit(offNote, okR.X - br.X - 8, FontSize.Small), new Rect(br.X, br.Y, okR.X - br.X - 8, br.H), t.TextDim, HAlign.Left, FontSize.Small);
        // Enter / Escape with no field focused finish or cancel the command too.
        if (!ui.IsEditingText && !ui.HasPopups)
        {
            if (ui.In.TakeKey("Enter") || ui.In.TakeKey("KeypadEnter")) Commit();
            else if (ui.In.TakeKey("Escape")) Cancel();
        }
        ui.Layer = prev;
    }

    /// <summary>The quiet line at the dialog's foot for a feature of a set that is switched off (it can be edited all the same); null otherwise.</summary>
    internal static string? OffNote(Core.Features.Feature f) =>
        Core.Registry.FeatureSets.OwnerOfFeatureType(f.Info.IdName) is { } set && !Core.Registry.FeatureSets.IsOn(set.Id) ? $"{set.Name} is off (Settings > Features)" : null;

    public void Commit()
    {
        Session?.Commit();
        // OK pressed while the preview is still being worked out: the dialog stays, saying so, and closes once it is
        // done (Draw closes it when the session is no longer open).
        if (Session is { IsOpen: true, CommitWaiting: true }) { _wb.RequestRedraw(); return; }
        Close(); _wb.RequestRedraw();
    }
    public void Cancel() { Session?.Cancel(); Close(); _wb.RequestRedraw(); }
}
