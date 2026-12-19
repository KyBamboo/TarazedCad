using System.Globalization;
using System.Net;
using System.Text;

namespace TarazedCad.Core.Charts;

/// <summary>
/// A flow chart: nodes on a grid, connectors with labels, containers round groups of nodes. It is plain data, so
/// whoever builds one (an add-on, from the features of a design) needs no window, and it is shown three ways from
/// the one arrangement (<see cref="Arrange"/>):
///   in the program   a chart panel draws it, and a click on a node edits the feature the node stands for
///   as a picture     <see cref="ToSvg"/>, which any browser opens
///   for editing      <see cref="ToFlowDesigner"/>, a Flow Designer document (.flow.json)
/// The look is Flow Designer's light theme (Paper): labelled containers, rounded nodes coloured by role, a small
/// rounded node for a loss on a line.
/// </summary>
public sealed class FlowChart
{
    /// <param name="Role">Colour role: Default, Primary, Secondary, Success, Warning, Info.</param>
    /// <param name="Lines">The node's text; the first line is its heading when there are more.</param>
    /// <param name="Group">Id of the container the node sits in.</param>
    /// <param name="Pill">A loss on a line (cable, attenuators): drawn as a small rounded pill, not a box.</param>
    /// <param name="Feature">Id of the feature the node stands for: a click on the node opens it for editing.</param>
    /// <param name="Operator">For a node that stands for something not made yet: the command that makes it.</param>
    /// <param name="Args">What <paramref name="Operator"/> is given when the box is clicked (null = nothing: the command asks for what it needs).</param>
    /// <param name="Selected">Drawn with the selection's outline.</param>
    public sealed record Node(string Id, string Role, string[] Lines, string Group, int Col, int Row, bool Pill = false, string? Feature = null, string? Operator = null,
        IReadOnlyDictionary<string, object?>? Args = null, bool Selected = false);
    public sealed record Link(string From, string To, string Label, bool Dashed = false);
    public sealed record Container(string Id, string Title, string Role);

    public string Title = "";
    public string Sub = "";
    public readonly List<Node> Nodes = new();
    public readonly List<Link> Links = new();
    public readonly List<Container> Containers = new();
    /// <summary>Things the chart's reader should know (what is missing, what is over a limit), listed under it.</summary>
    public readonly List<string> Notes = new();
    /// <summary>What the chart shows is still being worked out (a search under way): the panel draws it again shortly.</summary>
    public bool Busy;

    /// <summary>The sizes a chart is arranged with: larger for a picture, tighter for a panel of the window.</summary>
    /// <param name="Left">Margin left of the first column.</param>
    /// <param name="Top">Where the first row of cells starts (room for the title above it).</param>
    /// <param name="PadX">How far a container reaches beyond its nodes, left and right.</param>
    /// <param name="PadTop">The same above (room for the container's title strip).</param>
    public sealed record Metrics(double CellW, double CellH, double BoxW, double BoxH, double PillW, double PillH, double Left, double Top, double PadX, double PadTop, double PadBottom, double CharW)
    {
        public static readonly Metrics Print = new(310, 164, 240, 92, 150, 46, 46, 104, 22, 44, 20, 7.0);
        public static readonly Metrics Screen = new(262, 108, 204, 68, 140, 34, 14, 30, 8, 24, 8, 6.4);
    }

    public sealed record Box(Node Node, double X, double Y, double W, double H);
    public sealed record Panel(Container Group, double X, double Y, double W, double H);
    /// <param name="Points">The connector's corners from its start to its arrow head; corners are drawn rounded.</param>
    public sealed record Wire(Link Link, (double X, double Y)[] Points, double LabelX, double LabelY);

    /// <summary>A chart arranged: every box, panel and connector with its place, in the chart's own units.</summary>
    public sealed class Layout
    {
        public double Width, Height, NotesY;
        public readonly List<Box> Boxes = new();
        public readonly List<Panel> Panels = new();
        public readonly List<Wire> Wires = new();
    }

