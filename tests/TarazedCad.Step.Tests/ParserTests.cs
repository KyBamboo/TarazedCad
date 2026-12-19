using System.Text;
using TarazedCad.Step.Parsing;
using TarazedCad.Testing;

namespace TarazedCad.Step.Tests;

public static class ParserTests
{
    private static StepFile P(string data)
    {
        var text = "ISO-10303-21;\nHEADER;\nFILE_DESCRIPTION(('d1','d2'),'2;1');\nFILE_NAME('n.stp','2024-01-02T03:04:05',('Me'),('Org'),'pp','sys','auth');\nFILE_SCHEMA(('AP214'));\nENDSEC;\nDATA;\n" + data + "\nENDSEC;\nEND-ISO-10303-21;\n";
        return StepParser.Parse(Encoding.UTF8.GetBytes(text));
    }

    [Test]
    public static void Header()
    {
        var f = P("");
        var fn = f.HeaderArgs("FILE_NAME");
        Assert.NotNull(fn);
        Assert.Equal("n.stp", fn![0].AsString());
        Assert.Equal("Me", fn[2].AsList()[0].AsString());
        Assert.Equal("AP214", f.HeaderArgs("FILE_SCHEMA")![0].AsList()[0].AsString());
    }

    [Test]
    public static void ScalarsAndRefs()
    {
        var f = P("#1 = CARTESIAN_POINT('p',(1.5E1,-2.,0.25E-1));\n#2=FOO(#1,$,*,.T.,.UNSPECIFIED.,42,-7,1.E3);");
        var e = f.Get(1)!;
        Assert.True(e.Is("CARTESIAN_POINT"));
        Assert.Equal("p", e.Args[0].AsString());
        var c = e.Args[1].AsList();
        Assert.Near(15, c[0].AsDouble(), 1e-12);
        Assert.Near(-2, c[1].AsDouble(), 1e-12);
        Assert.Near(0.025, c[2].AsDouble(), 1e-12);
        var g = f.Get(2)!;
        Assert.True(g.Args[0].IsRef); Assert.Equal(1L, g.Args[0].RefId);
        Assert.True(g.Args[1].IsMissing); Assert.True(g.Args[2].IsMissing);
        Assert.True(g.Args[3].AsBool(false));
        Assert.Equal("UNSPECIFIED", g.Args[4].AsEnum());
        Assert.Equal(42L, g.Args[5].AsLong());
        Assert.Equal(-7L, g.Args[6].AsLong());
        Assert.Near(1000, g.Args[7].AsDouble(), 1e-9);
    }

    [Test]
    public static void StringsAndEscapes()
    {
        var f = P("#1 = PRODUCT('it''s; a (test)','\\X2\\00E400F6\\X0\\ \\\\ x','');\n/* comment ; */ #2 = BAR('after');");
        var e = f.Get(1)!;
        Assert.Equal("it's; a (test)", e.Args[0].AsString());
        Assert.Equal("äö \\ x", e.Args[1].AsString());
        Assert.Equal("after", f.Get(2)!.Args[0].AsString());
    }

    [Test]
    public static void TypedAndComplex()
    {
        var f = P("#1 = UNC(LENGTH_MEASURE(1.E-07),#2,'d','c');\n#2 = ( LENGTH_UNIT() NAMED_UNIT(*) SI_UNIT(.MILLI.,.METRE.) );");
        var t = f.Get(1)!.Args[0].AsTyped();
        Assert.NotNull(t);
        Assert.Equal("LENGTH_MEASURE", t!.Name);
        Assert.Near(1e-7, t.Value.AsDouble(), 1e-20);
        var c = f.Get(2)!;
        Assert.True(c.IsComplex);
        Assert.True(c.Is("SI_UNIT"));
        Assert.Equal("MILLI", c.PartArgs("SI_UNIT")![0].AsEnum());
    }

    [Test]
    public static void SparseIdsAndUnordered()
    {
        var f = P("#100000 = A(1);\n#5 = B(2);\n#77 = C(#100000);");
        Assert.Equal(3, f.Count);
        Assert.True(f.Get(5)!.Is("B"));
        Assert.True(f.Get(100000)!.Is("A"));
        Assert.True(f.Get(6) == null);
    }

    [Test]
    public static void ManyEntitiesParallel()
    {
        var sb = new StringBuilder();
        const int n = 200_000;
        for (int i = 1; i <= n; i++) sb.Append('#').Append(i).Append(" = CARTESIAN_POINT('',(").Append(i).Append(".5,").Append(-i).Append(".,0.));\n");
        var f = P(sb.ToString());
        Assert.Equal(n, f.Count);
        Assert.Near(777.5, f.Get(777)!.Args[1].AsList()[0].AsDouble(), 1e-12);
        Assert.Near(-n, f.Get(n)!.Args[1].AsList()[1].AsDouble(), 1e-12);
    }
}
