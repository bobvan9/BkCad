// Client for the company translation service (BkErp.Api /Translate endpoints):
// Doubao screenshot translation and text translation / multi-engine compare.
// Also carries the BkCad PDF drawing dimension recognition call (/BkCad/Post/DimensionRecognize),
// which uses the same ERP token and server-side Doubao vision model.
// Every call carries the ERP account's access token from the roaming session
// (the user signs in to the ERP workspace with "Remember me"); engine keys
// live on the server only. Do not send X-Client-Version: the API's client
// version gate rejects old desktop clients with HTTP 426.

using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BkCad.App.Roam;
using BkCad.Editor;

namespace BkCad.App.Translate;

internal sealed class TranslateApiException : Exception
{
    public string Code { get; }

    public TranslateApiException(string code, string message) : base(message)
    {
        Code = code;
    }
}

internal sealed record TranslateTextResult(string Translation, string Target, string Engine, string EngineName);

internal sealed record TranslateResultItem(
    string Engine, string EngineName, bool Ok, string Translation, string Target, string ErrorCode, string ErrorMessage);

internal sealed record TranslateBlock(
    int Left, int Top, int Right, int Bottom, string Text, string Translation,
    int? TextColor, float FontSizePx, bool Bold, int? BackgroundColor)
{
    public RectangleF ToPixelRect(Size image)
    {
        var sx = image.Width / 1000f;
        var sy = image.Height / 1000f;
        return new RectangleF(Left * sx, Top * sy, (Right - Left) * sx, (Bottom - Top) * sy);
    }
}

internal sealed record TranslateEngineInfo(string Id, string Name, bool Available, string Reason);

internal sealed record TranslateTargetInfo(string Code, string Name);

internal sealed record TranslateEnginesPayload(
    string Default, IReadOnlyList<TranslateEngineInfo> Engines, IReadOnlyList<TranslateTargetInfo> Targets);

internal sealed record RecognizedDimension(
    int Left, int Top, int Right, int Bottom,
    int Type, string TypeName, bool IsNumeric, string NominalText,
    decimal NominalValue, decimal UpperTolerance, decimal LowerTolerance,
    int InspectTool, int Importance, bool IsActive,
    string Remarks, string ChangeLog, string RawText);

internal sealed record DefaultToleranceRange(
    decimal MinSize, decimal? MaxSize, decimal UpperTolerance, decimal LowerTolerance);

internal sealed record DimensionDefaultToleranceInfo(
    string Kind, string Source, string RawText, int AppliedCount,
    IReadOnlyList<DefaultToleranceRange> Ranges);

internal sealed record DimensionRecognitionResult(
    IReadOnlyList<RecognizedDimension> Dimensions, bool Truncated, long ElapsedMs,
    DimensionDefaultToleranceInfo? DefaultTolerance = null, string Unit = "metric");

internal sealed record DimensionRecognitionSectionProgress(string Key, int Count, bool Done);

internal sealed record DimensionRecognitionProgress(
    IReadOnlyList<DimensionRecognitionSectionProgress> Sections,
    int DimensionCount,
    bool DefaultToleranceDone,
    string DefaultToleranceLabel,
    long ElapsedMs);

internal sealed record DimensionToleranceRecalcItem(
    int Index, int Type, bool IsNumeric, decimal NominalValue,
    decimal UpperTolerance, decimal LowerTolerance);

internal sealed record DimensionDefaultToleranceDeclaration(
    string Kind, string RawText, IReadOnlyList<DefaultToleranceRange>? Ranges = null);

internal sealed record DimensionToleranceRecalcRequest(
    IReadOnlyList<DimensionToleranceRecalcItem>? Dimensions,
    DimensionDefaultToleranceDeclaration? DrawingDefaultTolerance = null);

internal sealed record DimensionToleranceValue(int Index, decimal UpperTolerance, decimal LowerTolerance);

