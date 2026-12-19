using System.Globalization;
using System.Text;
using TarazedCad.Imaging;
using TarazedCad.Mathematics;

namespace TarazedCad.Step;

/// <summary>
/// Writes the entities of a STEP file (ISO 10303-21 text, AP214 schema) one after the other with consecutive ids
/// (#1, #2, ...). An entity can only refer to entities written before it, so everything is written bottom-up: points
/// before the curves through them, faces before their shell, parts before the assembly that uses them.
/// </summary>
public class StepEmitter
{
    private readonly TextWriter _w;
    private long _id;
    // One PRESENTATION_STYLE_ASSIGNMENT per distinct colour, shared by every STYLED_ITEM that uses it.
    private readonly Dictionary<ColorRgba, long> _styleCache = new();

    public StepEmitter(TextWriter w) { _w = w; }

    /// <summary>The 3D context (millimetres, radians, 1e-7 mm accuracy) every shape representation refers to.</summary>
    public long Context { get; private set; }
    /// <summary>PRODUCT_CONTEXT every PRODUCT refers to.</summary>
    public long ProductContext { get; private set; }
    /// <summary>PRODUCT_DEFINITION_CONTEXT every PRODUCT_DEFINITION refers to.</summary>
    public long DefinitionContext { get; private set; }

    /// <summary>Writes one entity ("#12 = TEXT;") and returns its id.</summary>
    public long Ent(string text)
    {
        long id = ++_id;
        _w.Write('#'); _w.Write(id); _w.Write(" = "); _w.Write(text); _w.Write(";\n");
        return id;
    }

    /// <summary>
    /// A Part 21 real: always with a decimal point ("1."), exponent as E-7 (no '+'); non-finite values become 0.
    /// </summary>
    public static string R(double v)
    {
        if (v == 0) return "0.";
        if (double.IsNaN(v) || double.IsInfinity(v)) return "0.";
        var s = v.ToString("R", CultureInfo.InvariantCulture);
        int e = s.IndexOfAny(new[] { 'E', 'e' });
        if (e < 0) return s.Contains('.') ? s : s + ".";
        var mant = s.Substring(0, e); var exp = s.Substring(e + 1);
        if (!mant.Contains('.')) mant += ".";
        if (exp.StartsWith('+')) exp = exp.Substring(1);
        return mant + "E" + exp;
    }

