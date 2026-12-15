// JSON plumbing for the parametric model: camelCase properties, null omission
// for optional fields, and converters for the tagged unions the TS model uses.

using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace BkCad.Parametric.Model;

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
        Param p => p.IsExpr ? JsonValue.Create(p.Text) : JsonValue.Create(p.Number),
        _ => throw new JsonException($"ToNode: unsupported {value.GetType().Name}"),
    };
}

// ---- Param ----

public sealed class ParamJsonConverter : JsonConverter<Param>
{
    public override Param Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.Number: return new Param(reader.GetDouble());
            case JsonTokenType.String: return new Param(reader.GetString()!);
            default: throw new JsonException("Param must be a number or string");
        }
    }

    public override void Write(Utf8JsonWriter writer, Param value, JsonSerializerOptions options)
    {
        if (value.IsExpr) writer.WriteStringValue(value.Text);
        else writer.WriteNumberValue(value.Number);
    }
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
            "sketch" => typeof(SketchFeature),
            "extrude" => typeof(ExtrudeFeature),
            "revolve" => typeof(RevolveFeature),
            "fillet" => typeof(FilletFeature),
            "chamfer" => typeof(ChamferFeature),
            "shell" => typeof(ShellFeature),
            "hole" => typeof(HoleFeature),
            "linearPattern" => typeof(LinearPatternFeature),
            "circularPattern" => typeof(CircularPatternFeature),
            "mirror" => typeof(MirrorFeature),
            "plane" => typeof(PlaneFeature),
            "loft" => typeof(LoftFeature),
            "sweep" => typeof(SweepFeature),
            "draft" => typeof(DraftFeature),
            "import" => typeof(ImportFeature),
            "surfaceExtrude" => typeof(SurfaceExtrudeFeature),
            "surfaceRevolve" => typeof(SurfaceRevolveFeature),
            "surfaceSweep" => typeof(SurfaceSweepFeature),
            "surfaceLoft" => typeof(SurfaceLoftFeature),
            "surfacePlanar" => typeof(SurfacePlanarFeature),
            "surfaceOffset" => typeof(SurfaceOffsetFeature),
            "surfaceFill" => typeof(SurfaceFillFeature),
            "surfaceTrim" => typeof(SurfaceTrimFeature),
            "surfaceExtend" => typeof(SurfaceExtendFeature),
            "surfaceKnit" => typeof(SurfaceKnitFeature),
            "thicken" => typeof(ThickenFeature),
            "surfaceCut" => typeof(SurfaceCutFeature),
            "deleteFace" => typeof(DeleteFaceFeature),
            "baseFlange" => typeof(BaseFlangeFeature),
            "edgeFlange" => typeof(EdgeFlangeFeature),
            "sketchedBend" => typeof(SketchedBendFeature),
            "hem" => typeof(HemFeature),
            "structuralMember" => typeof(StructuralMemberFeature),
            "trimExtend" => typeof(TrimExtendFeature),
            "endCap" => typeof(EndCapFeature),
            "gusset" => typeof(GussetFeature),
            "weldBead" => typeof(WeldBeadFeature),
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

// ---- Sketch entities ----

public sealed class SkEntityJsonConverter : JsonConverter<SkEntity>
{
    public override bool CanConvert(Type typeToConvert) => typeToConvert == typeof(SkEntity);

    public override SkEntity Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var doc = JsonDocument.ParseValue(ref reader);
        var root = doc.RootElement;
        var t = root.TryGetProperty("t", out var tp) && tp.ValueKind == JsonValueKind.String ? tp.GetString() : null;
        Type concrete = t switch
        {
            "point" => typeof(SkPoint),
            "line" => typeof(SkLine),
            "circle" => typeof(SkCircle),
            "arc" => typeof(SkArc),
            "spline" => typeof(SkSpline),
            _ => throw new JsonException($"Unknown sketch entity type: {t}"),
        };
        return (SkEntity)root.Deserialize(concrete, options)!;
    }

    public override void Write(Utf8JsonWriter writer, SkEntity value, JsonSerializerOptions options)
    {
        var node = (JsonObject)JsonSerializer.SerializeToNode(value, value.GetType(), options)!;
        var ordered = new JsonObject { ["t"] = JsonValue.Create(value.T) };
        foreach (var kv in node.ToList())
        {
            if (kv.Key == "t") continue;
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
            "plane" or "base" => new PlaneRef { Kind = "base", Plane = Cam.ParseEnum<BasePlane>(root.GetProperty("plane").GetString()) },
            "feature" => new PlaneRef { Kind = "feature", Id = root.GetProperty("id").GetString() },
            "face" => new PlaneRef
            {
                Kind = "face",
                Face = root.GetProperty("face").Deserialize<FaceRef>(options),
                X = root.TryGetProperty("x", out var x) && x.ValueKind == JsonValueKind.Array ? x.Deserialize<Vec3>(options) : null,
            },
            _ => new PlaneRef { Kind = kind ?? "base", Plane = root.TryGetProperty("plane", out var pl) && pl.ValueKind == JsonValueKind.String ? Cam.ParseEnum<BasePlane>(pl.GetString()) : BasePlane.front },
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
        else if (value.Kind == "feature")
        {
            writer.WriteString("kind", "feature");
            writer.WriteString("id", value.Id);
        }
        else
        {
            writer.WriteString("kind", "base");
            writer.WriteString("plane", JsonUtil.EnumName(value.Plane));
        }
        writer.WriteEndObject();
    }
}

