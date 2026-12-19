using TarazedCad.Core.Session;
using TarazedCad.UI.Screen;
using TarazedCad.UI.Toolkit;

namespace TarazedCad.UI.Editors;

/// <summary>
/// Complete modification history: every recorded state of the design (all sessions, including undone
/// branches) with versions, plus the in-session undo stack. Any state can be restored non-destructively.
/// </summary>
public sealed class HistoryEditor : Editor
{
    private int _tab; // 0 = all states, 1 = undo stack, 2 = versions
    private long _selected;

    public HistoryEditor(Workbench wb) : base(wb) { }
    public override SpaceType Type => SpaceType.History;
    public override string Title => "History";
    public override string Icon => "history";

    public override void DrawHeader(Rect r)
    {
        _tab = Ui.Segmented(new Rect(r.X, r.Y + 2, Math.Min(270, r.W), r.H - 4), "hist:tabs", _tab, new[] { "All States", "Undo Stack", "Versions" });
    }

    public override void Draw(Rect r)
    {
        P.FillRect(r, T.Panel);
        var s = Wb.Session;
        var listRect = r.CutBottom(36);
        var off = Ui.BeginScroll(listRect, "history" + _tab);
        float y = listRect.Y + 4 - off;
        const float rowH = 24;
        // Both lists are newest first. Rows scrolled out of view are skipped but still counted for the scroll height.
        if (_tab == 1)
        {
            // Undo stack of this session: steps after Current are undone (greyed); a new edit drops them from the stack
            // (the full history keeps them). Clicking a step jumps the undo position there.
            var steps = s.Undo.Steps;
            for (int i = steps.Count - 1; i >= 0; i--)
            {
                var st = steps[i];
                var rr = new Rect(r.X + 4, y, r.W - 14, rowH);
                y += rowH;
                if (rr.Bottom < listRect.Y || rr.Y > listRect.Bottom) continue;
                var id = Ui.Id("undo:" + i);
                var (hov, _, clicked) = Ui.Behavior(id, rr);
                bool current = i == s.Undo.Current;
                bool undone = i > s.Undo.Current;
                if (current) P.FillRoundRect(rr, 3, T.RowSelected); else if (hov) P.FillRoundRect(rr, 3, T.RowHover);
                Icons.Draw(P, current ? "chevron_right" : "dot", new Rect(rr.X + 2, rr.CenterY - 7, 14, 14), current ? T.Accent : T.TextDim);
                P.TextIn(st.Label, new Rect(rr.X + 20, rr.Y, rr.W - 90, rr.H), undone ? T.TextDisabled : T.Text);
                P.TextIn(st.Time.ToString("HH:mm:ss"), rr.Inset(6, 0), T.TextDim, HAlign.Right, FontSize.Small);
                if (clicked) Wb.Call("ed.undo_history", new() { ["index"] = i });
            }
        }
        else
        {
            // The persistent history is a tree of states. The lineage is the chain from the current state (head) back
            // to the first; states not on it belong to branches that were undone and then edited over.
            var entries = s.History.Entries.Reverse().Where(e => _tab == 0 || e.Version != null).ToList();
            var lineage = s.History.Lineage(s.History.HeadId).Select(e => e.Id).ToHashSet();
            foreach (var e in entries)
            {
                var rr = new Rect(r.X + 4, y, r.W - 14, rowH);
                y += rowH;
                if (rr.Bottom < listRect.Y || rr.Y > listRect.Bottom) continue;
                var id = Ui.Id("hist:" + e.Id);
                var (hov, _, clicked) = Ui.Behavior(id, rr);
                bool head = e.Id == s.History.HeadId;
                bool onBranch = lineage.Contains(e.Id);
                if (_selected == e.Id) P.FillRoundRect(rr, 3, T.RowSelected); else if (hov) P.FillRoundRect(rr, 3, T.RowHover);
                // Branch gutter: solid dot on the current lineage, hollow for abandoned branches.
                var c = new Vec2f(rr.X + 9, rr.CenterY);
                if (onBranch) P.FillCircle(c, head ? 5 : 3.5f, head ? T.Accent : T.FeatureOk);
                else P.StrokeCircle(c, 3.5f, 1.2f, T.TextDim);
                float x = rr.X + 20;
                P.TextIn($"#{e.Id}", new Rect(x, rr.Y, 40, rr.H), T.TextDim, HAlign.Left, FontSize.Small);
                x += 42;
                if (e.Version != null)
                {
                    var vr = new Rect(x, rr.CenterY - 9, P.MeasureText(e.Version, FontSize.Small).X + 12, 18);
                    P.FillRoundRect(vr, 9, T.Accent);
                    P.TextIn(e.Version, vr, Col.White, HAlign.Center, FontSize.Small);
                    x = vr.Right + 6;
                }
                var label = e.Label + (e.Comment != null ? $" — {e.Comment}" : "");
                P.TextIn(label, new Rect(x, rr.Y, rr.Right - x - 120, rr.H), onBranch ? T.Text : T.TextDim);
                P.TextIn($"{e.Time:MMM d HH:mm:ss}", rr.Inset(6, 0), T.TextDim, HAlign.Right, FontSize.Small);
                Ui.SetTooltip(id, $"{e.Kind} by {e.User} · {e.FeatureCount} features{(onBranch ? "" : "\nOn an undone branch — still restorable")}", rr);
                if (clicked)
                {
                    _selected = e.Id;
                    if (Ui.In.DoubleClick) Wb.Call("history.restore", new() { ["id"] = e.Id });
                }
            }
        }
        var contentH = y + off - listRect.Y + 4;
        Ui.EndScroll(listRect, "history" + _tab, contentH);

        var bar = r.TakeBottom(36).Inset(6, 5);
        if (_tab != 1)
        {
            var can = _selected != 0 && _selected != s.History.HeadId && s.History.Find(_selected) != null;
            if (Ui.Button(bar.TakeLeft(150), "Restore Selected", "history", ButtonStyle.Primary, can, "Bring the design back to this state (recorded as a new state; nothing is lost)."))
                Wb.Call("history.restore", new() { ["id"] = _selected });
            if (Ui.Button(new Rect(bar.X + 158, bar.Y, 130, bar.H), "Mark Version", "version", tooltip: "Name the current state as a version"))
                Wb.Call("history.mark_version");
            P.TextIn($"{s.History.Entries.Count} states · {s.History.VersionCount} versions", bar.CutLeft(296), T.TextDim, HAlign.Right, FontSize.Small);
        }
        else
        {
            if (Ui.Button(bar.TakeLeft(90), "Undo", "undo", enabled: s.CanUndo)) Wb.Call("ed.undo");
            if (Ui.Button(new Rect(bar.X + 96, bar.Y, 90, bar.H), "Redo", "redo", enabled: s.CanRedo)) Wb.Call("ed.redo");
        }
    }
}

