// The per-face colours fed to Renderer.SetFaceColors. A face's colour, in increasing precedence:
// the colours the imported file assigns to faces, the Appearance colour of the whole part
// (ColorOverride), and the Appearance colours of assembly components or sub-assemblies stored in
// NodeColors, where the deepest node wins. A face left with no colour keeps the renderer's model
// colour as its base.

using System.Globalization;
using BkCad.ThreeD.Kernel;
using BkCad.ThreeD.Model;

namespace BkCad.ThreeD.App;

public static class FaceColors
{
    public static byte[] Resolve(PartDocument doc, AssemblyModel? assembly, IReadOnlyList<FaceInfo> faces)
    {
        if (faces.Count == 0) return Array.Empty<byte>();
        byte[]? rgba = null;
        void Put(int i, byte r, byte g, byte b)
        {
            rgba ??= new byte[faces.Count * 4];
            var o = i * 4;
            rgba[o] = r;
            rgba[o + 1] = g;
            rgba[o + 2] = b;
            rgba[o + 3] = 255;
        }
        for (var i = 0; i < faces.Count; i++)
        {
            var col = faces[i].Color;
            if (col is not { Length: >= 4 } || col[3] == 0) continue;
            Put(i, col[0], col[1], col[2]);
        }
        if (doc.ColorOverride && TryHex(doc.Color, out var dr, out var dg, out var db))
            for (var i = 0; i < faces.Count; i++) Put(i, dr, dg, db);
        if (assembly != null && doc.NodeColors is { Count: > 0 } nodeColors)
        {
            var leafColors = new Dictionary<string, (byte R, byte G, byte B)>(StringComparer.Ordinal);
            void Walk(AssemblyNode node, (byte R, byte G, byte B)? inherited)
            {
                if (nodeColors.TryGetValue(node.Id, out var hex) && TryHex(hex, out var r, out var g, out var b))
                    inherited = (r, g, b);
                if (node.IsLeaf)
                {
                    if (node.HasGeometry && inherited is { } c) leafColors[node.Id] = c;
                    return;
                }
                foreach (var child in node.Children) Walk(child, inherited);
            }
            Walk(assembly.Root, null);
            if (leafColors.Count > 0)
            {
                // Assembly faces are named "{feature}:{leafId}:f{k}".
                var marks = leafColors.Select(kv => (Mark: ":" + kv.Key + ":f", kv.Value)).ToArray();
                for (var i = 0; i < faces.Count; i++)
                {
                    var name = faces[i].Name;
                    if (string.IsNullOrEmpty(name)) continue;
                    foreach (var (mark, c) in marks)
                    {
                        if (!name.Contains(mark, StringComparison.Ordinal)) continue;
                        Put(i, c.R, c.G, c.B);
                        break;
                    }
                }
            }
        }
        return rgba ?? Array.Empty<byte>();
    }

    private static bool TryHex(string? hex, out byte r, out byte g, out byte b)
    {
        r = g = b = 0;
        if (hex is not { Length: 7 } || hex[0] != '#') return false;
        return byte.TryParse(hex.AsSpan(1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out r)
            && byte.TryParse(hex.AsSpan(3, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out g)
            && byte.TryParse(hex.AsSpan(5, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out b);
    }
}
