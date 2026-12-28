using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BkCad.App.Chrome;
using BkCad.ThreeD.App;

namespace BkCad.App.ThreeD;

internal static class ThreeDDesktop
{
    private static readonly object SettingsGate = new();
    private static readonly JsonSerializerOptions CamelJson = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static string LocalStorageFilePath => Path.Combine(AppStore.Dir, "3d", "localstorage.json");

    private static string LegacyLocalStorageFilePath => Path.Combine(AppStore.Dir, "threed", "localstorage.json");

    public static Settings LoadThreeDSettings()
    {
        lock (SettingsGate)
        {
            foreach (var path in new[] { LocalStorageFilePath, LegacyLocalStorageFilePath })
            {
                try
                {
                    if (!File.Exists(path)) continue;
                    if (JsonNode.Parse(File.ReadAllText(path, Encoding.UTF8)) is not JsonObject obj) continue;
                    var text = obj["3d:settings"] is JsonValue v && v.TryGetValue<string>(out var current) ? current
                        : obj["threed:settings"] is JsonValue legacy && legacy.TryGetValue<string>(out var old) ? old : null;
                    if (!string.IsNullOrEmpty(text))
                        return AppSettings.NormalizeSettings(JsonNode.Parse(text), AppSettings.Default);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
                {
                    AppLog.Warn($"3D: settings could not be read from {path}; defaults used.", ex);
                }
            }
            return AppSettings.Default;
        }
    }

    public static bool SaveThreeDSettings(Settings settings)
    {
        var json = JsonSerializer.Serialize(settings, CamelJson);
        lock (SettingsGate)
        {
            var path = LocalStorageFilePath;
            var source = File.Exists(path) ? path
                : File.Exists(LegacyLocalStorageFilePath) ? LegacyLocalStorageFilePath
                : null;
            var obj = new JsonObject();
            if (source != null)
            {
                try
                {
                    if (JsonNode.Parse(File.ReadAllText(source, Encoding.UTF8)) is not JsonObject existing)
                    {
                        AppLog.Error($"3D: local storage {source} is not a JSON object; settings were not saved.");
                        return false;
                    }
                    obj = (JsonObject)existing.DeepClone();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
                {
                    AppLog.Error($"3D: local storage {source} could not be read; settings were not saved.", ex);
                    return false;
                }
            }
            obj["3d:settings"] = json;
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(temp, obj.ToJsonString(), Encoding.UTF8);
                File.Move(temp, path, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Error($"3D: settings could not be saved to {path}.", ex);
                try { if (File.Exists(temp)) File.Delete(temp); }
                catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
                {
                    AppLog.Warn($"3D: temporary file {temp} could not be removed.", cleanup);
                }
                return false;
            }
            return true;
        }
    }

    public static void Install()
    {
        try
        {
            Directory.CreateDirectory(Path.Combine(AppStore.Dir, "3d"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("3D: folder could not be created.", ex);
        }
    }
}
