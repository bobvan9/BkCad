// Ported from reference/everything/src/cad/src/app.js, the SETTINGS_KEY record
// and its usableSettings filter (AGPL-3.0-only): the stored settings without
// the values the app cannot use. A setting kept by another version, or a
// damaged record, of another kind than its default (a number where the list
// of object snaps should be) breaks whatever reads it.

using System.Text.Json.Nodes;

namespace BkCad.Editor;

public static class SettingsJson
{
    /// <summary>The settings record, keyed like the reference.</summary>
    public static JsonObject ToJson(EditorSettings s) => new()
    {
        ["osnap"] = s.Osnap,
        ["osnapModes"] = new JsonArray([.. s.OsnapModes.Select(m => JsonValue.Create(m))]),
        ["ortho"] = s.Ortho,
        ["polar"] = s.Polar,
        ["polarInc"] = s.PolarInc,
        ["otrack"] = s.Otrack,
        ["grid"] = s.Grid,
        ["snap"] = s.Snap,
        ["snapSpacing"] = s.SnapSpacing,
        ["gridSpacing"] = s.GridSpacing,
        ["dyn"] = s.Dyn,
        ["lwDisplay"] = s.LwDisplay,
        ["pickbox"] = s.Pickbox,
        ["aperture"] = s.Aperture,
        ["gripSize"] = s.GripSize,
        ["crossSize"] = s.CrossSize,
        ["selPreview"] = s.SelPreview,
        ["showUcs"] = s.ShowUcs,
        ["showCmdLine"] = s.ShowCmdLine,
        ["trackpadPan"] = s.TrackpadPan,
    };

    /// <summary>Apply a stored record; values of the wrong kind or not finite are skipped.</summary>
    public static void Apply(JsonObject saved, EditorSettings s)
    {
        if (Bool(saved, "osnap") is { } v1) s.Osnap = v1;
        if (Names(saved, "osnapModes") is { } v2) s.OsnapModes = v2;
        if (Num(saved, "polarInc") is { } v3) s.PolarInc = v3;
        if (Num(saved, "snapSpacing") is { } v4) s.SnapSpacing = v4;
        if (Num(saved, "gridSpacing") is { } v5) s.GridSpacing = v5;
        if (Num(saved, "pickbox") is { } v6) s.Pickbox = v6;
        if (Num(saved, "aperture") is { } v7) s.Aperture = v7;
        if (Num(saved, "gripSize") is { } v8) s.GripSize = v8;
        if (Num(saved, "crossSize") is { } v9) s.CrossSize = v9;
        if (Bool(saved, "ortho") is { } v10) s.Ortho = v10;
        if (Bool(saved, "polar") is { } v11) s.Polar = v11;
        if (Bool(saved, "otrack") is { } v12) s.Otrack = v12;
        if (Bool(saved, "grid") is { } v13) s.Grid = v13;
        if (Bool(saved, "snap") is { } v14) s.Snap = v14;
        if (Bool(saved, "dyn") is { } v15) s.Dyn = v15;
        if (Bool(saved, "lwDisplay") is { } v16) s.LwDisplay = v16;
        if (Bool(saved, "selPreview") is { } v17) s.SelPreview = v17;
        if (Bool(saved, "showUcs") is { } v18) s.ShowUcs = v18;
        if (Bool(saved, "showCmdLine") is { } v19) s.ShowCmdLine = v19;
        if (Bool(saved, "trackpadPan") is { } v20) s.TrackpadPan = v20;
    }

    private static bool? Bool(JsonObject o, string key) =>
        o[key] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : null;

    private static double? Num(JsonObject o, string key) =>
        o[key] is JsonValue v && v.TryGetValue<double>(out var d) && double.IsFinite(d) ? d : null;

    private static List<string>? Names(JsonObject o, string key)
    {
        if (o[key] is not JsonArray arr) return null;
        var list = new List<string>();
        foreach (var n in arr)
        {
            if (n is not JsonValue v || !v.TryGetValue<string>(out var str) || str == null) return null;
            list.Add(str);
        }
        return list;
    }
}
