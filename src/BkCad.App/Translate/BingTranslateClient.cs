// Key-free Edge/Bing translate endpoint.
// POST /translate/translatetext takes a JSON string array and returns one
// translation per item plus a detectedLanguage tag; an empty "from" lets the
// service detect the source language.

using System.Text;
using System.Text.Json;

namespace BkCad.App.Translate;

internal sealed record TranslationResult(string Text, string SourceLanguage, string TargetLanguage);

internal static class BingTranslateClient
{
    private const string Endpoint = "https://edge.microsoft.com/translate/translatetext";
    private const int ChunkLimit = 1500;
    private static readonly HttpClient Http = CreateHttp();

    private static HttpClient CreateHttp()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        // The endpoint answers 400 when the request has no User-Agent.
        client.DefaultRequestHeaders.UserAgent.ParseAdd("BkCad/" + AppInfo.VersionText);
        return client;
    }

    /// <summary>Chinese when Han characters are present, no kana, and Han is at least half the Latin letters.</summary>
    public static bool LooksChinese(string text)
    {
        int han = 0, latin = 0, kana = 0;
        foreach (var c in text)
        {
            if (IsKana(c)) kana++;
            else if (IsHan(c)) han++;
            else if (c < 128 && char.IsLetter(c)) latin++;
        }
        return han > 0 && kana == 0 && han * 2 >= latin;
    }

    public static bool IsChineseLanguage(string tag) =>
        tag.StartsWith("zh", StringComparison.OrdinalIgnoreCase);

    public static string TargetFor(string text) => LooksChinese(text) ? "en" : "zh-Hans";

    /// <summary>Splits by whole lines so each request stays under the endpoint's size.</summary>
    public static IReadOnlyList<string> SplitChunks(string text, int limit = ChunkLimit)
    {
        var chunks = new List<string>();
        var current = new StringBuilder();
        foreach (var raw in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            var line = raw;
            while (line.Length > limit)
            {
                if (current.Length > 0)
                {
                    chunks.Add(current.ToString());
                    current.Clear();
                }
                chunks.Add(line[..limit]);
                line = line[limit..];
            }
            if (current.Length > 0 && current.Length + 1 + line.Length > limit)
            {
                chunks.Add(current.ToString());
                current.Clear();
            }
            if (current.Length > 0) current.Append('\n');
            current.Append(line);
        }
        if (current.Length > 0) chunks.Add(current.ToString());
        return chunks;
    }

    public static async Task<TranslationResult> TranslateAsync(string text, CancellationToken ct = default)
    {
        var target = TargetFor(text);
        var chunks = SplitChunks(text);
        if (chunks.Count == 0) return new TranslationResult("", "", target);
        var (parts, detected) = await RequestAllAsync(chunks, target, ct);
        if (detected.Length > 0 && IsChineseLanguage(detected) != (target == "en"))
        {
            target = target == "en" ? "zh-Hans" : "en";
            (parts, detected) = await RequestAllAsync(chunks, target, ct);
        }
        if (detected.Length == 0) detected = LooksChinese(text) ? "zh-Hans" : "en";
        return new TranslationResult(string.Join("\n", parts), detected, target);
    }

    /// <summary>Extracts the translated text and detected language from one endpoint response.</summary>
    public static (string Text, string Detected) ParseResponse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array || doc.RootElement.GetArrayLength() == 0)
            throw new FormatException("Empty translation response.");
        var first = doc.RootElement[0];
        var detected = "";
        if (first.TryGetProperty("detectedLanguage", out var dl) && dl.ValueKind == JsonValueKind.Object
            && dl.TryGetProperty("language", out var lang) && lang.ValueKind == JsonValueKind.String)
            detected = lang.GetString() ?? "";
        if (!first.TryGetProperty("translations", out var tr) || tr.ValueKind != JsonValueKind.Array
            || tr.GetArrayLength() == 0 || !tr[0].TryGetProperty("text", out var textEl)
            || textEl.ValueKind != JsonValueKind.String)
            throw new FormatException("Translation missing from response.");
        return (textEl.GetString() ?? "", detected);
    }

    private static async Task<(List<string> Parts, string Detected)> RequestAllAsync(
        IReadOnlyList<string> chunks, string target, CancellationToken ct)
    {
        var parts = new List<string>(chunks.Count);
        var detected = "";
        foreach (var chunk in chunks)
        {
            var (translated, lang) = await RequestChunkAsync(chunk, target, ct);
            if (detected.Length == 0) detected = lang;
            parts.Add(translated);
        }
        return (parts, detected);
    }

    private static async Task<(string Text, string Detected)> RequestChunkAsync(string chunk, string target, CancellationToken ct)
    {
        var url = $"{Endpoint}?from=&to={Uri.EscapeDataString(target)}&isEnterpriseClient=false";
        var body = JsonSerializer.Serialize(new[] { chunk });
        using var content = new StringContent(body, Encoding.UTF8, "application/json");
        using var response = await Http.PostAsync(url, content, ct);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"HTTP {(int)response.StatusCode}");
        var json = await response.Content.ReadAsStringAsync(ct);
        try
        {
            return ParseResponse(json);
        }
        catch (Exception ex) when (ex is JsonException or FormatException)
        {
            throw new InvalidOperationException("Unexpected translation response.", ex);
        }
    }

    private static bool IsHan(char c) =>
        (c >= 0x4E00 && c <= 0x9FFF) || (c >= 0x3400 && c <= 0x4DBF) || (c >= 0xF900 && c <= 0xFAFF);

    private static bool IsKana(char c) =>
        (c >= 0x3040 && c <= 0x309F) || (c >= 0x30A0 && c <= 0x30FF);
}