    public Layout Arrange(Metrics m)
    {
        var lay = new Layout();
        if (Nodes.Count == 0) { lay.Width = m.Left * 2 + m.CellW; lay.Height = m.Top + m.CellH; lay.NotesY = m.Top + 16; return lay; }
        Box Place(Node n)
        {
            double w = n.Pill ? m.PillW : m.BoxW, h = n.Pill ? m.PillH : m.BoxH;
            return new Box(n, m.Left + n.Col * m.CellW + (m.CellW - w) / 2, m.Top + n.Row * m.CellH + (m.CellH - h) / 2, w, h);
        }
        foreach (var n in Nodes) lay.Boxes.Add(Place(n));
        Box Of(string id) => lay.Boxes.First(b => b.Node.Id == id);
        foreach (var g in Containers)
        {
            var mine = lay.Boxes.Where(b => b.Node.Group == g.Id).ToList();
            if (mine.Count == 0) continue;
            double x0 = mine.Min(b => b.X) - m.PadX, y0 = mine.Min(b => b.Y) - m.PadTop, x1 = mine.Max(b => b.X + b.W) + m.PadX, y1 = mine.Max(b => b.Y + b.H) + m.PadBottom;
            lay.Panels.Add(new Panel(g, x0, y0, x1 - x0, y1 - y0));
        }
        // Connectors run along a row or a column; one that would pass behind a node goes round by the right.
        double reach = 0;
        foreach (var l in Links)
        {
            Box a = Of(l.From), b = Of(l.To);
            double ax = a.X + a.W / 2, ay = a.Y + a.H / 2, bx = b.X + b.W / 2, by = b.Y + b.H / 2;
            double labelW = m.CharW * l.Label.Length + 12;
            if (Math.Abs(ay - by) < 1)
            {
                bool right = bx > ax;
                double x0 = right ? a.X + a.W : a.X, x1 = right ? b.X - 2 : b.X + b.W + 2;
                lay.Wires.Add(new Wire(l, new[] { (x0, ay), (x1, ay) }, (x0 + x1) / 2, ay));
            }
            else if (Nodes.Any(n => n.Col == a.Node.Col && n.Row > Math.Min(a.Node.Row, b.Node.Row) && n.Row < Math.Max(a.Node.Row, b.Node.Row)))
            {
                // Its label goes to the right of the upright run, clear of the nodes.
                double beside = a.X + a.W + 30 + 16 * (b.Node.Row - 2);
                lay.Wires.Add(new Wire(l, new[] { (a.X + a.W, ay + 14), (beside, ay + 14), (beside, by), (b.X + b.W + 2, by) }, beside + 10 + labelW / 2, (ay + by) / 2 + 30));
                reach = Math.Max(reach, beside + 14 + labelW);
            }
            else
            {
                bool down = by > ay;
                double y0 = down ? a.Y + a.H : a.Y, y1 = down ? b.Y - 2 : b.Y + b.H + 2;
                lay.Wires.Add(new Wire(l, new[] { (ax, y0), (ax, y1) }, ax, (y0 + y1) / 2));
                reach = Math.Max(reach, ax + labelW / 2 + 6);
            }
        }
        int cols = Nodes.Max(n => n.Col) + 1, rows = Nodes.Max(n => n.Row) + 1;
        lay.Width = Math.Max(m.Left * 2 + cols * m.CellW, reach + m.Left);
        lay.NotesY = m.Top + rows * m.CellH + 22;
        lay.Height = m.Top + rows * m.CellH + 30 + Notes.Count * 20 + (Notes.Count > 0 ? 14 : 0);
        return lay;
    }

    /// <summary>Fill, outline and text colour of each role, and the chart's own colours (Flow Designer's Paper theme).</summary>
    public static readonly IReadOnlyDictionary<string, (string Fill, string Edge, string Text)> Roles = new Dictionary<string, (string, string, string)>
    {
        ["Default"] = ("#FFFFFF", "#9A9486", "#2A2722"), ["Primary"] = ("#E4F1F8", "#2C7EA1", "#10323F"), ["Secondary"] = ("#F7EBD2", "#B4832A", "#4A3510"),
        ["Success"] = ("#E2F3E8", "#3E8F5E", "#17351F"), ["Warning"] = ("#FBEEDA", "#C08A2E", "#4A3510"), ["Info"] = ("#EDE9F8", "#6C5DBE", "#231C4A"),
    };
    public const string Paper = "#FBFAF7", GroupFill = "#F2F0EA", GroupEdge = "#CFCBBF", WireColor = "#6E6858", Ink = "#2A2722", Dim = "#6E6858", NoteColor = "#A8661A";
    public static (string Fill, string Edge, string Text) RoleOf(string role) => Roles.TryGetValue(role, out var r) ? r : Roles["Default"];

