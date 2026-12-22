using System.Runtime.CompilerServices;
using TarazedCad.Core.Session;
using TarazedCad.UI.Toolkit;

namespace TarazedCad.UI.Screen;

// Several designs in one window, as tabs.
//
// There is ONE Workbench (this window, its docks, its 3D view) and it shows whichever design is in front: Session is
// swapped when another tab is chosen. The designs themselves, and the rules for opening and closing them, are the
// core's DocumentSet; this file is the window's side of it: listening to every open design, keeping each tab's view
// while another is in front, and the row of tabs under the app bar.
//
// A host with one design (the browser page) never calls UseDocuments: Documents stays null, no row is drawn and
// everything is as it was.
public sealed partial class Workbench
{
    /// <summary>The window's open designs, or null where there is one design and no tabs (the browser page).</summary>
    public DocumentSet? Documents { get; private set; }

    /// <summary>
    /// A design joined the window (the first one included). Editors that listen to a session hook each one here and
    /// act only while it is the one in front.
    /// </summary>
    public event Action<CadSession>? Adopted;

    // Sessions already listened to, so none is hooked twice. Weak: a closed design is not kept alive by this table.
    private readonly ConditionalWeakTable<CadSession, object> _adopted = new();

    /// <summary>What the window keeps of a tab while another is in front.</summary>
    private sealed class TabBundle
    {
        public Workspace Workspace = Workspace.Design;
        public string? AddonKey;
        public float TimelineScroll;
        public readonly Dictionary<Editor, object?> Editors = new();
    }

    /// <summary>Turns the tabs on: the host hands over the set of open designs (the one in front is this window's session).</summary>
    public void UseDocuments(DocumentSet set)
    {
        Documents = set;
        foreach (var d in set.Items) Adopt(d.Session);
        set.Added += d => { Adopt(d.Session); RequestRedraw(); };
        set.Removed += _ => RequestRedraw();
        set.ActiveChanged += SwitchTo;
        // A linked model's mark changed (a source was saved in another tab, the library changed): draw it.
        set.LinksChanged += RequestRedraw;
        UseLibraryOf(set); // Workbench.Library.cs
    }

    /// <summary>Listens to a design: its messages always reach the status line; its changes matter while it is in front.</summary>
    private void Adopt(CadSession session)
    {
        if (_adopted.TryGetValue(session, out _)) return;
        _adopted.Add(session, session);
        session.Ui = this;
        session.Reported += (lvl, msg) => { _status = (lvl, msg, Ui.In.Time); };
        session.Selection.Changed += () => { if (ReferenceEquals(session, Session)) OnSelectionChanged(); };
        session.DocumentReplaced += () => { if (ReferenceEquals(session, Session)) { Dialog.Close(); View3D?.OnDocumentReplaced(); } };
        Adopted?.Invoke(session);
    }

    /// <summary>
    /// Another tab came to the front. What was going on in the tab that is left is ended the simple way: an open
    /// feature dialog is cancelled, a command waiting for a click is cancelled, the sketch tool goes back to Select.
    /// (Sketch mode itself belongs to the design and is there on return.) Then the window shows the other design with
    /// the view, workspace and scroll positions it had.
    /// </summary>
    private void SwitchTo(OpenDocument was, OpenDocument now)
    {
        if (Dialog.Session != null) Dialog.Cancel();
        if (was.Session.ActiveModal != null) was.Session.CancelModal();
        PickFilter = null;
        _renameFeature = null;
        if (RenderView.IsRendering) RenderView.Stop();
        // (A tab that was closed has nothing to keep.)
        if (Documents!.Items.Contains(was))
        {
            var keep = new TabBundle { Workspace = _workspace, AddonKey = _addonKey, TimelineScroll = Timeline.ScrollX };
            foreach (var e in AllEditors()) keep.Editors[e] = e.SaveTabState();
            was.ViewState = keep;
        }
        Session = now.Session;
        UseBackground(now.Session);
        var back = now.ViewState as TabBundle;
        _workspace = back?.Workspace ?? Workspace.Design;
        _addonKey = back?.AddonKey;
        // A workspace of a feature set that was switched off meanwhile is not come back to.
        if (_addonKey != null && Addon == null) _addonKey = null;
        Timeline.ScrollX = back?.TimelineScroll ?? 0;
        foreach (var e in AllEditors()) e.RestoreTabState(back != null && back.Editors.TryGetValue(e, out var st) ? st : null);
        RenderView.MarkDirty();
        Dialog.Close();
        // The tab in front looks again at where its linked models' sources stand.
        LinkStatus.Refresh(now.Session);
        _scrollToTab = now;
        _redraw = true;
    }