/// <summary>Command console (operator calls, parameters, expressions) with history and completion.</summary>
public sealed class ConsoleEditor : Editor
{
    private readonly List<(string Text, bool IsInput, bool IsError)> _lines = new();
    private readonly List<string> _history = new();
    private int _historyPos = -1;
    private string _input = "";
    // One interpreter for each design the window has open (a line typed here goes to the one in front); it goes away
    // with its design.
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<Core.Session.CadSession, Core.Scripting.ConsoleInterpreter> _interps = new();
    private Core.Scripting.ConsoleInterpreter Interp => _interps.GetValue(Wb.Session, s => new Core.Scripting.ConsoleInterpreter(s));
    private bool _scrollToEnd = true;

    public ConsoleEditor(Workbench wb) : base(wb)
    {
        _lines.Add(("TarazedCad console — type 'help' for commands, ops.<id>(...) to run operators, '= expr' to evaluate.", false, false));
    }

    public override SpaceType Type => SpaceType.Console;
    public override string Title => "Console";
    public override string Icon => "console";

    public void Run(string line)
    {
        _lines.Add((">>> " + line, true, false));
        var output = Interp.Execute(line);
        foreach (var l in output.Split('\n', StringSplitOptions.None))
            if (l.Length > 0) _lines.Add((l, false, l.StartsWith("Error", StringComparison.Ordinal)));
        if (line.Trim().Length > 0 && (_history.Count == 0 || _history[^1] != line)) _history.Add(line);
        _historyPos = -1;
        _scrollToEnd = true;
    }

