using TarazedCad.Core.Data;
using TarazedCad.Core.Eval;
using TarazedCad.Core.Session;
using TarazedCad.Drafting;
using TarazedCad.Dxf;
using TarazedCad.Mathematics;

namespace TarazedCad.Core.Drawings;

/// <summary>PDF and DXF output of drawing sheets (always waits for every view to be computed).</summary>
public static class DrawingExport
{
    public static List<DrawingSheet> Select(DrawingData d, string names)
    {
        if (string.IsNullOrWhiteSpace(names)) return d.Sheets.ToList();
        var list = new List<DrawingSheet>();
        foreach (var n in names.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            list.Add(d.FindSheet(n) ?? throw new ArgumentException($"No drawing sheet '{n}'."));
        return list;
    }

    public static List<SheetGraphics> Compose(CadSession s, IReadOnlyList<DrawingSheet> sheets, out List<string> problems)
    {
        problems = new List<string>();
        var result = new List<SheetGraphics>();
        foreach (var sheet in sheets)
        {
            result.Add(SheetComposer.Compose(s, sheet, wait: true, out var layout));
            problems.AddRange(layout.Problems.Select(p => $"{sheet.Name}: {p}"));
        }
        return result;
    }

    /// <summary>
    /// Sheets of several configurations ("all", or names; "Default" = the base design), each composed with that
    /// configuration applied to a copy of the design, so every sheet carries its configuration's part number and geometry.
    /// The design itself is not changed.
    /// </summary>
    public static List<SheetGraphics> ComposeConfigurations(CadSession s, string sheetNames, string configurations, out List<string> problems)
    {
        var doc = s.Doc;
        var t = doc.Configurations;
        var rows = new List<ConfigRow?>();
        var spec = configurations.Trim();
        if (spec.Equals("all", StringComparison.OrdinalIgnoreCase) || spec == "*")
        {
            if (t == null || t.Rows.Count == 0) throw new ArgumentException("The design has no configurations.");
            rows.AddRange(t.Rows);
        }
        else
            foreach (var name in spec.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                if (t == null || t.IsBase(name)) { rows.Add(null); continue; }
                rows.Add(t.FindRow(name) ?? throw new ArgumentException($"No configuration '{name}'."));
            }
        var all = new List<SheetGraphics>();
        var issues = new List<string>();
        foreach (var row in rows)
        {
            var variant = ConfigEngine.Variant(doc, row);
            var label = row?.Name ?? t?.BaseName ?? "Default";
            all.AddRange(s.WithTemporaryDocument(variant, () =>
            {
                var g = Compose(s, Select(s.Doc.Drawing, sheetNames), out var p);
                issues.AddRange(p.Select(x => $"{label}: {x}"));
                // Named after the configuration too (DXF file names).
                return g.Select(x => { var r = new SheetGraphics { Width = x.Width, Height = x.Height, Name = $"{label} {x.Name}" }; r.Items.AddRange(x.Items); return r; }).ToList();
            }));
        }
        problems = issues;
        return all;
    }

    public static byte[] Pdf(CadSession s, IReadOnlyList<DrawingSheet> sheets, out List<string> problems)
    {
        var graphics = Compose(s, sheets, out problems);
        var tb = s.Doc.Drawing.TitleBlock;
        var tv = TitleFields.Resolve(s.Doc);
        var title = string.Join(" ", new[] { tv.PartNumber, tv.Title }.Where(x => !string.IsNullOrWhiteSpace(x)));
        return SheetPdf.Render(graphics, title, tb.DrawnBy, "Engineering drawing");
    }

    /// <summary>DXF files: one per sheet (the first keeps the given name, the others get -SheetName), or one with every sheet side by side.</summary>
    public static List<(string Path, byte[] Bytes)> Dxf(CadSession s, IReadOnlyList<DrawingSheet> sheets, string path, bool combined, DxfVersion version = DxfVersion.R2000) =>
        Dxf(Compose(s, sheets, out _), path, combined, version);

    /// <summary>DXF files of composed sheets (see <see cref="Dxf(CadSession, IReadOnlyList{DrawingSheet}, string, bool, DxfVersion)"/>).</summary>
    public static List<(string Path, byte[] Bytes)> Dxf(IReadOnlyList<SheetGraphics> graphics, string path, bool combined, DxfVersion version = DxfVersion.R2000)
    {
        var files = new List<(string, byte[])>();
        if (combined)
        {
            var w = new DxfWriter(version);
            SheetDxf.AddLayers(w);
            double x = 0;
            // Combined file: the sheets side by side along X, 50 mm apart.
            foreach (var g in graphics) { SheetDxf.Render(w, g, new Vec2d(x, 0)); x += g.Width + 50; }
            files.Add((path, w.ToBytes()));
            return files;
        }
        var dir = Path.GetDirectoryName(path) ?? "";
        var stem = Path.GetFileNameWithoutExtension(path);
        for (int i = 0; i < graphics.Count; i++)
        {
            var w = new DxfWriter(version);
            SheetDxf.AddLayers(w);
            SheetDxf.Render(w, graphics[i]);
            var name = i == 0 ? path : Path.Combine(dir, $"{stem}-{Safe(graphics[i].Name)}.dxf");
            files.Add((name, w.ToBytes()));
        }
        return files;
    }

    private static string Safe(string s) => new(s.Select(c => Path.GetInvalidFileNameChars().Contains(c) || c == ' ' ? '_' : c).ToArray());
}