    private IEnumerable<Editor> AllEditors() => _editors.Values.Concat(_panelEditors.Values).Distinct();

    // ---------------- the answers that need the window ----------------

    // A tab (or the whole window) whose "Save" answer is waiting for a file name asked in the window's own file
    // browser, which answers some frames later: the close goes ahead once the design is saved.
    private OpenDocument? _closeWhenSaved;
    private bool _quitWhenSaved;

    /// <summary>Saves a tab's design as the Save button does (it comes to the front first). True when it is saved now.</summary>
    private bool SaveTab(OpenDocument doc)
    {
        Documents!.Activate(doc);
        Call("wm.save", null, invoke: true);
        return !doc.Unsaved;
    }

    /// <summary>The answer chosen in a tab that asked "save?".</summary>
    internal void AnswerClose(OpenDocument doc, CloseAnswer answer)
    {
        if (Documents is not { } set) return;
        bool closed = set.Answer(doc, answer, SaveTab);
        // No file name yet and the window's own file browser is asking for one: close when it has been given.
        if (!closed && answer == CloseAnswer.Save && doc.Unsaved && _fileBrowser?.IsOpen == true) _closeWhenSaved = doc;
        RequestRedraw();
    }

    /// <summary>The answer chosen in the bar shown when the window was asked to close with unsaved designs.</summary>
    internal void AnswerQuit(CloseAnswer answer)
    {
        if (Documents is not { } set) return;
        if (set.AnswerQuit(answer, SaveTab)) Platform.RequestClose();
        else if (answer == CloseAnswer.Save && _fileBrowser?.IsOpen == true) _quitWhenSaved = true;
        else if (answer != CloseAnswer.Save) RestartRequested = false;
        RequestRedraw();
    }

    /// <summary>Start of a frame: closed designs are let go, and a close that waited for a file name is finished.</summary>
    private void TabsBeginFrame()
    {
        if (Documents is not { } set) return;
        set.DisposeClosed();
        bool browsing = _fileBrowser?.IsOpen == true;
        if (_closeWhenSaved is { } doc && !browsing)
        {
            _closeWhenSaved = null;
            if (!doc.Unsaved) set.Close(doc);
        }
        if (_quitWhenSaved && !browsing)
        {
            _quitWhenSaved = false;
            // The design that was being saved is done (or was given up); go on with the rest, or stay.
            if (set.Active.Unsaved) { /* the file name was not given: stay */ }
            else if (set.RequestQuit()) Platform.RequestClose();
            else AnswerQuit(CloseAnswer.Save);
        }
    }

    // ---------------- the row of tabs ----------------

    /// <summary>Height of the row of tabs (0 where there are no tabs).</summary>
    internal float TabStripHeight => Documents == null ? 0 : 30;
    /// <summary>Height of the bar that lists unsaved designs when the window was asked to close (0 otherwise).</summary>
    internal float QuitBarHeight => Documents is { QuitAsking: true } ? 34 : 0;

    private float _tabScroll;
    // A tab being dragged along the row: which one, and where the press was (a drag starts 6 px from it).
    private OpenDocument? _dragTab;
    private float _dragTabFrom;
    private bool _dragTabMoved;
    private OpenDocument? _scrollToTab;

    /// <summary>Where each tab was drawn in the last frame, in order (for tests and for dropping a dragged tab).</summary>
    internal List<(OpenDocument Doc, Rect Tab, Rect Close)> TabRects { get; } = new();
    /// <summary>Where the choices of a tab that asks "save?" were drawn: Save, Discard, Keep (for tests).</summary>
    internal List<(CloseAnswer Answer, Rect Rect)> TabAnswerRects { get; } = new();
    internal Rect TabNewRect { get; private set; }

    private const float TabMin = 70, TabMax = 210, AskExtra = 196, OutsideMarkW = 14;
    /// <summary>Where the "outside the library" marks were drawn in the last frame (for tests).</summary>
    internal List<(OpenDocument Doc, Rect Mark)> OutsideMarkRects { get; } = new();

