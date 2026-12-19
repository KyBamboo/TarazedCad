using TarazedCad.Core.Data;
using TarazedCad.Core.Eval;

namespace TarazedCad.Core.Drawings;

/// <summary>Title-block values of a sheet after configuration, design properties and field codes are applied.</summary>
public sealed record TitleValues(string PartNumber, string Title, string Description, string Material, string Finish, string Revision, string Configuration);

/// <summary>
/// Fills the title block from the design: while a configuration is active its part number, description and configured
/// document properties (Material, Finish, Revision … columns) win over the title block's text, because the document holds
/// that variant; empty title-block fields fall back to the design's document properties. Field codes {partnumber},
/// {description}, {config}, {material}, {finish}, {revision}, {title} and {design} expand in every field, so a sheet of a
/// multi-part drawing can be numbered "{partnumber}-2".
/// </summary>
public static class TitleFields
{
    public static TitleValues Resolve(Document doc, DrawingSheet? sheet = null)
    {
        var tb = doc.Drawing.TitleBlock;
        var t = doc.Configurations;
        var row = t?.ActiveRow;
        string Meta(string key) => doc.Metadata.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) && v != ConfigEngine.NoneValue ? v.Trim() : "";
        // True when the active configuration sets this document property (its cell is not inherited).
        bool Configured(string key)
        {
            if (row == null || t == null) return false;
            if (key == "PartNumber") return !string.IsNullOrWhiteSpace(row.PartNumber);
            if (key == "Description") return !string.IsNullOrWhiteSpace(row.Description);
            var col = t.Columns.FirstOrDefault(c => c.Kind == ConfigColumnKind.DocumentProperty && string.Equals(c.Target, key, StringComparison.OrdinalIgnoreCase));
            return col != null && row.Cell(col.Id) != null;
        }
        string Field(string key, string explicitText)
        {
            if (Configured(key))
            {
                var configured = key switch { "PartNumber" => row!.PartNumber.Trim(), "Description" => row!.Description.Trim(), _ => Meta(key) };
                if (configured.Length > 0) return configured;
            }
            return !string.IsNullOrWhiteSpace(explicitText) ? explicitText.Trim() : Meta(key);
        }
        var pn = Field("PartNumber", tb.PartNumber);
        var desc = Field("Description", tb.Description);
        var material = Field("Material", tb.Material);
        var finish = Field("Finish", tb.Finish);
        var rev = Field("Revision", tb.Revision);
        var config = t is { Rows.Count: > 0 } ? t.ActiveName : "";
        var title = Field("Title", tb.Title);
        if (title.Length == 0) title = doc.Name;
        // Field codes stand for the resolved values; a field that itself holds codes contributes the design's property
        // instead ("DWG-{partnumber}" in the title block's part number means the design's part number).
        string Token(string key, string value) => value.IndexOf('{') < 0 ? value : Configured(key) ? Field(key, "") : Meta(key);
        var raw = new TitleValues(Token("PartNumber", pn), Token("Title", title), Token("Description", desc), Token("Material", material), Token("Finish", finish), Token("Revision", rev), config);
        string X(string s) => Expand(s, raw, doc.Name);
        var sheetTitle = sheet != null && !string.IsNullOrWhiteSpace(sheet.Title) ? sheet.Title : title;
        var sheetPn = sheet != null && !string.IsNullOrWhiteSpace(sheet.PartNumber) ? sheet.PartNumber : pn;
        return new TitleValues(X(sheetPn), X(sheetTitle), X(desc), X(material), X(finish), X(rev), config);
    }

    /// <summary>Replaces field codes (case-insensitive) with the resolved values.</summary>
    public static string Expand(string text, TitleValues v, string design)
    {
        if (string.IsNullOrEmpty(text) || text.IndexOf('{') < 0) return text;
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["partnumber"] = v.PartNumber, ["pn"] = v.PartNumber, ["description"] = v.Description, ["config"] = v.Configuration, ["configuration"] = v.Configuration,
            ["material"] = v.Material, ["finish"] = v.Finish, ["revision"] = v.Revision, ["rev"] = v.Revision, ["title"] = v.Title, ["design"] = design,
        };
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '{')
            {
                int j = text.IndexOf('}', i + 1);
                if (j > i && map.TryGetValue(text[(i + 1)..j].Trim(), out var val)) { sb.Append(val); i = j; continue; }
            }
            sb.Append(text[i]);
        }
        return sb.ToString();
    }
}