public sealed class AxisRefJsonConverter : JsonConverter<AxisRef>
{
    public override bool CanConvert(Type typeToConvert) => typeToConvert == typeof(AxisRef);

    public override AxisRef Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var doc = JsonDocument.ParseValue(ref reader);
        var root = doc.RootElement;
        var kind = root.TryGetProperty("kind", out var k) ? k.GetString() : "base";
        return kind switch
        {
            "edge" => new AxisRef { Kind = "edge", Edge = JsonUtil.ParseEdgeRef(root.GetProperty("edge").Deserialize<JsonObject>()!) },
            "face" => new AxisRef { Kind = "face", Face = JsonUtil.ParseFaceRef(root.GetProperty("face").Deserialize<JsonObject>()!) },
            "sketchLine" => new AxisRef { Kind = "sketchLine", Sketch = root.GetProperty("sketch").GetString(), Entity = root.GetProperty("entity").GetString() },
            _ => new AxisRef
            {
                Kind = "base",
                Axis = root.TryGetProperty("axis", out var a) && a.ValueKind == JsonValueKind.String ? a.GetString()! : "x",
            },
        };
    }

    public override void Write(Utf8JsonWriter writer, AxisRef value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WriteString("kind", value.Kind);
        switch (value.Kind)
        {
            case "edge":
                writer.WritePropertyName("edge");
                JsonSerializer.Serialize(writer, value.Edge, options);
                break;
            case "face":
                writer.WritePropertyName("face");
                JsonSerializer.Serialize(writer, value.Face, options);
                break;
            case "sketchLine":
                writer.WriteString("sketch", value.Sketch);
                writer.WriteString("entity", value.Entity);
                break;
            default:
                writer.WriteString("axis", value.Axis);
                break;
        }
        writer.WriteEndObject();
    }
}

public sealed class ExtRefJsonConverter : JsonConverter<ExtRef>
{
    public override bool CanConvert(Type typeToConvert) => typeToConvert == typeof(ExtRef);

    public override ExtRef Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var doc = JsonDocument.ParseValue(ref reader);
        var root = doc.RootElement;
        var kind = root.TryGetProperty("kind", out var k) ? k.GetString() : "edge";
        if (kind == "vertex")
        {
            var edges = new List<EdgeRef>();
            if (root.TryGetProperty("edges", out var ea) && ea.ValueKind == JsonValueKind.Array)
                foreach (var e in ea.EnumerateArray())
                    edges.Add(JsonUtil.ParseEdgeRef(e.Deserialize<JsonObject>()!));
            return new ExtRef { Kind = "vertex", Edges = edges, P = root.TryGetProperty("p", out var p) && p.ValueKind == JsonValueKind.Array ? p.Deserialize<Vec3>(options) : Vec3.Zero };
        }
        return new ExtRef { Kind = "edge", Edge = JsonUtil.ParseEdgeRef(root.GetProperty("edge").Deserialize<JsonObject>()!) };
    }

    public override void Write(Utf8JsonWriter writer, ExtRef value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WriteString("kind", value.Kind);
        if (value.Kind == "vertex")
        {
            writer.WritePropertyName("edges");
            JsonSerializer.Serialize(writer, value.Edges, options);
            writer.WritePropertyName("p");
            Vec.WriteArray(writer, value.P);
        }
        else
        {
            writer.WritePropertyName("edge");
            JsonSerializer.Serialize(writer, value.Edge, options);
        }
        writer.WriteEndObject();
    }
}

public sealed class TrimToolJsonConverter : JsonConverter<TrimTool>
{
    public override bool CanConvert(Type typeToConvert) => typeToConvert == typeof(TrimTool);