    private void DrawTabStrip(Rect r)
    {
        var set = Documents!;
        var t = Ui.Theme; var p = Ui.P;
        p.FillRect(r, t.PanelHeader);
        p.FillRect(r.TakeBottom(1), t.PanelBorder);
        TabRects.Clear(); TabAnswerRects.Clear(); OutsideMarkRects.Clear();

        // Widths: each tab as wide as its name needs, within limits; when the row is too short they all shrink
        // together down to the smallest width, and past that the row scrolls (wheel over it, or the tab in front is
        // brought into sight).
        const float plusW = 30;
        float room = r.W - 8 - plusW;
        var items = set.Items;
        var widths = new float[items.Count];
        float total = 0;
        for (int i = 0; i < items.Count; i++)
        {
            widths[i] = Math.Clamp(p.MeasureText(items[i].Title).X + 46 + (items[i].OutsideLibrary ? OutsideMarkW : 0), TabMin + 20, TabMax);
            total += widths[i] + 2;
        }
        float askExtra = set.Asking != null ? AskExtra : 0;
        if (total + askExtra > room)
        {
            float each = Math.Max(TabMin, (room - askExtra - 2 * items.Count) / items.Count);
            total = 0;
            for (int i = 0; i < items.Count; i++) { widths[i] = Math.Min(widths[i], each); total += widths[i] + 2; }
        }
        total += askExtra;
        float maxScroll = Math.Max(0, total - room);
        if (Ui.IsMouseOver(r) && Ui.In.WheelY != 0) { _tabScroll -= Ui.In.WheelY * 60; Ui.In.WheelY = 0; }
        // The tab in front (after a switch) is brought into sight.
        if (_scrollToTab != null)
        {
            float x0 = 0;
            for (int i = 0; i < items.Count; i++)
            {
                float w = widths[i] + (ReferenceEquals(items[i], set.Asking) ? askExtra : 0);
                if (ReferenceEquals(items[i], _scrollToTab))
                {
                    if (x0 < _tabScroll) _tabScroll = x0;
                    else if (x0 + w > _tabScroll + room) _tabScroll = x0 + w - room;
                }
                x0 += w + 2;
            }
            _scrollToTab = null;
        }
        _tabScroll = Math.Clamp(_tabScroll, 0, maxScroll);

        var clip = new Rect(r.X + 4, r.Y, room, r.H);
        p.PushClip(clip);
        float x = clip.X - _tabScroll;
        OpenDocument? dropOn = null;
        for (int i = 0; i < items.Count; i++)
        {
            var doc = items[i];
            bool asking = ReferenceEquals(doc, set.Asking);
            var tab = new Rect(x, r.Y + 3, widths[i] + (asking ? askExtra : 0), r.H - 3);
            x += tab.W + 2;
            DrawTab(set, doc, i, tab, clip, asking);
            if (_dragTab != null && !ReferenceEquals(doc, _dragTab) && Ui.In.Mouse.X >= tab.X && Ui.In.Mouse.X < tab.Right) dropOn = doc;
        }
        p.PopClip();

        // A dragged tab takes the place of the tab the mouse is over.
        if (_dragTab != null)
        {
            if (!Ui.In.Down[0]) { _dragTab = null; _dragTabMoved = false; }
            else
            {
                if (Math.Abs(Ui.In.Mouse.X - _dragTabFrom) > 6) _dragTabMoved = true;
                if (_dragTabMoved && dropOn != null)
                {
                    // It moves once the mouse is past the middle of the tab it is over, in the direction of travel:
                    // tabs of different widths then do not swap back and forth under a still mouse.
                    int from = IndexOf(set, _dragTab), to = IndexOf(set, dropOn);
                    float middle = TabRects.First(tr => ReferenceEquals(tr.Doc, dropOn)).Tab.CenterX;
                    bool past = to > from ? Ui.In.Mouse.X > middle : Ui.In.Mouse.X < middle;
                    if (from >= 0 && to >= 0 && past) { set.Move(from, to); RequestRedraw(); }
                }
            }
        }

        // "+": a new design in a new tab.
        float px = Math.Min(clip.X + total - _tabScroll + 2, r.Right - plusW - 2);
        TabNewRect = new Rect(px, r.Y + 4, plusW - 4, r.H - 7);
        if (Ui.IconButton(TabNewRect, "plus", "New design in a new tab (Ctrl+N)", id: "tab:new")) Post(() => Call("wm.new"));

        // A tab that asks "save?" stops asking when the user turns to something else: Esc, or a click anywhere but
        // on its three choices. Nothing is closed and nothing is lost.
        if (set.Asking is { } ask)
        {
            bool onChoice = TabAnswerRects.Any(a => a.Rect.Contains(Ui.In.Mouse));
            if (Ui.In.TakeKey("Escape") || (Ui.In.Pressed[0] && !onChoice)) Post(() => AnswerClose(ask, CloseAnswer.Keep));
        }
    }