internal sealed record DimensionToleranceRecalcResult(
    IReadOnlyList<DimensionToleranceValue> Tolerances,
    DimensionDefaultToleranceInfo? DefaultTolerance = null);

/// <summary>The text translation engines the server offers; the names match the service settings page.</summary>
internal static class TranslateEngines
{
    /// <summary>Localized engine name for an engine id; the server-supplied name when the id is unknown.</summary>
    public static string NameOf(string engine, string serverName = "") => engine switch
    {
        "bing" => Loc.T("Bing Translate (free)"),
        "microsoft" => Loc.T("Microsoft Translate (Azure)"),
        "xfyun" => Loc.T("Xfyun Translate (new)"),
        "doubao" => Loc.T("Doubao (Volcano Ark)"),
        _ => serverName,
    };

    /// <summary>Short name used by the engine checkboxes in the translation window.</summary>
    public static string ShortNameOf(string engine, string serverName = "") => engine switch
    {
        "bing" => Loc.T("Bing"),
        "microsoft" => Loc.T("Microsoft"),
        "xfyun" => Loc.T("Xfyun"),
        "doubao" => Loc.T("Doubao"),
        _ => serverName.Length > 0 ? serverName : engine,
    };

    /// <summary>Result card title (full engine name without the parenthetical).</summary>
    public static string CardTitleOf(string engine, string serverName = "") => engine switch
    {
        "bing" => Loc.T("Bing Translate"),
        "microsoft" => Loc.T("Microsoft Translate"),
        "xfyun" => Loc.T("Xfyun Translate"),
        "doubao" => Loc.T("Doubao Translate"),
        _ => serverName.Length > 0 ? serverName : engine,
    };
}

internal sealed class ErpTranslateClient
{
    // Must precede Shared: static field initializers run in textual order, and Shared's ctor reads it.
    private static readonly TimeSpan DefaultRequestTimeout = TimeSpan.FromSeconds(120);

    public static ErpTranslateClient Shared { get; } = new();

    private readonly HttpClient _http;
    private readonly string _baseUrl;
    private readonly Func<string?> _token;
    private readonly Func<string, CancellationToken, Task<string?>> _renew;
    private readonly TimeSpan _requestTimeout;

    internal ErpTranslateClient() : this(
        SharedHttpClient(),
        RoamClient.DefaultBaseUrl,
        () => RoamService.Shared.AccessToken,
        RoamService.Shared.RenewAccessTokenAsync)
    {
    }

    internal ErpTranslateClient(
        HttpClient http, string baseUrl, Func<string?> token, Func<string, CancellationToken, Task<string?>> renew,
        TimeSpan? requestTimeout = null)
    {
        _http = http;
        _baseUrl = baseUrl.TrimEnd('/');
        _token = token;
        _renew = renew;
        _requestTimeout = requestTimeout ?? DefaultRequestTimeout;
    }

    private static HttpClient SharedHttpClient() => new(new SocketsHttpHandler
    {
        ConnectTimeout = TimeSpan.FromSeconds(10),
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
    })
    {
        Timeout = Timeout.InfiniteTimeSpan,
    };

    /// <summary>Engines, default engine and target languages as configured on the server.</summary>
    public async Task<TranslateEnginesPayload> GetEnginesAsync(CancellationToken ct = default)
    {
        var body = await RequestAsync(HttpMethod.Get, "/Translate/Get/Engines", null, ct).ConfigureAwait(false);
        return ParseEngines(body);
    }

    /// <summary>Single-engine text translation; a null or empty engine uses the server default.</summary>
    public async Task<TranslateTextResult> TranslateAsync(
        string text, string? engine = null, string target = "auto", CancellationToken ct = default)
    {
        var payload = new JsonObject { ["text"] = text, ["target"] = target };
        if (!string.IsNullOrEmpty(engine)) payload["engine"] = engine;
        var body = await PostAsync("/Translate/Post/Translate", payload, ct).ConfigureAwait(false);
        return ParseTextResult(body);
    }