    public override TrimTool Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var doc = JsonDocument.ParseValue(ref reader);
        var root = doc.RootElement;
        var kind = root.TryGetProperty("kind", out var k) ? k.GetString() : "sketch";
        return kind switch
        {
            "plane" => new TrimTool { Kind = "plane", Plane = root.GetProperty("plane").Deserialize<PlaneRef>(options) },
            "surface" => new TrimTool { Kind = "surface", Face = JsonUtil.ParseFaceRef(root.GetProperty("face").Deserialize<JsonObject>()!) },
            _ => new TrimTool { Kind = "sketch", Sketch = root.TryGetProperty("sketch", out var s) ? s.GetString() : null },
        };
    }

    public override void Write(Utf8JsonWriter writer, TrimTool value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WriteString("kind", value.Kind);
        switch (value.Kind)
        {
            case "plane":
                writer.WritePropertyName("plane");
                JsonSerializer.Serialize(writer, value.Plane, options);
                break;
            case "surface":
                writer.WritePropertyName("face");
                JsonSerializer.Serialize(writer, value.Face, options);
                break;
            default:
                writer.WriteString("sketch", value.Sketch);
                break;
        }
        writer.WriteEndObject();
    }
}

// ---- Cam operations ----

public sealed class CamOperationJsonConverter : JsonConverter<CamOperation>
{
    public override bool CanConvert(Type typeToConvert) => typeToConvert == typeof(CamOperation);

    public override CamOperation Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var doc = JsonDocument.ParseValue(ref reader);
        var root = doc.RootElement;
        var t = root.TryGetProperty("type", out var tp) && tp.ValueKind == JsonValueKind.String ? tp.GetString() : null;
        Type concrete = t switch
        {
            "face" => typeof(FaceOp),
            "contour" => typeof(ContourOp),
            "pocket" => typeof(PocketOp),
            "drill" => typeof(DrillOp),
            "bore" => typeof(BoreOp),
            "rough" => typeof(RoughOp),
            "parallel" => typeof(ParallelOp),
            "waterline" => typeof(WaterlineOp),
            _ => throw new JsonException($"Unknown CAM operation type: {t}"),
        };
        return (CamOperation)root.Deserialize(concrete, options)!;
    }

    public override void Write(Utf8JsonWriter writer, CamOperation value, JsonSerializerOptions options)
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

// ---- Fea loads ----

public sealed class FeaLoadJsonConverter : JsonConverter<FeaLoad>
{
    public override bool CanConvert(Type typeToConvert) => typeToConvert == typeof(FeaLoad);

    public override FeaLoad Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var doc = JsonDocument.ParseValue(ref reader);
        var root = doc.RootElement;
        var t = root.TryGetProperty("type", out var tp) && tp.ValueKind == JsonValueKind.String ? tp.GetString() : null;
        Type concrete = t switch
        {
            "force" => typeof(FeaForce),
            "pressure" => typeof(FeaPressure),
            "gravity" => typeof(FeaGravity),
            _ => throw new JsonException($"Unknown load type: {t}"),
        };
        return (FeaLoad)root.Deserialize(concrete, options)!;
    }

    public override void Write(Utf8JsonWriter writer, FeaLoad value, JsonSerializerOptions options)
    {
        var node = (JsonObject)JsonSerializer.SerializeToNode(value, value.GetType(), options)!;
        var ordered = new JsonObject { ["type"] = JsonValue.Create(value.LoadType) };
        foreach (var kv in node.ToList())
        {
            if (kv.Key == "type") continue;
            node.Remove(kv.Key);
            ordered[kv.Key] = kv.Value;
        }
        ordered.WriteTo(writer, options);
    }
}

// ---- Drawing annotations ----

public sealed class DrawingAnnotationJsonConverter : JsonConverter<DrawingAnnotation>
{
    public override bool CanConvert(Type typeToConvert) => typeToConvert == typeof(DrawingAnnotation);

    public static string TypeName(DrawingAnnotation a) => a switch
    {
        DrawingDimension => "dimension",
        DrawingNote => "note",
        DrawingCenterMark => "centerMark",
        DrawingCenterline => "centerline",
        DrawingHoleCallout => "holeCallout",
        DrawingBalloon => "balloon",
        DrawingBom => "bom",
        DrawingCutList => "cutList",
        _ => throw new JsonException("unknown annotation"),
    };