    private static int IndexOf(DocumentSet set, OpenDocument doc)
    {
        for (int i = 0; i < set.Items.Count; i++) if (ReferenceEquals(set.Items[i], doc)) return i;
        return -1;
    }

    private void DrawTab(DocumentSet set, OpenDocument doc, int index, Rect tab, Rect clip, bool asking)
    {
        var t = Ui.Theme; var p = Ui.P;
        bool front = ReferenceEquals(doc, set.Active);
        bool visible = tab.Right > clip.X && tab.X < clip.Right;
        uint id = Ui.Id("tab:doc", doc.Serial);
        var close = new Rect(tab.Right - 22, tab.CenterY - 8, 16, 16);
        TabRects.Add((doc, tab, close));
        // The close cross is a widget of its own, asked first so a click on it is not also a click on the tab.
        bool overTab = visible && Ui.IsMouseOver(tab) && clip.Contains(Ui.In.Mouse);
        bool closeClicked = false, closeHover = false;
        if (!asking && visible)
        {
            var (ch, _, cc) = Ui.Behavior(Ui.Id("tab:close", doc.Serial), close);
            closeHover = ch; closeClicked = cc;
            Ui.SetTooltip(Ui.Id("tab:close", doc.Serial), "Close (Ctrl+W)", close);
        }
        bool hovered = false, clicked = false, middle = false;
        if (!asking && visible && !closeHover)
        {
            (hovered, _, clicked) = Ui.Behavior(id, tab);
            // The middle button closes, as in every browser.
            if (overTab && Ui.In.Pressed[2]) { middle = true; Ui.In.MouseConsumed = true; }
            // Pressing a tab brings it to the front at once and may start a drag along the row.
            if (hovered && Ui.In.Pressed[0])
            {
                _dragTab = doc; _dragTabFrom = Ui.In.Mouse.X; _dragTabMoved = false;
                if (!front) Post(() => set.Activate(doc));
            }
            string tip = doc.OutsideLibrary ? $"Outside the library: {doc.Session.FilePath}" :
                doc.Session.FilePath ?? (doc.Recovered ? "Recovered from an autosave after a crash. Save it to keep it." : "Not saved yet");
            if (doc.Unsaved && doc.Session.FilePath != null) tip += "\nUnsaved changes";
            Ui.SetTooltip(id, tip, tab);
        }
        _ = clicked;

        // Look: the tab in front is the colour of the toolbar below it and joined to it, with the accent on top; the
        // others sit back in the row.
        var fill = front ? t.Toolbar : hovered || closeHover ? t.ButtonHover : t.PanelHeader;
        p.FillRoundRect(tab, 5, fill, Corners.Top);
        if (front)
        {
            p.FillRect(new Rect(tab.X + 5, tab.Y, tab.W - 10, 2), asking ? t.Warning : t.Accent);
            p.FillRect(new Rect(tab.X, tab.Bottom - 1, tab.W, 1), t.Toolbar);
        }
        else p.FillRect(new Rect(tab.Right, tab.Y + 6, 1, tab.H - 12), t.Separator);

        float nameW = asking ? tab.W - AskExtra - 14 : tab.W - 34;
        float nameX = tab.X + 10;
        // A design whose file is outside the library: a small arrow-out mark before its name (the tooltip says where).
        if (doc.OutsideLibrary)
        {
            OutsideMarkRects.Add((doc, new Rect(nameX - 2, tab.CenterY - 6, 12, 12)));
            Icons.Draw(p, "export", new Rect(nameX - 2, tab.CenterY - 6, 12, 12), t.TextDim);
            nameX += OutsideMarkW; nameW -= OutsideMarkW;
        }
        var name = new Rect(nameX, tab.Y, Math.Max(10, nameW), tab.H);
        p.PushClip(name.Intersect(clip));
        p.TextIn(doc.Title, name, front ? t.Text : t.TextDim);
        p.PopClip();

        if (asking)
        {
            // The three choices, in the tab itself: nothing pops up, and a stray click only keeps the tab open.
            float bx = tab.Right - AskExtra - 2;
            foreach (var (answer, label, w, style) in new[]
                     {
                         (CloseAnswer.Save, "Save", 54f, ButtonStyle.Primary), (CloseAnswer.Discard, "Discard", 68f, ButtonStyle.Danger),
                         (CloseAnswer.Keep, "Keep", 54f, ButtonStyle.Normal),
                     })
            {
                var br = new Rect(bx, tab.CenterY - 10, w, 21);
                TabAnswerRects.Add((answer, br));
                string tip = answer switch
                {
                    CloseAnswer.Save => "Save the design, then close the tab",
                    CloseAnswer.Discard => "Close the tab without saving: the unsaved changes are lost",
                    _ => "Keep the tab open (Esc)",
                };
                if (Ui.Button(br, label, style: style, tooltip: tip, idOverride: "tab:answer:" + answer))
                {
                    var a = answer;
                    Post(() => AnswerClose(doc, a));
                }
                bx += w + 6;
            }
            return;
        }

        // Right end of the tab: a dot while there are unsaved changes; the close cross in its place when the mouse is
        // on the tab (and always on the tab in front when it has nothing unsaved to show).
        bool showCross = hovered || closeHover || (front && !doc.Unsaved);
        if (showCross)
        {
            if (closeHover) p.FillRoundRect(close, 3, t.ButtonPressed);
            Icons.Draw(p, "close", close.Inset(3), closeHover ? t.Text : t.TextDim);
        }
        else if (doc.Unsaved) p.FillCircle(new Vec2f(close.CenterX, close.CenterY), 3.5f, doc.Recovered ? t.Warning : t.Accent);

        if (closeClicked || middle)
        {
            int n = index + 1;
            Post(() => Call("wm.tab_close", new Dictionary<string, object?> { ["index"] = n }));
        }
    }

