using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using TarazedCad.Core.Features;
using TarazedCad.Geometry;
using TarazedCad.Imaging;
using TarazedCad.Mathematics;
using TarazedCad.Sketching;

namespace TarazedCad.Core.Serialization;

/// <summary>JSON configuration shared by files, undo snapshots, history and the journal.</summary>
public static class Json
{
    private static JsonSerializerOptions? _options;
    private static JsonSerializerOptions? _compact;
    private static readonly object Gate = new();

    /// <summary>Pretty options (files).</summary>
    public static JsonSerializerOptions Options { get { lock (Gate) return _options ??= Build(indented: true); } }
    /// <summary>Compact options (undo, hashing).</summary>
    public static JsonSerializerOptions Compact { get { lock (Gate) return _compact ??= Build(indented: false); } }

    /// <summary>Called when feature types are registered at runtime (add-ons) so polymorphism metadata is rebuilt.</summary>
    public static void InvalidateTypeInfo() { lock (Gate) { _options = null; _compact = null; } }

    private static JsonSerializerOptions Build(bool indented)
    {
        var o = new JsonSerializerOptions
        {
            WriteIndented = indented,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            PropertyNameCaseInsensitive = true,
            IncludeFields = false,
            NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
            TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { AddFeaturePolymorphism } },
        };
        o.Converters.Add(new JsonStringEnumConverter());
        o.Converters.Add(new Vec2dConverter());
        o.Converters.Add(new Vec3dConverter());
        o.Converters.Add(new Mat4dConverter());
        o.Converters.Add(new Frame3dConverter());
        o.Converters.Add(new Axis3dConverter());
        o.Converters.Add(new ColorConverter());
        o.Converters.Add(new TopoRefConverter());
        o.Converters.Add(new SketchModelConverter());
        return o;
    }

    private static void AddFeaturePolymorphism(JsonTypeInfo ti)
    {
        if (ti.Type != typeof(Feature)) return;
        ti.PolymorphismOptions = new JsonPolymorphismOptions
        {
            TypeDiscriminatorPropertyName = "$type",
            IgnoreUnrecognizedTypeDiscriminators = false,
            UnknownDerivedTypeHandling = JsonUnknownDerivedTypeHandling.FailSerialization,
        };
        foreach (var (type, id) in FeatureRegistry.Discriminators())
            ti.PolymorphismOptions.DerivedTypes.Add(new JsonDerivedType(type, id));
    }

    public static string Serialize<T>(T value, bool compact = false) => JsonSerializer.Serialize(value, compact ? Compact : Options);
    public static T Deserialize<T>(string json) => JsonSerializer.Deserialize<T>(json, Options) ?? throw new JsonException("Unexpected null.");

    /// <summary>Stable content hash (hex) of a value's compact JSON.</summary>
    public static string Hash(object value)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value, value.GetType(), Compact);
        return Convert.ToHexString(SHA256.HashData(bytes))[..32];
    }

    public static string HashText(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..32];
}

internal sealed class Vec2dConverter : JsonConverter<Vec2d>
{
    public override Vec2d Read(ref Utf8JsonReader r, Type t, JsonSerializerOptions o)
    {
        var a = ReadArray(ref r, 2);
        return new Vec2d(a[0], a[1]);
    }
    public override void Write(Utf8JsonWriter w, Vec2d v, JsonSerializerOptions o) { w.WriteStartArray(); w.WriteNumberValue(v.X); w.WriteNumberValue(v.Y); w.WriteEndArray(); }

    internal static double[] ReadArray(ref Utf8JsonReader r, int n)
    {
        if (r.TokenType == JsonTokenType.StartObject)
        {
            // Accept {"x":..,"y":..,"z":..} too.
            var vals = new double[n];
            while (r.Read() && r.TokenType != JsonTokenType.EndObject)
            {
                var name = r.GetString()!.ToLowerInvariant(); r.Read();
                var idx = name switch { "x" => 0, "y" => 1, "z" => 2, "w" => 3, _ => -1 };
                if (idx >= 0 && idx < n) vals[idx] = r.GetDouble(); else r.Skip();
            }
            return vals;
        }
        if (r.TokenType != JsonTokenType.StartArray) throw new JsonException("Expected vector array.");
        var list = new List<double>(n);
        while (r.Read() && r.TokenType != JsonTokenType.EndArray) list.Add(r.GetDouble());
        if (list.Count < n) throw new JsonException($"Expected {n} components.");
        return list.ToArray();
    }
}

internal sealed class Vec3dConverter : JsonConverter<Vec3d>
{
    public override Vec3d Read(ref Utf8JsonReader r, Type t, JsonSerializerOptions o) { var a = Vec2dConverter.ReadArray(ref r, 3); return new Vec3d(a[0], a[1], a[2]); }
    public override void Write(Utf8JsonWriter w, Vec3d v, JsonSerializerOptions o) { w.WriteStartArray(); w.WriteNumberValue(v.X); w.WriteNumberValue(v.Y); w.WriteNumberValue(v.Z); w.WriteEndArray(); }
}

internal sealed class Mat4dConverter : JsonConverter<Mat4d>
{
    public override Mat4d Read(ref Utf8JsonReader r, Type t, JsonSerializerOptions o) => Mat4d.FromRowMajor(Vec2dConverter.ReadArray(ref r, 16));
    public override void Write(Utf8JsonWriter w, Mat4d m, JsonSerializerOptions o)
    {
        w.WriteStartArray();
        foreach (var d in m.ToRowMajor()) w.WriteNumberValue(d);
        w.WriteEndArray();
    }
}