    public override DrawingAnnotation Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var doc = JsonDocument.ParseValue(ref reader);
        var root = doc.RootElement;
        var t = root.TryGetProperty("type", out var tp) && tp.ValueKind == JsonValueKind.String ? tp.GetString() : null;
        Type concrete = t switch
        {
            "dimension" => typeof(DrawingDimension),
            "note" => typeof(DrawingNote),
            "centerMark" => typeof(DrawingCenterMark),
            "centerline" => typeof(DrawingCenterline),
            "holeCallout" => typeof(DrawingHoleCallout),
            "balloon" => typeof(DrawingBalloon),
            "bom" => typeof(DrawingBom),
            "cutList" => typeof(DrawingCutList),
            _ => throw new JsonException($"Unknown drawing annotation type: {t}"),
        };
        return (DrawingAnnotation)root.Deserialize(concrete, options)!;
    }

    public override void Write(Utf8JsonWriter writer, DrawingAnnotation value, JsonSerializerOptions options)
    {
        var node = (JsonObject)JsonSerializer.SerializeToNode(value, value.GetType(), options)!;
        var ordered = new JsonObject { ["type"] = JsonValue.Create(TypeName(value)) };
        foreach (var kv in node.ToList())
        {
            if (kv.Key == "type") continue;
            node.Remove(kv.Key);
            ordered[kv.Key] = kv.Value;
        }
        ordered.WriteTo(writer, options);
    }
}

// ---- Mate refs ----

public sealed class MateRefJsonConverter : JsonConverter<MateRef>
{
    public override bool CanConvert(Type typeToConvert) => typeToConvert == typeof(MateRef);

    public override MateRef Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var doc = JsonDocument.ParseValue(ref reader);
        var root = doc.RootElement;
        if (root.TryGetProperty("plane", out var pl) && pl.ValueKind == JsonValueKind.String)
            return new MateRef { Kind = "plane", Plane = Cam.ParseEnum<BasePlane>(pl.GetString()) };
        var m = new MateRef { Kind = "comp", Comp = root.TryGetProperty("comp", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null };
        if (root.TryGetProperty("face", out var f) && f.ValueKind == JsonValueKind.Object) m.Face = JsonUtil.ParseFaceRef(f.Deserialize<JsonObject>()!);
        else if (root.TryGetProperty("edge", out var e) && e.ValueKind == JsonValueKind.Object) m.Edge = JsonUtil.ParseEdgeRef(e.Deserialize<JsonObject>()!);
        else if (root.TryGetProperty("point", out var p) && p.ValueKind == JsonValueKind.Array) m.Point = p.Deserialize<Vec3>(options);
        return m;
    }

    public override void Write(Utf8JsonWriter writer, MateRef value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        if (value.Kind == "plane")
        {
            writer.WriteString("plane", JsonUtil.EnumName(value.Plane));
        }
        else
        {
            writer.WriteString("comp", value.Comp);
            if (value.Face is not null)
            {
                writer.WritePropertyName("face");
                JsonSerializer.Serialize(writer, value.Face, options);
            }
            else if (value.Edge is not null)
            {
                writer.WritePropertyName("edge");
                JsonSerializer.Serialize(writer, value.Edge, options);
            }
            else if (value.Point is { } point)
            {
                writer.WritePropertyName("point");
                Vec.WriteArray(writer, point);
            }
        }
        writer.WriteEndObject();
    }
}

// ---- Options ----

public static class ParametricJson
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
        o.Converters.Add(new ParamJsonConverter());
        o.Converters.Add(new Vec2JsonConverter());
        o.Converters.Add(new Vec3JsonConverter());
        o.Converters.Add(new QuatJsonConverter());
        o.Converters.Add(new JsonStringEnumConverter<UnitSystem>());
        o.Converters.Add(new JsonStringEnumConverter<FeatureType>(JsonNamingPolicy.CamelCase));
        o.Converters.Add(new FeatureJsonConverter());
        o.Converters.Add(new SkEntityJsonConverter());
        o.Converters.Add(new PlaneRefJsonConverter());
        o.Converters.Add(new AxisRefJsonConverter());
        o.Converters.Add(new ExtRefJsonConverter());
        o.Converters.Add(new TrimToolJsonConverter());
        o.Converters.Add(new CamOperationJsonConverter());
        o.Converters.Add(new FeaLoadJsonConverter());
        o.Converters.Add(new DrawingAnnotationJsonConverter());
        o.Converters.Add(new MateRefJsonConverter());
        return o;
    }

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);
    public static T Deserialize<T>(string json) => JsonSerializer.Deserialize<T>(json, Options)!;
    public static T Deserialize<T>(JsonNode node) => node.Deserialize<T>(Options)!;
}