    /// <summary>
    /// The bar shown when the window was asked to close while designs have unsaved changes: it names them and offers
    /// to save them all, to leave without saving, or to go on working. Nothing pops up over the work.
    /// </summary>
    private void DrawQuitBar(Rect r)
    {
        var set = Documents!;
        var t = Ui.Theme; var p = Ui.P;
        p.FillRect(r, Col.Lerp(t.Panel, t.Warning, 0.22f));
        p.FillRect(r.TakeBottom(1), t.PanelBorder);
        Icons.Draw(p, "warning", new Rect(r.X + 10, r.CenterY - 8, 16, 16), t.Warning);
        var unsaved = set.UnsavedItems.ToList();
        string names = string.Join(", ", unsaved.Take(4).Select(d => d.Title)) + (unsaved.Count > 4 ? $" and {unsaved.Count - 4} more" : "");
        string text = unsaved.Count == 1 ? $"{names} has unsaved changes." : $"{unsaved.Count} designs have unsaved changes: {names}.";
        float bx = r.Right - 10;
        QuitAnswerRects.Clear();
        foreach (var (answer, label, style) in new[]
                 {
                     (CloseAnswer.Keep, "Keep working", ButtonStyle.Normal), (CloseAnswer.Discard, "Quit without saving", ButtonStyle.Danger),
                     (CloseAnswer.Save, unsaved.Count == 1 ? "Save and quit" : "Save all and quit", ButtonStyle.Primary),
                 })
        {
            float w = p.MeasureText(label).X + 26;
            bx -= w;
            var br = new Rect(bx, r.CenterY - 12, w, 24);
            QuitAnswerRects.Add((answer, br));
            if (Ui.Button(br, label, style: style, idOverride: "quit:" + answer))
            {
                var a = answer;
                Post(() => AnswerQuit(a));
            }
            bx -= 8;
        }
        var tr = new Rect(r.X + 34, r.Y, Math.Max(10, bx - r.X - 40), r.H);
        p.PushClip(tr);
        p.TextIn(text, tr, t.Text);
        p.PopClip();
        if (Ui.In.TakeKey("Escape")) Post(() => AnswerQuit(CloseAnswer.Keep));
    }

    /// <summary>Where the choices of the close bar were drawn (for tests).</summary>
    internal List<(CloseAnswer Answer, Rect Rect)> QuitAnswerRects { get; } = new();
}
