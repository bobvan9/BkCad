// JSON plumbing for the parametric model: camelCase properties, null omission
// for optional fields, and converters for the tagged unions the TS model uses.

using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace BkCad.ThreeD.Model;

public static class JsonUtil
{
    public static bool IsObj(JsonNode? v) => v is JsonObject;

    public static string? Str(JsonNode? v) => v is JsonValue jv && jv.GetValueKind() == JsonValueKind.String && jv.TryGetValue<string>(out var s) ? s : null;

    public static double? Number(JsonNode? v)
    {
        if (v is not JsonValue jv || jv.GetValueKind() != JsonValueKind.Number) return null;
        if (jv.TryGetValue<double>(out var d)) return d;
        if (jv.TryGetValue<int>(out var i)) return i;
        if (jv.TryGetValue<long>(out var l)) return l;
        if (jv.TryGetValue<float>(out var f)) return f;
        if (jv.TryGetValue<decimal>(out var m)) return (double)m;
        return jv.GetValue<double>();
    }

    public static bool? Bool(JsonNode? v) => v is JsonValue jv && jv.GetValueKind() is JsonValueKind.True or JsonValueKind.False && jv.TryGetValue<bool>(out var b) ? b : null;

    public static bool Truthy(JsonNode? v)
    {
        if (v is null) return false;
        if (v is JsonObject || v is JsonArray) return true;
        var jv = (JsonValue)v;
        return jv.GetValueKind() switch
        {
            JsonValueKind.Null or JsonValueKind.False => false,
            JsonValueKind.True => true,
            JsonValueKind.Number => Number(v) is double n && n != 0 && !double.IsNaN(n),
            JsonValueKind.String => jv.GetValue<string>().Length > 0,
            _ => true,
        };
    }

    public static string EnumName<T>(T e) where T : struct, Enum
    {
        var name = e.ToString();
        var field = typeof(T).GetField(name);
        var attr = field?.GetCustomAttribute<JsonStringEnumMemberNameAttribute>();
        return attr is null ? name : attr.Name;
    }

    public static T ParseEnum<T>(string? s) where T : struct, Enum
    {
        foreach (var name in Enum.GetNames<T>())
            if (EnumName(Enum.Parse<T>(name)) == s) return Enum.Parse<T>(name);
        return default;
    }

    public static FaceRef ParseFaceRef(JsonObject o)
    {
        var sigObj = o["sig"] as JsonObject ?? throw new JsonException("face ref has no sig");
        var face = new FaceRef
        {
            Name = Str(o["name"]) ?? "",
            Sig = new FaceSig
            {
                Type = Str(sigObj["type"]) ?? "",
                C = Vec3From(sigObj["c"]),
                N = sigObj["n"] is null ? null : Vec3From(sigObj["n"]),
                Area = Number(sigObj["area"]) ?? 0,
            },
        };
        return face;
    }

    public static EdgeRef ParseEdgeRef(JsonObject o)
    {
        var sigObj = o["sig"] as JsonObject ?? throw new JsonException("edge ref has no sig");
        return new EdgeRef
        {
            Name = Str(o["name"]) ?? "",
            Sig = new EdgeSig
            {
                Type = Str(sigObj["type"]) ?? "",
                M = Vec3From(sigObj["m"]),
                Len = Number(sigObj["len"]) ?? 0,
            },
        };
    }

    public static Vec3 Vec3From(JsonNode? v)
    {
        if (v is JsonArray a && a.Count >= 3) return new Vec3(Number(a[0]) ?? 0, Number(a[1]) ?? 0, Number(a[2]) ?? 0);
        return Vec3.Zero;
    }

    public static double[]? NumArray(JsonNode? v, int len)
    {
        if (v is not JsonArray a || a.Count != len) return null;
        var res = new double[len];
        for (var i = 0; i < len; i++)
        {
            if (Number(a[i]) is not { } n) return null;
            res[i] = n;
        }
        return res;
    }

    public static List<string> StrList(JsonNode? v)
    {
        var list = new List<string>();
        if (v is JsonArray a)
            foreach (var item in a)
                if (Str(item) is { } s) list.Add(s);
        return list;
    }

    public static JsonArray Arr(IEnumerable<object?> items)
    {
        var arr = new JsonArray();
        foreach (var it in items) arr.Add(ToNode(it));
        return arr;
    }

