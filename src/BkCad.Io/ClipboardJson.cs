// Ported from reference/everything/src/cad/src/editor/commands/misc.js (AGPL-3.0-only).
//
// COPYCLIP also puts the objects on the system clipboard as text with the
// 'web-cad-clipboard:' prefix, and PASTECLIP reads the system clipboard
// first, so objects move between BkCad windows (and the browser app) like
// plain text does.

using System.Text.Json.Nodes;
using BkCad.Core;

namespace BkCad.Io;

public static class ClipboardJson
{
    public const string Prefix = "web-cad-clipboard:";

    public static string Encode(ClipboardData data) => Prefix + ToJson(data).ToJsonString();

    private static JsonObject ToJson(ClipboardData data)
    {
        var o = new JsonObject
        {
            ["base"] = new JsonObject { ["x"] = data.BaseX, ["y"] = data.BaseY },
        };
        o["entities"] = ArrayOf(data.Entities, DrawingJson.EntityToJson);
        o["blocks"] = ArrayOf(data.Blocks, DrawingJson.BlockToJson);
        o["layers"] = ArrayOf(data.Layers, DrawingJson.LayerToJson);
        o["linetypes"] = ArrayOf(data.Linetypes, DrawingJson.LinetypeToJson);
        o["textStyles"] = ArrayOf(data.TextStyles, DrawingJson.TextStyleToJson);
        o["dimStyles"] = ArrayOf(data.DimStyles, DrawingJson.DimStyleToJson);
        return o;
    }

    private static JsonArray ArrayOf<T>(List<T> list, Func<T, JsonObject> encode)
    {
        var arr = new JsonArray();
        foreach (var item in list) arr.Add(encode(item));
        return arr;
    }

    /// <summary>The payload a clipboard text holds, or null when it is not one (or is damaged).</summary>
    public static ClipboardData? Decode(string? text)
    {
        if (text == null || !text.StartsWith(Prefix, StringComparison.Ordinal)) return null;
        try
        {
            if (JsonNode.Parse(text[Prefix.Length..]) is not JsonObject o) return null;
            var data = new ClipboardData
            {
                BaseX = Num(o["base"], "x"),
                BaseY = Num(o["base"], "y"),
            };
            if (o["entities"] is JsonArray ents)
                foreach (var node in ents)
                    if (node is JsonObject eo && DrawingJson.EntityFromJson(eo) is { } e) data.Entities.Add(e);
            if (o["blocks"] is JsonArray blocks)
                foreach (var node in blocks)
                    if (node is JsonObject bo && DrawingJson.BlockFromJson(bo) is { } b) data.Blocks.Add(b);
            if (o["layers"] is JsonArray layers)
                foreach (var node in layers)
                    if (node is JsonObject lo && DrawingJson.LayerFromJson(lo) is { } l) data.Layers.Add(l);
            if (o["linetypes"] is JsonArray linetypes)
                foreach (var node in linetypes)
                    if (node is JsonObject to && DrawingJson.LinetypeFromJson(to) is { } t) data.Linetypes.Add(t);
            if (o["textStyles"] is JsonArray textStyles)
                foreach (var node in textStyles)
                    if (node is JsonObject so && DrawingJson.TextStyleFromJson(so) is { } s) data.TextStyles.Add(s);
            if (o["dimStyles"] is JsonArray dimStyles)
                foreach (var node in dimStyles)
                    if (node is JsonObject so && DrawingJson.DimStyleFromJson(so) is { } s) data.DimStyles.Add(s);
            return data;
        }
        catch (Exception err)
        {
            Diagnostics.Report("Clipboard payload could not be decoded", err);
            return null;
        }
    }

    private static double Num(JsonNode? parent, string key) =>
        parent is JsonObject o && o[key] is JsonValue v && v.TryGetValue<double>(out var d) && double.IsFinite(d) ? d : 0;
}