    /// <summary>Multi-engine compare; a null or empty list compares every engine.</summary>
    public async Task<List<TranslateResultItem>> CompareAsync(
        string text, IReadOnlyList<string>? engines = null, string target = "auto", CancellationToken ct = default)
    {
        var payload = new JsonObject { ["text"] = text, ["target"] = target };
        if (engines is { Count: > 0 })
        {
            var list = new JsonArray();
            foreach (var engine in engines) list.Add(engine);
            payload["engines"] = list;
        }
        var body = await PostAsync("/Translate/Post/Compare", payload, ct).ConfigureAwait(false);
        return ParseCompareResult(body);
    }

    /// <summary>Doubao vision screenshot translation: PNG in, translated text blocks out.</summary>
    public async Task<List<TranslateBlock>> TranslateScreenshotAsync(
        byte[] png, string target = "auto", CancellationToken ct = default)
    {
        var payload = new JsonObject
        {
            ["image"] = "data:image/png;base64," + Convert.ToBase64String(png),
            ["target"] = target,
        };
        var body = await PostAsync("/Translate/Post/Screenshot", payload, ct).ConfigureAwait(false);
        return ParseBlocks(body);
    }

    /// <summary>Drawing dimension recognition: one page PNG in, normalized dimensions in BKERP C PartQcDimension shape out.</summary>
    public Task<DimensionRecognitionResult> RecognizeDimensionsAsync(
        byte[] png, int page, string fileName, CancellationToken ct = default) =>
        RecognizeDimensionsAsync(png, page, fileName, null, ct);