    /// <summary>
    /// A Part 21 string: quotes and backslashes doubled, non-ASCII
    /// and control characters as \X2\hhhh...\X0\ (UTF-16 code units).
    /// </summary>
    public static string Str(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "''";
        var sb = new StringBuilder("'");
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c == '\'') sb.Append("''");
            else if (c == '\\') sb.Append("\\\\");
            else if (c >= 32 && c < 127) sb.Append(c);
            else
            {
                int j = i;
                var hex = new StringBuilder();
                while (j < s.Length && (s[j] < 32 || s[j] >= 127)) { hex.Append(((int)s[j]).ToString("X4")); j++; }
                sb.Append("\\X2\\").Append(hex).Append("\\X0\\");
                i = j - 1;
            }
        }
        return sb.Append('\'').ToString();
    }

    /// <summary>A list of references: "#4,#5,#6".</summary>
    public static string Refs(IEnumerable<long> ids) => string.Join(",", ids.Select(i => "#" + i));

    public long Point(Vec3d p) => Ent($"CARTESIAN_POINT('',({R(p.X)},{R(p.Y)},{R(p.Z)}))");
    public long Dir(Vec3d d) => Ent($"DIRECTION('',({R(d.X)},{R(d.Y)},{R(d.Z)}))");
    /// <summary>AXIS2_PLACEMENT_3D: an origin, its Z direction and its X direction (Y is Z × X).</summary>
    public long Axis(Vec3d o, Vec3d z, Vec3d x) { long p = Point(o), zd = Dir(z), xd = Dir(x); return Ent($"AXIS2_PLACEMENT_3D('',#{p},#{zd},#{xd})"); }

    /// <summary>The file header and the contexts shared by everything that follows.</summary>
    public void Begin(string fileName, string? author, string? organization)
    {
        // Header: implementation level '2;1' and the AP214 schema
        // (AUTOMOTIVE_DESIGN with its ISO object identifier).
        _w.Write("ISO-10303-21;\nHEADER;\n");
        _w.Write("FILE_DESCRIPTION(('TarazedCad STEP export'),'2;1');\n");
        _w.Write($"FILE_NAME({Str(fileName)},'{DateTime.UtcNow:yyyy-MM-ddTHH:mm:ss}',({Str(author ?? "")}),({Str(organization ?? "")}),'TarazedCad.Step','TarazedCad','');\n");
        _w.Write("FILE_SCHEMA(('AUTOMOTIVE_DESIGN { 1 0 10303 214 1 1 1 1 }'));\nENDSEC;\nDATA;\n");

        // Shared context: application protocol, length unit mm, angles in radians,
        // solid angles in steradians, a 1e-7 mm distance uncertainty, and the 3D
        // GEOMETRIC_REPRESENTATION_CONTEXT used by every shape representation.
        var appCtx = Ent("APPLICATION_CONTEXT('core data for automotive mechanical design processes')");
        Ent($"APPLICATION_PROTOCOL_DEFINITION('international standard','automotive_design',2000,#{appCtx})");
        var lu = Ent("( LENGTH_UNIT() NAMED_UNIT(*) SI_UNIT(.MILLI.,.METRE.) )");
        var au = Ent("( NAMED_UNIT(*) PLANE_ANGLE_UNIT() SI_UNIT($,.RADIAN.) )");
        var su = Ent("( NAMED_UNIT(*) SI_UNIT($,.STERADIAN.) SOLID_ANGLE_UNIT() )");
        var unc = Ent($"UNCERTAINTY_MEASURE_WITH_UNIT(LENGTH_MEASURE(1.E-07),#{lu},'distance_accuracy_value','confusion accuracy')");
        Context = Ent($"( GEOMETRIC_REPRESENTATION_CONTEXT(3) GLOBAL_UNCERTAINTY_ASSIGNED_CONTEXT((#{unc})) GLOBAL_UNIT_ASSIGNED_CONTEXT((#{lu},#{au},#{su})) REPRESENTATION_CONTEXT('Context #1','3D Context with UNIT and UNCERTAINTY') )");
        ProductContext = Ent($"PRODUCT_CONTEXT('',#{appCtx},'mechanical')");
        DefinitionContext = Ent($"PRODUCT_DEFINITION_CONTEXT('part definition',#{appCtx},'design')");
    }

    public void End() => _w.Write("ENDSEC;\nEND-ISO-10303-21;\n");

    /// <summary>
    /// Presentation style for a linear colour, written as an sRGB COLOUR_RGB. Opaque: SURFACE_STYLE_FILL_AREA →
    /// FILL_AREA_STYLE → FILL_AREA_STYLE_COLOUR; translucent: SURFACE_STYLE_RENDERING_WITH_PROPERTIES with
    /// SURFACE_STYLE_TRANSPARENT(1 - alpha). Both sides of the surface are styled.
    /// </summary>
    public long StyleFor(ColorRgba c)
    {
        if (_styleCache.TryGetValue(c, out var id)) return id;
        var (r, g, b, a) = (ColorRgba.LinearToSrgb(c.R), ColorRgba.LinearToSrgb(c.G), ColorRgba.LinearToSrgb(c.B), c.A);
        long col = Ent($"COLOUR_RGB('',{R(r)},{R(g)},{R(b)})");
        long side;
        if (a < 0.999f)
        {
            long tr = Ent($"SURFACE_STYLE_TRANSPARENT({R(1 - a)})");
            long rend = Ent($"SURFACE_STYLE_RENDERING_WITH_PROPERTIES(.NORMAL_SHADING.,#{col},(#{tr}))");
            side = Ent($"SURFACE_SIDE_STYLE('',(#{rend}))");
        }
        else
        {
            long fc = Ent($"FILL_AREA_STYLE_COLOUR('',#{col})");
            long fa = Ent($"FILL_AREA_STYLE('',(#{fc}))");
            long sfa = Ent($"SURFACE_STYLE_FILL_AREA(#{fa})");
            side = Ent($"SURFACE_SIDE_STYLE('',(#{sfa}))");
        }
        long usage = Ent($"SURFACE_STYLE_USAGE(.BOTH.,#{side})");
        id = Ent($"PRESENTATION_STYLE_ASSIGNMENT((#{usage}))");
        _styleCache[c] = id;
        return id;
    }

    /// <summary>
    /// The chain every product needs: PRODUCT → PRODUCT_DEFINITION_FORMATION → PRODUCT_DEFINITION →
    /// PRODUCT_DEFINITION_SHAPE. <paramref name="category"/> is 'part' or 'assembly'.
    /// </summary>
    public (long Definition, long Shape) Product(string name, string category)
    {
        long prod = Ent($"PRODUCT({Str(name)},{Str(name)},'',(#{ProductContext}))");
        Ent($"PRODUCT_RELATED_PRODUCT_CATEGORY('{category}',$,(#{prod}))");
        long pdf = Ent($"PRODUCT_DEFINITION_FORMATION('','',#{prod})");
        long pd = Ent($"PRODUCT_DEFINITION('design','',#{pdf},#{DefinitionContext})");
        long pds = Ent($"PRODUCT_DEFINITION_SHAPE('','',#{pd})");
        return (pd, pds);
    }
}
