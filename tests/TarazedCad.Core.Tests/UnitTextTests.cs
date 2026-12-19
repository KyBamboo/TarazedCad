using TarazedCad.Core.Eval;
using TarazedCad.Core.Expressions;
using TarazedCad.Core.Session;
using TarazedCad.Testing;

/// <summary>
/// Inch (or other non-mm) designs: plain values are shown in the display unit, a bare number typed into a length box
/// means the display unit and is stored with it, and switching units never changes a stored value.
/// </summary>
public static class UnitTextTests
{
    [Test]
    public static void PlainValuesAreShownInTheDisplayUnit()
    {
        Assert.Equal("0.7874 in", UnitText.LengthForDisplay("20 mm", "in"));
        Assert.Equal("0.7874 in", UnitText.LengthForDisplay("20", "in"), "a bare stored number has always meant mm");
        Assert.Equal("1 in", UnitText.LengthForDisplay("1 in", "in"));
        Assert.Equal("25.4 mm", UnitText.LengthForDisplay("1 in", "mm"));
        Assert.Equal("2.54 cm", UnitText.LengthForDisplay("1 in", "cm"));
        Assert.Equal("d1 * 2", UnitText.LengthForDisplay("d1 * 2", "in"), "formulas are shown as written");
        Assert.Equal("10 in + 3 mm", UnitText.LengthForDisplay("10 in + 3 mm", "in"));
        Assert.True(UnitText.IsPlainValue("0.5in") && UnitText.IsPlainValue(" 12 ") && !UnitText.IsPlainValue("d1*2"));
    }

    [Test]
    public static void BareNumbersTypedMeanTheDisplayUnit()
    {
        using var s = new CadSession(KernelFactory.CreateMeshKernel());
        var table = ParameterTable.Build(s.Doc);
        Assert.Equal("2 in", UnitText.LengthFromInput("2", "in", table.EvaluateQuantity));
        Assert.Equal(".5 in", UnitText.LengthFromInput(".5", "in", table.EvaluateQuantity));
        Assert.Equal("2 mm", UnitText.LengthFromInput("2 mm", "in", table.EvaluateQuantity), "units typed are kept");
        Assert.Equal("5 in", UnitText.LengthFromInput("2 + 3", "in", table.EvaluateQuantity), "unit-free arithmetic");
        Assert.Equal("2", UnitText.LengthFromInput("2", "mm", table.EvaluateQuantity), "mm designs: bare already means mm");
        Assert.Equal("1 in + 2", UnitText.LengthFromInput("1 in + 2", "in", table.EvaluateQuantity), "text with units is stored as typed");
        Assert.Near(50.8, table.Evaluate(UnitText.LengthFromInput("2", "in", table.EvaluateQuantity), TarazedCad.Util.UnitKind.Length), 1e-12);
    }

    [Test]
    public static void SwitchingUnitsNeverMovesGeometry()
    {
        using var s = new CadSession(KernelFactory.CreateMeshKernel());
        Kernels.Ok(s.Call("feature.box", new Dictionary<string, object?> { ["length"] = "20 mm", ["width"] = "10 mm", ["height"] = "5 mm" }), s);
        var before = s.Kernel.MassProperties(s.State.Bodies.Single().Shape!).Volume;
        s.Doc.DisplayLengthUnit = "in";
        s.Recompute();
        Assert.Near(before, s.Kernel.MassProperties(s.State.Bodies.Single().Shape!).Volume, 1e-9);
        var box = s.Doc.Features.OfType<TarazedCad.Core.Features.BoxFeature>().Single();
        Assert.Equal("20 mm", box.Length.Text, "the stored text is untouched");
        Assert.Equal("0.7874 in", UnitText.LengthForDisplay(box.Length.Text, "in"), "but it is shown in inches");
    }

    /// <summary>
    /// A length where it must be read for what it is (the radius of a picked edge or face): the usual decimals where
    /// they say all of it, six where they do not. A circle drawn by hand 50.49933807 in radius read "50.499 mm".
    /// </summary>
    [Test]
    public static void ALengthInFullWhereTheUsualDecimalsWouldHideSome()
    {
        Assert.Equal("50.5 mm", UnitText.FormatExact(50.5, "mm"));
        Assert.Equal("50.499 mm", UnitText.FormatExact(50.499, "mm"));
        Assert.Equal("50.499338 mm", UnitText.FormatExact(50.49933807295307, "mm"));
        Assert.Equal("50.499 mm", UnitText.FormatLength(50.49933807295307, "mm"), "as it reads elsewhere");
        Assert.Equal("1 in", UnitText.FormatExact(25.4, "in"));
        Assert.Equal("1.988163 in", UnitText.FormatExact(50.49933807295307, "in"));
        // (What a sum of binary fractions leaves in the last digits does not count as more to show.)
        Assert.Equal("0.3 mm", UnitText.FormatExact(0.1 + 0.2, "mm"));
    }
}