    private static string T(string s) => WebUtility.HtmlEncode(s);

    public string ToSvg()
    {
        var sb = new StringBuilder();
        var lay = Arrange(Metrics.Print);
        double width = lay.Width, height = lay.Height;
        string F(double v) => v.ToString("0.#", CultureInfo.InvariantCulture);
        sb.Append($"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{F(width)}\" height=\"{F(height)}\" viewBox=\"0 0 {F(width)} {F(height)}\" font-family=\"Segoe UI, Arial, sans-serif\" font-size=\"12.5\">\n");
        sb.Append($"<defs><marker id=\"a\" markerWidth=\"10\" markerHeight=\"8\" refX=\"9\" refY=\"4\" orient=\"auto\"><path d=\"M0,0 L10,4 L0,8 z\" fill=\"{WireColor}\"/></marker></defs>\n");
        sb.Append($"<rect width=\"{F(width)}\" height=\"{F(height)}\" fill=\"{Paper}\"/>\n");
        sb.Append($"<text x=\"{F(Metrics.Print.Left)}\" y=\"34\" font-size=\"18\" font-weight=\"600\" fill=\"{Ink}\">{T(Title)}</text>\n");
        sb.Append($"<text x=\"{F(Metrics.Print.Left)}\" y=\"56\" fill=\"{Dim}\">{T(Sub)}</text>\n");
        // Containers, as Flow Designer draws them: a panel outlined in the container's colour, its title on a tinted
        // strip along the top.
        foreach (var g in lay.Panels)
        {
            var (tint, edge, _) = RoleOf(g.Group.Role);
            sb.Append($"<rect x=\"{F(g.X)}\" y=\"{F(g.Y)}\" width=\"{F(g.W)}\" height=\"{F(g.H)}\" rx=\"10\" fill=\"{GroupFill}\" stroke=\"{edge}\" stroke-width=\"1.3\"/>\n");
            sb.Append($"<rect x=\"{F(g.X + 9)}\" y=\"{F(g.Y + 7)}\" width=\"{F(g.W - 18)}\" height=\"20\" rx=\"6\" fill=\"{tint}\"/>\n");
            sb.Append($"<text x=\"{F(g.X + 20)}\" y=\"{F(g.Y + 21.5)}\" font-size=\"12\" font-weight=\"700\" fill=\"{edge}\">{T(g.Group.Title)}</text>\n");
        }
        // Connectors with rounded corners; a label sits on its line in a small white box.
        foreach (var w in lay.Wires)
        {
            var at = w.Points;
            var path = new StringBuilder($"M{F(at[0].X)},{F(at[0].Y)}");
            for (int k = 1; k < at.Length - 1; k++)
            {
                (double X, double Y) before = at[k - 1], corner = at[k], after = at[k + 1];
                double inLen = Math.Sqrt(Math.Pow(corner.X - before.X, 2) + Math.Pow(corner.Y - before.Y, 2)), outLen = Math.Sqrt(Math.Pow(after.X - corner.X, 2) + Math.Pow(after.Y - corner.Y, 2));
                double cut = Math.Min(9, Math.Min(inLen, outLen) / 2);
                path.Append($" L{F(corner.X - (corner.X - before.X) / inLen * cut)},{F(corner.Y - (corner.Y - before.Y) / inLen * cut)} Q{F(corner.X)},{F(corner.Y)} {F(corner.X + (after.X - corner.X) / outLen * cut)},{F(corner.Y + (after.Y - corner.Y) / outLen * cut)}");
            }
            path.Append($" L{F(at[^1].X)},{F(at[^1].Y)}");
            sb.Append($"<path d=\"{path}\" fill=\"none\" stroke=\"{WireColor}\" stroke-width=\"1.6\"{(w.Link.Dashed ? " stroke-dasharray=\"6 5\"" : "")} marker-end=\"url(#a)\"/>\n");
            if (w.Link.Label.Length == 0) continue;
            double lw = Metrics.Print.CharW * w.Link.Label.Length + 12;
            sb.Append($"<rect x=\"{F(w.LabelX - lw / 2)}\" y=\"{F(w.LabelY - 10)}\" width=\"{F(lw)}\" height=\"20\" rx=\"4\" fill=\"#FFFFFF\"/>\n");
            sb.Append($"<text x=\"{F(w.LabelX)}\" y=\"{F(w.LabelY + 4.5)}\" text-anchor=\"middle\" fill=\"{Ink}\">{T(w.Link.Label)}</text>\n");
        }
        // Nodes: a heading in the node's colour, the rest below it, all centred as Flow Designer centres its text.
        foreach (var b in lay.Boxes)
        {
            var n = b.Node;
            var (fill, edge, text) = RoleOf(n.Role);
            sb.Append($"<rect x=\"{F(b.X)}\" y=\"{F(b.Y)}\" width=\"{F(b.W)}\" height=\"{F(b.H)}\" rx=\"{(n.Pill ? F(b.H / 2) : "9")}\" fill=\"{fill}\" stroke=\"{edge}\" stroke-width=\"1.8\"/>\n");
            var lines = n.Lines.Where(s => s.Length > 0).ToList();
            double ty = b.Y + b.H / 2 - (lines.Count - 1) * 8.5 + 4.5;
            for (int i = 0; i < lines.Count; i++)
            {
                bool head = i == 0 && !n.Pill && lines.Count > 1;
                sb.Append($"<text x=\"{F(b.X + b.W / 2)}\" y=\"{F(ty)}\" text-anchor=\"middle\" fill=\"{(head ? edge : text)}\"{(head ? " font-weight=\"700\" font-size=\"11.5\" letter-spacing=\"0.6\"" : "")}>{T(lines[i])}</text>\n");
                ty += 17;
            }
        }
        double ny = lay.NotesY;
        foreach (var note in Notes) { sb.Append($"<text x=\"{F(Metrics.Print.Left)}\" y=\"{F(ny)}\" fill=\"{NoteColor}\">• {T(note)}</text>\n"); ny += 20; }
        sb.Append("</svg>\n");
        return sb.ToString();
    }

    /// <summary>
    /// The same chart as a Flow Designer document: its .flow.json, as its README gives it (camel-case names, enums
    /// by name; nodes with id, text, x, y, shape, role and groupId; edges with sourceId, targetId, label and dashed;
    /// groups with id, title and role). Each node's text is its lines; the places are this chart's own, and Flow
    /// Designer's auto-layout will lay it out afresh if asked.
    /// </summary>
    public string ToFlowDesigner()
    {
        string Q(string s) => System.Text.Json.JsonSerializer.Serialize(s);
        string F(double v) => v.ToString("0.#", CultureInfo.InvariantCulture);
        var lay = Arrange(Metrics.Print);
        var sb = new StringBuilder("{\n");
        sb.Append($"  \"title\": {Q(Title)},\n  \"themeName\": \"Paper\",\n  \"nodes\": [\n");
        var nodes = lay.Boxes.Select(b =>
            $"    {{ \"id\": {Q(b.Node.Id)}, \"text\": {Q(string.Join("\n", b.Node.Lines.Where(s => s.Length > 0)))}, \"x\": {F(b.X)}, \"y\": {F(b.Y)}, \"shape\": \"{(b.Node.Pill ? "Stadium" : "Rounded")}\", \"role\": {Q(b.Node.Role)}, \"groupId\": {Q(b.Node.Group)} }}").ToList();
        if (Notes.Count > 0)
            nodes.Add($"    {{ \"id\": \"notes\", \"text\": {Q(string.Join("\n", Notes.Select(n => "• " + n)))}, \"x\": {F(Metrics.Print.Left)}, \"y\": {F(lay.NotesY - 12)}, \"shape\": \"Rectangle\", \"role\": \"Warning\" }}");
        sb.Append(string.Join(",\n", nodes)).Append("\n  ],\n  \"edges\": [\n");
        sb.Append(string.Join(",\n", Links.Select((l, i) => $"    {{ \"id\": \"e{i + 1}\", \"sourceId\": {Q(l.From)}, \"targetId\": {Q(l.To)}, \"label\": {Q(l.Label)}{(l.Dashed ? ", \"dashed\": true" : "")} }}")));
        sb.Append("\n  ],\n  \"groups\": [\n");
        sb.Append(string.Join(",\n", lay.Panels.Select(g => $"    {{ \"id\": {Q(g.Group.Id)}, \"title\": {Q(g.Group.Title)}, \"role\": {Q(g.Group.Role)} }}")));
        sb.Append("\n  ]\n}\n");
        return sb.ToString();
    }
}