    public static JsonNode? ToNode(object? value) => value switch
    {
        null => null,
        Vec3 v => new JsonArray(v.X, v.Y, v.Z),
        Vec2 v => new JsonArray(v.X, v.Y),
        double d => JsonValue.Create(d),
        int i => JsonValue.Create(i),
        string s => JsonValue.Create(s),
        bool b => JsonValue.Create(b),
        _ => throw new JsonException($"ToNode: unsupported {value.GetType().Name}"),
    };
}

// ---- Feature ----

public sealed class FeatureJsonConverter : JsonConverter<Feature>
{
    public override bool CanConvert(Type typeToConvert) => typeToConvert == typeof(Feature);

    public override Feature Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var doc = JsonDocument.ParseValue(ref reader);
        var root = doc.RootElement;
        var t = root.TryGetProperty("type", out var tp) && tp.ValueKind == JsonValueKind.String ? tp.GetString() : null;
        Type concrete = t switch
        {
            "import" => typeof(ImportFeature),
            _ => throw new JsonException($"Unknown feature type: {t}"),
        };
        return (Feature)root.Deserialize(concrete, options)!;
    }

    public override void Write(Utf8JsonWriter writer, Feature value, JsonSerializerOptions options)
    {
        var node = (JsonObject)JsonSerializer.SerializeToNode(value, value.GetType(), options)!;
        var ordered = new JsonObject { ["type"] = JsonValue.Create(JsonUtil.EnumName(value.Type)) };
        foreach (var kv in node.ToList())
        {
            if (kv.Key == "type") continue;
            node.Remove(kv.Key);
            ordered[kv.Key] = kv.Value;
        }
        ordered.WriteTo(writer, options);
    }
}

// ---- Refs ----

public sealed class PlaneRefJsonConverter : JsonConverter<PlaneRef>
{
    public override bool CanConvert(Type typeToConvert) => typeToConvert == typeof(PlaneRef);

    public override PlaneRef Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var doc = JsonDocument.ParseValue(ref reader);
        var root = doc.RootElement;
        var kind = root.TryGetProperty("kind", out var k) ? k.GetString() : "base";
        return kind switch
        {
            "plane" or "base" => new PlaneRef { Kind = "base", Plane = JsonUtil.ParseEnum<BasePlane>(root.GetProperty("plane").GetString()) },
            "face" => new PlaneRef
            {
                Kind = "face",
                Face = root.GetProperty("face").Deserialize<FaceRef>(options),
                X = root.TryGetProperty("x", out var x) && x.ValueKind == JsonValueKind.Array ? x.Deserialize<Vec3>(options) : null,
            },
            _ => new PlaneRef { Kind = "base", Plane = root.TryGetProperty("plane", out var pl) && pl.ValueKind == JsonValueKind.String ? JsonUtil.ParseEnum<BasePlane>(pl.GetString()) : BasePlane.front },
        };
    }

    public override void Write(Utf8JsonWriter writer, PlaneRef value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        if (value.Kind == "face")
        {
            writer.WriteString("kind", "face");
            writer.WritePropertyName("face");
            JsonSerializer.Serialize(writer, value.Face, options);
            if (value.X is { } x)
            {
                writer.WritePropertyName("x");
                Vec.WriteArray(writer, x);
            }
        }
        else
        {
            writer.WriteString("kind", "base");
            writer.WriteString("plane", JsonUtil.EnumName(value.Plane));
        }
        writer.WriteEndObject();
    }
}

// ---- Options ----

public static class ThreeDJson
{
    public static readonly JsonSerializerOptions Options = CreateOptions();

    public static JsonSerializerOptions CreateOptions()
    {
        var o = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };
        o.Converters.Add(new Vec2JsonConverter());
        o.Converters.Add(new Vec3JsonConverter());
        o.Converters.Add(new QuatJsonConverter());
        o.Converters.Add(new JsonStringEnumConverter<UnitSystem>());
        o.Converters.Add(new JsonStringEnumConverter<FeatureType>(JsonNamingPolicy.CamelCase));
        o.Converters.Add(new FeatureJsonConverter());
        o.Converters.Add(new PlaneRefJsonConverter());
        return o;
    }

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);
    public static T Deserialize<T>(string json) => JsonSerializer.Deserialize<T>(json, Options)!;
    public static T Deserialize<T>(JsonNode node) => node.Deserialize<T>(Options)!;
}
