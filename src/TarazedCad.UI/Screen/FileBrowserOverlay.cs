using TarazedCad.UI.Toolkit;

namespace TarazedCad.UI.Screen;

/// <summary>In-app file browser (Blender's file browser) used when no native dialog is available.</summary>
public sealed class FileBrowserOverlay
{
    private readonly Workbench _wb;
    private string _dir = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    private string _name = "";
    private string _title = "";
    private bool _save;
    private string[] _patterns = Array.Empty<string>();
    private Action<string>? _done;
    private string? _error;

    public FileBrowserOverlay(Workbench wb) { _wb = wb; }
    public bool IsOpen { get; private set; }

    /// <summary>Shows the browser; <paramref name="done"/> gets the chosen full path (it is not called on Cancel).</summary>
    public void Open(string title, bool save, IReadOnlyList<(string Label, string Pattern)> filters, string? defaultName, Action<string> done)
    {
        _title = title; _save = save; _done = done; _name = defaultName ?? ""; _error = null;
        // Filters like "*.step;*.stp" become a flat list of extensions (".step", ".stp") matched against file names.
        _patterns = filters.SelectMany(f => f.Pattern.Split(';', StringSplitOptions.RemoveEmptyEntries)).Select(p => p.Trim().TrimStart('*')).ToArray();
        if (_wb.Session.FilePath is { } fp && Directory.Exists(Path.GetDirectoryName(fp))) _dir = Path.GetDirectoryName(fp)!;
        IsOpen = true;
    }

    public void Draw(Rect screen)
    {
        if (!IsOpen) return;
        var ui = _wb.Ui; var t = ui.Theme; var p = ui.P;
        var r = new Rect(screen.CenterX - 360, screen.Y + 70, 720, Math.Min(560, screen.H - 140));
        // Modal: dims the window and blocks the whole screen below layer 95, so only the browser takes the mouse.
        var prev = ui.Layer; ui.Layer = 95;
        p.FillRect(screen, Col.Black.WithAlpha(0.25f));
        ui.Block(screen, 95);
        _wb.ModalPanel(r, _title);
        // Path bar.
        var pathRow = new Rect(r.X + 12, r.Y + 36, r.W - 24, 26);
        if (ui.IconButton(pathRow.TakeLeft(26), "chevron_left", "Parent folder"))
        {
            var parent = Directory.GetParent(_dir);
            if (parent != null) _dir = parent.FullName;
        }
        var dirText = _dir;
        if (ui.TextField(pathRow.CutLeft(30), "fb:dir", ref dirText) && Directory.Exists(dirText)) _dir = dirText;
        // Listing.
        var list = new Rect(r.X + 12, pathRow.Bottom + 8, r.W - 24, r.H - 150);
        p.FillRoundRect(list, 4, t.Field);
        p.StrokeRoundRect(list, 4, 1, t.FieldBorder);
        IEnumerable<string> dirs = Array.Empty<string>(), files = Array.Empty<string>();
        try
        {
            dirs = Directory.EnumerateDirectories(_dir).Where(d => !Path.GetFileName(d).StartsWith('.')).OrderBy(d => d, StringComparer.OrdinalIgnoreCase);
            files = Directory.EnumerateFiles(_dir).Where(f => _patterns.Length == 0 || _patterns.Any(pt => f.EndsWith(pt, StringComparison.OrdinalIgnoreCase)))
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _error = e.Message; }
        // The folder is listed afresh every frame (hidden dot-folders left out, folders first); rows outside the visible
        // part are only counted for the scroll height, not drawn.
        var off = ui.BeginScroll(list, "fb:list");
        float y = list.Y + 4 - off;
        foreach (var d in dirs.Concat(files).ToList())
        {
            bool isDir = Directory.Exists(d);
            var rr = new Rect(list.X + 4, y, list.W - 14, 22);
            y += 22;
            if (rr.Bottom < list.Y || rr.Y > list.Bottom) continue;
            var id = ui.Id("fb:" + d);
            var (hov, _, clicked) = ui.Behavior(id, rr);
            var name = Path.GetFileName(d);
            if (hov) p.FillRoundRect(rr, 3, t.RowHover);
            if (!isDir && name == _name) p.FillRoundRect(rr, 3, t.RowSelected);
            Icons.Draw(p, isDir ? "folder" : "file", new Rect(rr.X + 2, rr.Y + 3, 16, 16), t.IconColor);
            p.TextIn(name, new Rect(rr.X + 24, rr.Y, rr.W - 140, rr.H), t.Text);
            if (!isDir) { try { p.TextIn($"{new FileInfo(d).Length / 1024.0:F0} KB", rr.Inset(6, 0), t.TextDim, HAlign.Right, FontSize.Small); } catch (IOException) { } }
            if (clicked)
            {
                if (isDir) _dir = d;
                else { _name = name; if (ui.In.DoubleClick) Accept(); }
            }
        }
        ui.EndScroll(list, "fb:list", y + off - list.Y + 4);
        // Name + buttons.
        var nameRow = new Rect(r.X + 12, list.Bottom + 10, r.W - 24, 26);
        ui.TextField(nameRow.CutRight(220), "fb:name", ref _name, "file name");
        if (ui.Button(new Rect(nameRow.Right - 210, nameRow.Y, 100, 26), _save ? "Save" : "Open", style: ButtonStyle.Primary, enabled: _name.Length > 0)) Accept();
        if (ui.Button(new Rect(nameRow.Right - 104, nameRow.Y, 104, 26), "Cancel") || ui.In.TakeKey("Escape")) IsOpen = false;
        if (_error != null) p.TextIn(_error, new Rect(r.X + 12, r.Bottom - 28, r.W - 24, 22), t.Error, HAlign.Left, FontSize.Small);
        ui.Layer = prev;
    }

    /// <summary>Open needs an existing file; Save adds the first filter's extension when the name has none.</summary>
    private void Accept()
    {
        var path = Path.Combine(_dir, _name);
        if (!_save && !File.Exists(path)) { _error = "File does not exist."; return; }
        if (_save && _patterns.Length > 0 && !_patterns.Any(pt => path.EndsWith(pt, StringComparison.OrdinalIgnoreCase))) path += _patterns[0];
        IsOpen = false;
        _done?.Invoke(path);
    }
}