internal sealed class Frame3dConverter : JsonConverter<Frame3d>
{
    public override Frame3d Read(ref Utf8JsonReader r, Type t, JsonSerializerOptions o)
    {
        var a = Vec2dConverter.ReadArray(ref r, 9);
        return new Frame3d(new Vec3d(a[0], a[1], a[2]), new Vec3d(a[3], a[4], a[5]), new Vec3d(a[6], a[7], a[8]));
    }
    public override void Write(Utf8JsonWriter w, Frame3d f, JsonSerializerOptions o)
    {
        w.WriteStartArray();
        foreach (var v in new[] { f.Origin, f.XDir, f.YDir }) { w.WriteNumberValue(v.X); w.WriteNumberValue(v.Y); w.WriteNumberValue(v.Z); }
        w.WriteEndArray();
    }
}

internal sealed class Axis3dConverter : JsonConverter<Axis3d>
{
    public override Axis3d Read(ref Utf8JsonReader r, Type t, JsonSerializerOptions o)
    {
        var a = Vec2dConverter.ReadArray(ref r, 6);
        return new Axis3d(new Vec3d(a[0], a[1], a[2]), new Vec3d(a[3], a[4], a[5]));
    }
    public override void Write(Utf8JsonWriter w, Axis3d x, JsonSerializerOptions o)
    {
        w.WriteStartArray();
        foreach (var v in new[] { x.Origin, x.Direction }) { w.WriteNumberValue(v.X); w.WriteNumberValue(v.Y); w.WriteNumberValue(v.Z); }
        w.WriteEndArray();
    }
}

internal sealed class ColorConverter : JsonConverter<ColorRgba>
{
    public override ColorRgba Read(ref Utf8JsonReader r, Type t, JsonSerializerOptions o)
    {
        if (r.TokenType == JsonTokenType.String) return ColorRgba.FromHex(r.GetString()!);
        var a = Vec2dConverter.ReadArray(ref r, 3);
        return new ColorRgba((float)a[0], (float)a[1], (float)a[2], a.Length > 3 ? (float)a[3] : 1f);
    }
    public override void Write(Utf8JsonWriter w, ColorRgba c, JsonSerializerOptions o)
    {
        // Linear floats keep HDR/precision; hex would quantise.
        w.WriteStartArray(); w.WriteNumberValue(c.R); w.WriteNumberValue(c.G); w.WriteNumberValue(c.B); w.WriteNumberValue(c.A); w.WriteEndArray();
    }
}

internal sealed class TopoRefConverter : JsonConverter<TopoRef>
{
    public override TopoRef Read(ref Utf8JsonReader r, Type t, JsonSerializerOptions o)
    {
        var kind = TopoKind.Face; int index = -1; Vec3d hint = default, dir = default; string? named = null;
        if (r.TokenType != JsonTokenType.StartObject) throw new JsonException("Expected TopoRef object.");
        while (r.Read() && r.TokenType != JsonTokenType.EndObject)
        {
            var name = r.GetString(); r.Read();
            switch (name)
            {
                case "k": kind = Enum.Parse<TopoKind>(r.GetString()!); break;
                case "i": index = r.GetInt32(); break;
                case "h": { var a = Vec2dConverter.ReadArray(ref r, 3); hint = new Vec3d(a[0], a[1], a[2]); break; }
                case "d": { var a = Vec2dConverter.ReadArray(ref r, 3); dir = new Vec3d(a[0], a[1], a[2]); break; }
                case "n": named = r.GetString(); break;
                default: r.Skip(); break;
            }
        }
        return new TopoRef(kind, index, hint, dir) { Name = named };
    }

    public override void Write(Utf8JsonWriter w, TopoRef v, JsonSerializerOptions o)
    {
        w.WriteStartObject();
        w.WriteString("k", v.Kind.ToString());
        w.WriteNumber("i", v.Index);
        w.WritePropertyName("h"); w.WriteStartArray(); w.WriteNumberValue(v.Hint.X); w.WriteNumberValue(v.Hint.Y); w.WriteNumberValue(v.Hint.Z); w.WriteEndArray();
        w.WritePropertyName("d"); w.WriteStartArray(); w.WriteNumberValue(v.HintDir.X); w.WriteNumberValue(v.HintDir.Y); w.WriteNumberValue(v.HintDir.Z); w.WriteEndArray();
        // The face's or edge's name (v194), only when it has one: a design without names is written as before.
        if (v.Name != null) w.WriteString("n", v.Name);
        w.WriteEndObject();
    }
}

/// <summary>Embeds the sketcher's own JSON format verbatim, keeping the two subsystems decoupled.</summary>
internal sealed class SketchModelConverter : JsonConverter<SketchModel>
{
    public override SketchModel Read(ref Utf8JsonReader r, Type t, JsonSerializerOptions o)
    {
        using var doc = JsonDocument.ParseValue(ref r);
        return SketchModel.FromJson(doc.RootElement.GetRawText());
    }

    public override void Write(Utf8JsonWriter w, SketchModel value, JsonSerializerOptions o)
    {
        using var doc = JsonDocument.Parse(value.ToJson());
        doc.RootElement.WriteTo(w);
    }
}

public static class Fmt
{
    public static string Num(double v, int decimals = 3) => Math.Round(v, decimals).ToString("0." + new string('#', decimals), CultureInfo.InvariantCulture);
}
