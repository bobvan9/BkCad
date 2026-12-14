// Ported from reference/everything/src/cad/src/io/native.js (AGPL-3.0-only).
//
// The drawing as JSON, gzip-compressed when shorter, for local copies. This
// is also the format of .cad files: earlier versions of the app saved them,
// and they still open. Reading accepts both compressed and plain JSON.

using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using BkCad.Core;

namespace BkCad.Io;

public static class NativeFile
{
    public const string Ext = ".cad";
    public const string Format = "cad-drawing";

    /// <summary>The reference file version (Drawing.toJSON).</summary>
    public const int Version = 1;

    public static byte[] Encode(Drawing drawing)
    {
        var body = DrawingJson.ToJson(drawing);
        var root = new JsonObject { ["format"] = Format };
        foreach (var (key, value) in body) root[key] = value?.DeepClone();
        var bytes = Encoding.UTF8.GetBytes(root.ToJsonString());
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.SmallestSize, leaveOpen: true)) gzip.Write(bytes);
        return output.ToArray();
    }

    /// <summary>Parse native file bytes into a drawing (see DrawingJson).</summary>
    public static Drawing Decode(byte[] bytes)
    {
        if (bytes.Length >= 2 && bytes[0] == 0x1f && bytes[1] == 0x8b)
        {
            try
            {
                using var gzip = new GZipStream(new MemoryStream(bytes), CompressionMode.Decompress);
                using var output = new MemoryStream();
                gzip.CopyTo(output);
                bytes = output.ToArray();
            }
            catch (InvalidDataException)
            {
                throw new InvalidDataException("The file is damaged or incomplete.");
            }
        }
        JsonObject? data;
        try
        {
            data = JsonNode.Parse(bytes) as JsonObject;
        }
        catch (System.Text.Json.JsonException)
        {
            data = null;
        }
        if (data == null
            || (data["format"] is JsonValue f && f.TryGetValue<string>(out var format) && format != Format)
            || data["entities"] is not JsonArray)
            throw new InvalidDataException("This is not a drawing file.");
        return DrawingJson.FromJson(data);
    }

    /// <summary>File kind from a name: 'native' | 'dxf' | 'dwg' | null.</summary>
    public static string? FileKind(string name)
    {
        var n = name.ToLowerInvariant();
        if (n.EndsWith(Ext)) return "native";
        if (n.EndsWith(".dxf")) return "dxf";
        if (n.EndsWith(".dwg")) return "dwg";
        return null;
    }

    /// <summary>File name extension for a file kind ('.dwg' when none is given).</summary>
    public static string KindExt(string kind) => kind switch
    {
        "dxf" => ".dxf",
        "native" => Ext,
        _ => ".dwg",
    };

    public static string BaseName(string name)
    {
        var slash = name.LastIndexOfAny(['\\', '/']);
        var baseName = slash >= 0 ? name[(slash + 1)..] : name;
        return System.Text.RegularExpressions.Regex.Replace(baseName, @"\.(cad|dxf|dwg)$", "",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    }
}