    /// <summary>
    /// Drawing dimension recognition with a hint-only progress callback: the server streams
    /// category counts as sections complete; the final result is still delivered in full.
    /// </summary>
    public async Task<DimensionRecognitionResult> RecognizeDimensionsAsync(
        byte[] png, int page, string fileName,
        Action<DimensionRecognitionProgress>? onProgress,
        CancellationToken ct = default)
    {
        var payload = new JsonObject
        {
            ["image"] = "data:image/png;base64," + Convert.ToBase64String(png),
            ["page"] = page,
            ["fileName"] = fileName,
            ["stream"] = true,
        };
        var json = payload.ToJsonString();
        var token = _token();
        if (string.IsNullOrEmpty(token))
            throw new TranslateApiException("not_signed_in",
                Loc.T("Sign in to the ERP workspace first to use dimension recognition."));

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(_requestTimeout);

            var attempt = await SendDimensionStreamOnceAsync(json, token, onProgress, timeout.Token).ConfigureAwait(false);
            if (attempt.Unauthorized)
            {
                var renewed = await _renew(token, timeout.Token).ConfigureAwait(false);
                if (string.IsNullOrEmpty(renewed)) throw SessionExpired();
                attempt = await SendDimensionStreamOnceAsync(json, renewed, onProgress, timeout.Token).ConfigureAwait(false);
                if (attempt.Unauthorized) throw SessionExpired();
            }

            if (attempt.Error is not null) throw attempt.Error;
            return attempt.Result ?? throw BadDimensionResponse();
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            var seconds = Math.Max(1, (int)Math.Round(_requestTimeout.TotalSeconds));
            throw new TranslateApiException("timeout", Loc.F(
                "Dimension recognition timed out after {0} seconds. Please try again later.", seconds));
        }
    }

    private async Task<DimensionStreamAttempt> SendDimensionStreamOnceAsync(
        string json, string token, Action<DimensionRecognitionProgress>? onProgress, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, _baseUrl + "/BkCad/Post/DimensionRecognize");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
            return new DimensionStreamAttempt(null, true, null);

        var mediaType = response.Content.Headers.ContentType?.MediaType ?? "";
        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return new DimensionStreamAttempt(null, false, DimensionHttpError(response.StatusCode, body));
        }

        if (!mediaType.Equals("application/x-ndjson", StringComparison.OrdinalIgnoreCase))
        {
            // Older servers (or a non-streaming response) still return one JSON payload.
            var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return new DimensionStreamAttempt(ParseDimensions(body), false, null);
        }

        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        DimensionRecognitionResult? result = null;
        while (true)
        {
            var line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
            if (line is null) break;
            line = line.Trim();
            if (line.Length == 0) continue;

            JsonObject ev;
            try
            {
                ev = JsonNode.Parse(line) as JsonObject ?? throw new JsonException("Expected a JSON object.");
            }
            catch (JsonException)
            {
                throw BadDimensionResponse();
            }

            var type = Text(ev, "type");
            if (type == "progress")
            {
                if (onProgress is null) continue;
                try
                {
                    onProgress(ParseDimensionProgress(ev));
                }
                catch (Exception)
                {
                    // Progress is only a hint and must never fail the recognition call.
                }
            }
            else if (type == "result")
            {
                if (ev["result"] is not JsonObject payload) throw BadDimensionResponse();
                result = ParseDimensionPayload(payload);
            }
            else if (type == "error")
            {
                var error = ev["error"] as JsonObject;
                var code = error is null ? "" : Text(error, "code");
                var message = error is null ? "" : Text(error, "message");
                if (message.Length == 0) message = Loc.T("Dimension recognition failed.");
                return new DimensionStreamAttempt(null, false,
                    new TranslateApiException(code.Length == 0 ? "recognize_failed" : code, message));
            }
        }

        if (result is null) throw BadDimensionResponse();
        return new DimensionStreamAttempt(result, false, null);
    }

    private static TranslateApiException DimensionHttpError(HttpStatusCode status, string body)
    {
        if (TryReadError(body, out var code, out var message))
            return new TranslateApiException(code, message);
        if (status == HttpStatusCode.Forbidden)
            return new TranslateApiException("forbidden",
                Loc.T("This ERP account cannot use dimension recognition."));
        return new TranslateApiException("http_" + (int)status,
            Loc.F("The dimension recognition service returned HTTP {0}.", (int)status));
    }

    private sealed record DimensionStreamAttempt(
        DimensionRecognitionResult? Result, bool Unauthorized, TranslateApiException? Error);

    /// <summary>Recalculates dimension tolerances from a drawing default tolerance and the server-side type configuration.</summary>
    public async Task<DimensionToleranceRecalcResult> RecalculateDimensionTolerancesAsync(
        IReadOnlyList<DimensionToleranceRecalcItem> dimensions,
        DimensionDefaultToleranceDeclaration? drawingDefaultTolerance = null,
        CancellationToken ct = default)
    {
        var list = new JsonArray();
        foreach (var item in dimensions)
        {
            list.Add(new JsonObject
            {
                ["index"] = item.Index,
                ["type"] = item.Type,
                ["isNumeric"] = item.IsNumeric,
                ["nominalValue"] = item.NominalValue,
                ["upperTolerance"] = item.UpperTolerance,
                ["lowerTolerance"] = item.LowerTolerance,
            });
        }

        var payload = new JsonObject { ["dimensions"] = list };
        if (drawingDefaultTolerance is not null)
        {
            var ranges = new JsonArray();
            foreach (var range in drawingDefaultTolerance.Ranges ?? [])
            {
                var node = new JsonObject
                {
                    ["minSize"] = range.MinSize,
                    ["upperTolerance"] = range.UpperTolerance,
                    ["lowerTolerance"] = range.LowerTolerance,
                };
                if (range.MaxSize is decimal max) node["maxSize"] = max;
                ranges.Add(node);
            }
            payload["drawingDefaultTolerance"] = new JsonObject
            {
                ["kind"] = drawingDefaultTolerance.Kind,
                ["rawText"] = drawingDefaultTolerance.RawText,
                ["ranges"] = ranges,
            };
        }

        var body = await PostAsync("/BkCad/Post/DimensionRecalcTolerance", payload, ct, "dimension").ConfigureAwait(false);
        return ParseToleranceRecalc(body);
    }

    /// <summary>Checks the independent dimension recognition entitlement for the signed-in account.</summary>
    public async Task CheckDimensionAccessAsync(CancellationToken ct = default)
    {
        await RequestAsync(HttpMethod.Get, "/BkCad/Get/DimensionAccess", null, ct, "dimension").ConfigureAwait(false);
    }

    private Task<string> PostAsync(string path, JsonObject payload, CancellationToken ct, string service = "translation") =>
        RequestAsync(HttpMethod.Post, path, payload.ToJsonString(), ct, service);

    private async Task<string> RequestAsync(
        HttpMethod method, string path, string? json, CancellationToken ct, string service = "translation")
    {
        var token = _token();
        if (string.IsNullOrEmpty(token))
            throw new TranslateApiException("not_signed_in",
                Loc.T(service == "dimension"
                    ? "Sign in to the ERP workspace first to use dimension recognition."
                    : "Sign in to the ERP workspace first to use translation."));

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(_requestTimeout);

            var (status, body) = await SendOnceAsync(method, path, json, token, timeout.Token).ConfigureAwait(false);
            if (status == HttpStatusCode.Unauthorized)
            {
                var renewed = await _renew(token, timeout.Token).ConfigureAwait(false);
                if (string.IsNullOrEmpty(renewed)) throw SessionExpired();
                (status, body) = await SendOnceAsync(method, path, json, renewed, timeout.Token).ConfigureAwait(false);
                if (status == HttpStatusCode.Unauthorized) throw SessionExpired();
            }

            if ((int)status is < 200 or > 299)
            {
                if (TryReadError(body, out var code, out var message))
                    throw new TranslateApiException(code, message);
                if (status == HttpStatusCode.Forbidden)
                    throw new TranslateApiException("forbidden", Loc.T(service == "dimension"
                        ? "This ERP account cannot use dimension recognition."
                        : "This ERP account cannot use translation."));
                throw new TranslateApiException("http_" + (int)status, Loc.F(service == "dimension"
                    ? "The dimension recognition service returned HTTP {0}."
                    : "The translation service returned HTTP {0}.", (int)status));
            }
            return body;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            var seconds = Math.Max(1, (int)Math.Round(_requestTimeout.TotalSeconds));
            throw new TranslateApiException("timeout", Loc.F(service == "dimension"
                ? "Dimension recognition timed out after {0} seconds. Please try again later."
                : "The translation service timed out after {0} seconds.", seconds));
        }
    }

    private async Task<(HttpStatusCode Status, string Body)> SendOnceAsync(
        HttpMethod method, string path, string? json, string token, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, _baseUrl + path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (json != null)
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        return (response.StatusCode, body);
    }

    private static TranslateApiException SessionExpired() =>
        new("unauthorized",
            Loc.T("The ERP sign-in has expired. Sign in again in the ERP workspace."));

    private static bool TryReadError(string body, out string code, out string message)
    {
        code = "";
        message = "";
        try
        {
            if (JsonNode.Parse(body) is JsonObject root && root["error"] is JsonObject error)
            {
                code = Text(error, "code");
                message = Text(error, "message");
                return message.Length > 0;
            }
        }
        catch (JsonException)
        {
            // Not the error envelope; fall back to the HTTP status message.
        }
        return false;
    }

    internal static TranslateEnginesPayload ParseEngines(string body)
    {
        var root = ParseObject(body);
        if (root["engines"] is not JsonArray engineNodes || root["targets"] is not JsonArray targetNodes)
            throw BadResponse();
        var engines = new List<TranslateEngineInfo>();
        foreach (var node in engineNodes)
        {
            if (node is not JsonObject item) continue;
            var id = Text(item, "id");
            if (id.Length == 0) continue;
            var available = item["available"] is JsonValue av && av.TryGetValue<bool>(out var value) && value;
            engines.Add(new TranslateEngineInfo(id, Text(item, "name"), available, Text(item, "reason")));
        }
        var targets = new List<TranslateTargetInfo>();
        foreach (var node in targetNodes)
        {
            if (node is not JsonObject item) continue;
            var code = Text(item, "code");
            if (code.Length == 0) continue;
            targets.Add(new TranslateTargetInfo(code, Text(item, "name")));
        }
        return new TranslateEnginesPayload(Text(root, "default"), engines, targets);
    }

    internal static TranslateTextResult ParseTextResult(string body)
    {
        var root = ParseObject(body);
        return new TranslateTextResult(
            Text(root, "translation"), Text(root, "target"), Text(root, "engine"), Text(root, "engineName"));
    }

    internal static List<TranslateResultItem> ParseCompareResult(string body)
    {
        var root = ParseObject(body);
        if (root["results"] is not JsonArray items) throw BadResponse();
        var results = new List<TranslateResultItem>();
        foreach (var node in items)
        {
            if (node is not JsonObject item) continue;
            var ok = item["ok"] is JsonValue ov && ov.TryGetValue<bool>(out var value) && value;
            var error = item["error"] as JsonObject;
            results.Add(new TranslateResultItem(
                Text(item, "engine"),
                Text(item, "engineName"),
                ok,
                Text(item, "translation"),
                Text(item, "target"),
                error == null ? "" : Text(error, "code"),
                error == null ? "" : Text(error, "message")));
        }
        return results;
    }

    internal static List<TranslateBlock> ParseBlocks(string body)
    {
        var root = ParseObject(body);
        if (root["blocks"] is not JsonArray items) throw BadResponse();
        var blocks = new List<TranslateBlock>();
        foreach (var node in items)
        {
            if (node is not JsonObject item) continue;
            blocks.Add(new TranslateBlock(
                (int)Number(item, "left"),
                (int)Number(item, "top"),
                (int)Number(item, "right"),
                (int)Number(item, "bottom"),
                Text(item, "text"),
                Text(item, "translation"),
                NullableInt(item, "textColor"),
                (float)Number(item, "fontSizePx"),
                item["bold"] is JsonValue bv && bv.TryGetValue<bool>(out var bold) && bold,
                NullableInt(item, "backgroundColor")));
        }
        return blocks;
    }

    internal static DimensionRecognitionResult ParseDimensions(string body)
    {
        JsonObject root;
        try
        {
            root = JsonNode.Parse(body) as JsonObject ?? throw new JsonException("Expected a JSON object.");
        }
        catch (JsonException)
        {
            throw BadDimensionResponse();
        }

        return ParseDimensionPayload(root);
    }

    private static DimensionRecognitionResult ParseDimensionPayload(JsonObject root)
    {
        if (root["dimensions"] is not JsonArray items)
            throw BadDimensionResponse();

        var dimensions = new List<RecognizedDimension>();
        foreach (var node in items)
        {
            if (node is not JsonObject item) continue;
            dimensions.Add(new RecognizedDimension(
                (int)Number(item, "left"),
                (int)Number(item, "top"),
                (int)Number(item, "right"),
                (int)Number(item, "bottom"),
                (int)Number(item, "type"),
                Text(item, "typeName"),
                Bool(item, "isNumeric"),
                Text(item, "nominalText"),
                Decimal(item, "nominalValue"),
                Decimal(item, "upperTolerance"),
                Decimal(item, "lowerTolerance"),
                (int)Number(item, "inspectTool"),
                (int)Number(item, "importance"),
                Bool(item, "isActive", true),
                Text(item, "remarks"),
                Text(item, "changeLog"),
                Text(item, "rawText")));
        }

        var truncated = Bool(root, "truncated");
        var elapsedMs = (long)Number(root, "elapsedMs");
        var defaultTolerance = ParseDefaultTolerance(root["defaultTolerance"] as JsonObject);
        var unit = Text(root, "unit").Trim().ToLowerInvariant() == "inch" ? "inch" : "metric";
        return new DimensionRecognitionResult(dimensions, truncated, elapsedMs, defaultTolerance, unit);
    }

    private static DimensionRecognitionProgress ParseDimensionProgress(JsonObject root)
    {
        var sections = new List<DimensionRecognitionSectionProgress>();
        if (root["sections"] is JsonArray items)
        {
            foreach (var node in items)
            {
                if (node is not JsonObject item) continue;
                sections.Add(new DimensionRecognitionSectionProgress(
                    Text(item, "key"), (int)Number(item, "count"), Bool(item, "done")));
            }
        }

        return new DimensionRecognitionProgress(
            sections,
            (int)Number(root, "dimensionCount"),
            Bool(root, "defaultToleranceDone"),
            Text(root, "defaultToleranceLabel"),
            (long)Number(root, "elapsedMs"));
    }

    internal static DimensionToleranceRecalcResult ParseToleranceRecalc(string body)
    {
        JsonObject root;
        try
        {
            root = JsonNode.Parse(body) as JsonObject ?? throw new JsonException("Expected a JSON object.");
        }
        catch (JsonException)
        {
            throw BadDimensionResponse();
        }

        if (root["tolerances"] is not JsonArray items)
        {
            throw BadDimensionResponse();
        }

        var tolerances = new List<DimensionToleranceValue>();
        foreach (var node in items)
        {
            if (node is not JsonObject item) continue;
            tolerances.Add(new DimensionToleranceValue(
                (int)Number(item, "index"),
                Decimal(item, "upperTolerance"),
                Decimal(item, "lowerTolerance")));
        }

        var defaultTolerance = ParseDefaultTolerance(root["defaultTolerance"] as JsonObject);
        return new DimensionToleranceRecalcResult(tolerances, defaultTolerance);
    }

    private static DimensionDefaultToleranceInfo? ParseDefaultTolerance(JsonObject? obj)
    {
        if (obj is null) return null;
        var kind = Text(obj, "kind").Trim();
        if (kind.Length == 0) return null;
        var ranges = new List<DefaultToleranceRange>();
        if (obj["ranges"] is JsonArray array)
        {
            foreach (var node in array)
            {
                if (node is not JsonObject range) continue;
                ranges.Add(new DefaultToleranceRange(
                    Decimal(range, "minSize"),
                    NullableDecimal(range, "maxSize"),
                    Decimal(range, "upperTolerance"),
                    Decimal(range, "lowerTolerance")));
            }
        }
        return new DimensionDefaultToleranceInfo(
            kind, Text(obj, "source"), Text(obj, "rawText"),
            (int)Number(obj, "appliedCount"), ranges);
    }

    private static JsonObject ParseObject(string body)
    {
        try
        {
            return JsonNode.Parse(body) as JsonObject ?? throw new JsonException("Expected a JSON object.");
        }
        catch (JsonException)
        {
            throw BadResponse();
        }
    }

    private static TranslateApiException BadResponse() =>
        new("bad_response", Loc.T("The translation service returned an unexpected response."));

    private static TranslateApiException BadDimensionResponse() =>
        new("bad_response", Loc.T("The dimension recognition service returned an unexpected response."));

    private static string Text(JsonObject obj, string name) =>
        obj[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";

    private static double Number(JsonObject obj, string name) =>
        obj[name] is JsonValue v && v.TryGetValue<double>(out var d) ? d : 0;

    private static decimal Decimal(JsonObject obj, string name) =>
        obj[name] is JsonValue v && v.TryGetValue<decimal>(out var d) ? d : 0m;

    private static decimal? NullableDecimal(JsonObject obj, string name) =>
        obj[name] is JsonValue v && v.TryGetValue<decimal>(out var d) ? d : null;

    private static bool Bool(JsonObject obj, string name, bool fallback = false) =>
        obj[name] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : fallback;

    private static int? NullableInt(JsonObject obj, string name) =>
        obj[name] is JsonValue v && v.TryGetValue<double>(out var d) ? (int)d : null;
}
