using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using TarazedCad.Core.Drawings;
using TarazedCad.Core.Serialization;
using TarazedCad.Core.Session;
using TarazedCad.Drafting;
using TarazedCad.Geometry;
using TarazedCad.Testing;

/// <summary>
/// A drawing is drawn in the design's unit until a unit is chosen for the drawing itself: an inch design's sheet reads
/// inches everywhere (dimensions, callouts, title block, notes, PDF and DXF) with inch decimals and tolerances, and a
/// drawing saved before this keeps the unit it was drawn in.
/// </summary>
public static class DrawingUnitsTests
{
    private static Dictionary<string, object?> A(params (string K, object? V)[] kv) => kv.ToDictionary(x => x.K, x => x.V);
    private static void Ok(CadSession s, string op, Dictionary<string, object?>? args = null) => Kernels.Ok(s.Call(op, args), s);

    private static string Temp(string name)
    {
        var dir = Path.Combine(Path.GetTempPath(), "tarazedcad-drawing-units-tests");
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, name);
    }

    /// <summary>60 × 40 × 30 box (centred in XY, z from 0) with a Ø10 hole along Y at z = 15; a front view with the
    /// width, the height and the hole's callout.</summary>
    private static void PartAndSheet(CadSession s)
    {
        Ok(s, "feature.box", A(("length", "60 mm"), ("width", "40 mm"), ("height", "30 mm")));
        Ok(s, "feature.construction_plane", A(("mode", "Offset"), ("reference", "XZ"), ("distance", "-30 mm"), ("name", "Hole Plane")));
        Ok(s, "select.item", A(("kind", "ConstructionPlane"), ("key", "Hole Plane")));
        Ok(s, "feature.cylinder", A(("center_y", "15 mm"), ("diameter", "10 mm"), ("height", "60 mm"), ("operation", "Cut"), ("name", "Hole")));
        Ok(s, "drawing.base_view", A(("orientation", "front"), ("scale", "1:1"), ("position", "[150, 150]")));
        Ok(s, "drawing.dimension", A(("view", "Front"), ("kind", "horizontal"), ("model_points", "[[-30, -20, 0], [30, -20, 0]]")));
        Ok(s, "drawing.dimension", A(("view", "Front"), ("kind", "vertical"), ("model_points", "[[30, -20, 0], [30, -20, 30]]")));
        Ok(s, "drawing.hole_callout", A(("view", "Front"), ("model_point", "[0, -20, 15]")));
    }

    private static List<string> Texts(CadSession s)
    {
        var g = SheetComposer.Compose(s, s.Doc.Drawing.Sheets[0], wait: true, out _);
        return g.Items.OfType<SheetText>().Select(t => t.Text).ToList();
    }

    private static string PdfContent(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var text = Encoding.Latin1.GetString(bytes);
        var content = new StringBuilder();
        foreach (Match m in Regex.Matches(text, @"/Length (\d+) /Filter /FlateDecode >>\nstream\n"))
        {
            using var z = new ZLibStream(new MemoryStream(bytes, m.Index + m.Length, int.Parse(m.Groups[1].Value)), CompressionMode.Decompress);
            using var r = new StreamReader(z, Encoding.Latin1);
            content.Append(r.ReadToEnd());
        }
        return content.ToString();
    }

    [Test]
    public static void ADrawingOfAnInchDesignIsInInchesEverywhere() => Kernels.ForEach((s, kernel) =>
    {
        s.Doc.DisplayLengthUnit = "in";
        PartAndSheet(s);
        var st = s.Doc.Drawing.Settings;
        Assert.Equal(DrawingUnitsChoice.Design, st.UnitsChoice);
        Assert.Equal(DrawingUnits.Inches, st.Units);
        // 60 mm = 2.362 in, 30 mm = 1.181 in, Ø10 mm = Ø.394 in: three decimals and no leading zero (ASME inch style).
        var t = Texts(s);
        string all = string.Join(" | ", t);
        Assert.True(t.Contains("2.362") && t.Contains("1.181"), all);
        Assert.True(t.Any(x => x.StartsWith("Ø.394", StringComparison.Ordinal)), all);
        Assert.True(t.Contains("INCHES") && !t.Contains("MILLIMETERS"), "title block UNITS: " + all);
        Assert.True(t.Any(x => x.Contains("DIMENSIONS ARE IN INCHES")), "the note: " + all);
        Assert.True(t.Any(x => x.Contains(".XX ±.01") && x.Contains(".XXX ±.005")), "the general tolerances: " + all);
        Assert.True(t.Any(x => x.Contains("BREAK ALL SHARP EDGES .008-.020 MAX")), "the edge break in inches: " + all);

        // The same in the files.
        var pdf = Temp($"units_{kernel}.pdf");
        Ok(s, "drawing.export_pdf", A(("file_path", pdf)));
        var c = PdfContent(pdf);
        Assert.True(c.Contains("(2.362)") && c.Contains("(INCHES)"), "PDF text");
        var dxf = Temp($"units_{kernel}.dxf");
        foreach (var f in Directory.GetFiles(Path.GetDirectoryName(dxf)!, $"units_{kernel}*.dxf")) File.Delete(f);
        Ok(s, "drawing.export_dxf", A(("file_path", dxf)));
        var d = File.ReadAllText(dxf);
        Assert.True(d.Contains("2.362") && d.Contains("INCHES") && !d.Contains("MILLIMETERS"), "DXF text");

        // The design goes metric: the drawing follows, with millimetre decimals and tolerances.
        s.Doc.DisplayLengthUnit = "cm";
        Assert.Equal(DrawingUnits.Millimeters, st.Units);
        t = Texts(s); all = string.Join(" | ", t);
        Assert.True(t.Contains("60.0") && t.Contains("30.0") && t.Any(x => x.StartsWith("Ø10.0", StringComparison.Ordinal)), all);
        Assert.True(t.Contains("MILLIMETERS") && t.Any(x => x.Contains(".X ±0.1")), all);
        Assert.True(t.Any(x => x.Contains("BREAK ALL SHARP EDGES 0.2-0.5 MAX")), "the edge break in millimetres: " + all);
        // Feet are drawn in inches.
        s.Doc.DisplayLengthUnit = "ft";
        Assert.Equal(DrawingUnits.Inches, st.Units);
    });

    [Test]
    public static void AUnitChosenForTheDrawingStays()
    {
        using var s = new CadSession(KernelFactory.CreateMeshKernel());
        s.Doc.DisplayLengthUnit = "in";
        PartAndSheet(s);
        Ok(s, "drawing.settings", A(("units", "Millimeters")));
        var st = s.Doc.Drawing.Settings;
        Assert.Equal(DrawingUnitsChoice.Millimeters, st.UnitsChoice);
        Assert.True(Texts(s).Contains("60.0"), "chosen millimetres");
        s.Doc.DisplayLengthUnit = "ft";
        Assert.Equal(DrawingUnits.Millimeters, st.Units);
        Assert.True(Texts(s).Contains("60.0"), "still millimetres when the design changes unit");

        // Saved and read back (a file, and an undo snapshot): the choice is kept.
        var back = Json.Deserialize<TarazedCad.Core.Data.Document>(Json.Serialize(s.Doc));
        Assert.Equal(DrawingUnitsChoice.Millimeters, back.Drawing.Settings.UnitsChoice);
        Assert.Equal(DrawingUnits.Millimeters, back.Drawing.Settings.Units);
        Assert.True(s.UndoStep() && s.RedoStep(), "undo and redo");
        Assert.Equal(DrawingUnitsChoice.Millimeters, s.Doc.Drawing.Settings.UnitsChoice);

        // Back to following: the design's feet are drawn in inches.
        Ok(s, "drawing.settings", A(("units", "Design")));
        Assert.Equal(DrawingUnits.Inches, s.Doc.Drawing.Settings.Units);
        Assert.True(Texts(s).Contains("2.362"), "follows again");
        back = Json.Deserialize<TarazedCad.Core.Data.Document>(Json.Serialize(s.Doc));
        Assert.Equal(DrawingUnitsChoice.Design, back.Drawing.Settings.UnitsChoice);
        Assert.Equal(DrawingUnits.Inches, back.Drawing.Settings.Units);
    }

    /// <summary>The document's JSON as a file from before the choice existed: no UnitsChoice and no inch figures.</summary>
    private static TarazedCad.Core.Data.Document AsAnOlderFile(TarazedCad.Core.Data.Document doc, string? units = null)
    {
        var root = JsonNode.Parse(Json.Serialize(doc))!;
        var st = root["Drawing"]!["Settings"]!.AsObject();
        foreach (var k in new[] { "UnitsChoice", "InchPrecision", "InchTol2", "InchTol3" }) Assert.True(st.Remove(k), k + " is written");
        if (units != null) st["Units"] = units;   // what an older version had stored (it never followed the design)
        return Json.Deserialize<TarazedCad.Core.Data.Document>(root.ToJsonString());
    }

    [Test]
    public static void ADrawingFromBeforeKeepsTheUnitItWasDrawnIn()
    {
        using var s = new CadSession(KernelFactory.CreateMeshKernel());
        PartAndSheet(s);
        // Drawn in millimetres in a design that is now in inches: it stays millimetres.
        s.Doc.Drawing.Settings.Units = DrawingUnits.Millimeters;
        s.Doc.DisplayLengthUnit = "in";
        var old = AsAnOlderFile(s.Doc);
        Assert.Equal(DrawingUnitsChoice.Millimeters, old.Drawing.Settings.UnitsChoice);
        Assert.Equal(DrawingUnits.Millimeters, old.Drawing.Settings.Units);

        // Drawn in inches with its own decimals and tolerances: those stay the inch figures.
        var st = s.Doc.Drawing.Settings;
        st.Units = DrawingUnits.Inches; st.Precision = 2; st.Tol2 = 0.02; st.Tol3 = 0.004;
        string before = $".XX ±.02  .XXX ±.004  ANGLES ±0.5°";
        old = AsAnOlderFile(s.Doc);
        var ost = old.Drawing.Settings;
        Assert.Equal(DrawingUnitsChoice.Inches, ost.UnitsChoice);
        Assert.Equal(2, ost.Decimals);
        Assert.Equal(before, ost.ToleranceText());

        // A design whose drawing was never drawn (no sheets) follows its unit from now on.
        using var s2 = new CadSession(KernelFactory.CreateMeshKernel());
        s2.Doc.DisplayLengthUnit = "in";
        old = AsAnOlderFile(s2.Doc, units: "Millimeters");   // an older version's default, never chosen
        Assert.Equal(DrawingUnitsChoice.Design, old.Drawing.Settings.UnitsChoice);
        Assert.Equal(DrawingUnits.Inches, old.Drawing.Settings.Units);
    }

    [Test]
    public static void EachUnitKeepsItsOwnDecimalsAndTolerances()
    {
        using var s = new CadSession(KernelFactory.CreateMeshKernel());
        s.Doc.DisplayLengthUnit = "in";
        PartAndSheet(s);
        var st = s.Doc.Drawing.Settings;
        Ok(s, "drawing.settings", A(("decimals", 2), ("tol2", 0.02)));
        Assert.Equal(2, st.InchPrecision);
        Assert.Equal(1, st.Precision);
        Assert.Near(0.02, st.InchTol2, 1e-12); Assert.Near(0.05, st.Tol2, 1e-12);
        Assert.True(Texts(s).Contains("2.36"), "two inch decimals");
        s.Doc.DisplayLengthUnit = "mm";
        Assert.True(Texts(s).Contains("60.0"), "the millimetre figures are untouched");
        // The panel shows the rows of the unit the drawing is in.
        var rna = TarazedCad.Core.Rna.RnaStruct.For(typeof(DrawingSettings));
        bool Shown(string name) => rna.Get(name).IsVisible(st);
        Assert.True(Shown("Precision") && !Shown("InchPrecision") && Shown("Tol1") && !Shown("InchTol2"));
        Assert.False(Shown("Units"), "the unit in use is not a row of its own");
        Assert.True(Shown("UnitsChoice"));
        s.Doc.DisplayLengthUnit = "in";
        Assert.True(!Shown("Precision") && Shown("InchPrecision") && !Shown("Tol1") && Shown("InchTol2") && Shown("InchTol3"));
    }

    [Test]
    public static void AScriptCanSetTheDesignUnit()
    {
        using var s = new CadSession(KernelFactory.CreateMeshKernel());
        PartAndSheet(s);
        Ok(s, "document.units", A(("unit", "IN")));
        Assert.Equal("in", s.Doc.DisplayLengthUnit);
        Assert.True(Texts(s).Contains("2.362"), "the drawing follows into inches");
        var r = s.Call("document.units", A(("unit", "furlong")));
        Assert.Equal(TarazedCad.Core.Ops.OpStatus.Cancelled, r);
        Assert.Equal("in", s.Doc.DisplayLengthUnit);
        Assert.True(s.Journal.Entries.Any(j => j.Operator == "report" && j.Message?.Contains("Unknown unit") == true), "and said");
    }
}