    public override void Draw(Rect r)
    {
        var bg = Col.Hex(T.Name == "Dark" ? "#1C1C1C" : "#FBFBFB");
        P.FillRect(r, bg);
        var inputRect = r.TakeBottom(30).Inset(4, 3);
        var outRect = r.CutBottom(30);
        var lh = P.LineHeight(FontSize.Normal, mono: true) + 2;
        var total = _lines.Count * lh + 8;
        if (_scrollToEnd) { Ui.ScrollTo("console", Math.Max(0, total - outRect.H)); _scrollToEnd = false; }
        var off = Ui.BeginScroll(outRect, "console");
        float y = outRect.Y + 4 - off;
        foreach (var (text, isInput, isErr) in _lines)
        {
            if (y + lh >= outRect.Y && y <= outRect.Bottom)
                P.Text(text, outRect.X + 8, y, isErr ? T.Error : isInput ? T.Accent : T.Text, FontSize.Normal, mono: true);
            y += lh;
        }
        Ui.EndScroll(outRect, "console", total);

        // Input line with history and Tab completion.
        if (Ui.Focus == Ui.Id("console:input"))
        {
            // Up/Down walk the command history (-1 = the fresh line); refocusing the field replaces its text with the
            // recalled line, caret at the end. These keys are taken before the field below sees them.
            if (Ui.In.TakeKey("Up") && _history.Count > 0) { _historyPos = _historyPos < 0 ? _history.Count - 1 : Math.Max(0, _historyPos - 1); _input = _history[_historyPos]; Ui.FocusText("console:input", _input, false); }
            if (Ui.In.TakeKey("Down") && _historyPos >= 0) { _historyPos++; _input = _historyPos < _history.Count ? _history[_historyPos] : ""; if (_historyPos >= _history.Count) _historyPos = -1; Ui.FocusText("console:input", _input, false); }
            if (Ui.In.Keys.Any(k => k.Key == "Tab"))
            {
                Ui.In.TakeKey("Tab");
                var completion = Complete(_input);
                if (completion != null) { _input = completion; Ui.FocusText("console:input", _input, false); }
            }
        }
        var text2 = _input;
        if (Ui.TextField(inputRect, "console:input", ref text2, ">>> type a command", mono: true))
        {
            if (Ui.TextEndKey is "Enter" or "KeypadEnter")
            {
                _input = "";
                Run(text2);
                Ui.FocusText("console:input", "", false);
            }
            else _input = text2; // clicked elsewhere: keep the line, do not run it
        }
    }

    /// <summary>
    /// Tab completion of "ops.&lt;operator id&gt;": one match completes it with "(", several are listed in the output and
    /// the line is extended to their longest common prefix (case-insensitive).
    /// </summary>
    private string? Complete(string prefix)
    {
        if (!prefix.StartsWith("ops.", StringComparison.Ordinal)) return null;
        var p = prefix[4..];
        var matches = Core.Ops.OperatorRegistry.All.Select(o => o.IdName).Where(id => id.StartsWith(p, StringComparison.OrdinalIgnoreCase)).ToList();
        if (matches.Count == 0) return null;
        if (matches.Count == 1) return "ops." + matches[0] + "(";
        _lines.Add((string.Join("  ", matches.Take(40)), false, false));
        _scrollToEnd = true;
        var common = matches.Aggregate((a, b) => new string(a.Zip(b).TakeWhile(z => char.ToLowerInvariant(z.First) == char.ToLowerInvariant(z.Second)).Select(z => z.First).ToArray()));
        return "ops." + common;
    }
}

/// <summary>Info log: journal of operator calls (in console syntax) and reports.</summary>
public sealed class InfoEditor : Editor
{
    public InfoEditor(Workbench wb) : base(wb) { }
    public override SpaceType Type => SpaceType.Info;
    public override string Title => "Info";
    public override string Icon => "info";
    private int _lastCount;

    public override void Draw(Rect r)
    {
        P.FillRect(r, T.Panel);
        var entries = Wb.Session.Journal.Entries;
        var lh = P.LineHeight(FontSize.Small, true) + 4;
        var total = entries.Count * lh + 8;
        // Follow the end of the log whenever a new entry arrives.
        if (entries.Count != _lastCount) { Ui.ScrollTo("info", Math.Max(0, total - r.H)); _lastCount = entries.Count; }
        var off = Ui.BeginScroll(r, "info");
        float y = r.Y + 4 - off;
        for (int i = 0; i < entries.Count; i++)
        {
            var e = entries[i];
            if (y + lh >= r.Y && y <= r.Bottom)
            {
                var isReport = e.Operator == "report";
                var col = isReport ? (e.Status == "Error" ? T.Error : T.Warning) : T.Text;
                var icon = isReport ? (e.Status == "Error" ? "error" : "warning") : "dot";
                Icons.Draw(P, icon, new Rect(r.X + 6, y + 1, lh - 2, lh - 2), isReport ? col : T.TextDim);
                var text = isReport ? e.Message ?? "" : e.ToScript();
                P.Text($"{e.Time:HH:mm:ss}  {text}", r.X + 10 + lh, y + 1, col, FontSize.Small, mono: true);
                var rr = new Rect(r.X, y, r.W, lh);
                // Identified by the entry's place in the log, not its position on screen (which changes while scrolling).
                var id = Ui.Id("info:" + i);
                var (hov, _, clicked) = Ui.Behavior(id, rr);
                if (hov && Ui.In.Pressed[1])
                    Ui.OpenMenu("infoctx", Ui.In.Mouse, new[] { new MenuEntry("Copy", () => Wb.Platform.SetClipboard(text), "file") });
            }
            y += lh;
        }
        Ui.EndScroll(r, "info", total);
    }
}
