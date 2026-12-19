using TarazedCad.Imaging;

namespace TarazedCad.Core.Charts;

/// <summary>
/// A list of rows in columns for a panel of the window: plain data, built afresh from the design each time the panel
/// draws it, so it never holds anything stale. What the user does in it goes back as commands (operators by id), so
/// every change is an undo step and can be scripted:
///   a click on a row        <see cref="SelectOp"/> with key
///   a cell typed over       <see cref="EditOp"/> with key, column (its index), field (the column's name, if it has
///                           one) and value (the text typed)
///   Delete on a row         <see cref="DeleteOp"/> with key
/// </summary>
public sealed class Sheet
{
    /// <param name="Width">Width in pixels; the last column takes what is left.</param>
    /// <param name="Right">Numbers: set against the right edge of the column.</param>
    /// <param name="Aside">
    /// The Tab key passes over this column: it can be typed in after a click, but it is not on the way along the row
    /// (the same place written a second way, say).
    /// </param>
    /// <param name="Field">A name for the column that the edit command is given as field, beside its index (null = none).</param>
    public sealed record Column(string Title, float Width, bool Right = false, bool Aside = false, string? Field = null);

    /// <param name="Key">Names the row to the commands; unique in the sheet.</param>
    /// <param name="Editable">Which cells can be typed over (null = none).</param>
    /// <param name="Swatch">A small colour square before the first cell (the reading's colour in the 3D view).</param>
    public sealed record Row(string Key, string[] Cells, bool[]? Editable = null, ColorRgba? Swatch = null);

    /// <summary>A heading line across the sheet, before the row with index <paramref name="BeforeRow"/>.</summary>
    public sealed record Section(int BeforeRow, string Title, string? Detail = null);

    /// <summary>
    /// A value of the whole sheet, typed in a box above the rows (which way north is, for a list of bearings). Typing
    /// over it calls <paramref name="Operator"/> with value (the text typed).
    /// </summary>
    /// <param name="Suffix">Said after the box: the unit, or what the value stands for.</param>
    /// <param name="Width">How wide the box is, in pixels.</param>
    public sealed record Field(string Label, string Value, string Operator, string Suffix = "", string? Tooltip = null, float Width = 62);

    /// <summary>A button in the panel's header.</summary>
    public sealed record Button(string Label, string Icon, string Operator, string? Tooltip = null);

    public readonly List<Column> Columns = new();
    public readonly List<Row> Rows = new();
    public readonly List<Section> Sections = new();
    public readonly List<Button> Buttons = new();
    public readonly List<Field> Fields = new();
    public string? SelectedKey;
    /// <summary>What the sheet shows is still being worked out (a search under way): the panel draws it again shortly.</summary>
    public bool Busy;
    public string? SelectOp, EditOp, DeleteOp;
    /// <summary>Shown in place of the rows while there are none.</summary>
    public string Empty = "";
    /// <summary>One line under the rows (totals, what is still missing).</summary>
    public string Footer = "";
    /// <summary>
    /// Asks the panel to start typing in a cell (a reading just placed wants its level typed): the row's key and the
    /// column. The panel does it once for each new value of <see cref="EditSerial"/>.
    /// </summary>
    public (string Key, int Column)? EditCell;
    public int EditSerial;
}
