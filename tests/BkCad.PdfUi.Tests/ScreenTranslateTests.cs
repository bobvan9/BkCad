using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using BkCad.App.Translate;
using BkCad.Editor;

namespace BkCad.PdfUi.Tests;

public sealed class ScreenTranslateTests
{
    // ---- ErpTranslateClient ------------------------------------------------

    private sealed class FakeHandler : HttpMessageHandler
    {
        public sealed record Call(string Method, string Path, string? Authorization, string Body, bool HasClientVersion);

        private readonly List<Call> _calls = new();

        public Func<Call, int, HttpResponseMessage> Respond { get; set; } =
            (_, _) => new HttpResponseMessage(HttpStatusCode.OK);

        public IReadOnlyList<Call> Calls => _calls;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content == null ? "" : await request.Content.ReadAsStringAsync(ct);
            var auth = request.Headers.Authorization;
            var call = new Call(
                request.Method.Method,
                request.RequestUri?.AbsolutePath ?? "",
                auth == null ? null : $"{auth.Scheme} {auth.Parameter}",
                body,
                request.Headers.Contains("X-Client-Version"));
            var index = _calls.Count;
            _calls.Add(call);
            return Respond(call, index);
        }
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string json) => new(status)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json"),
    };

    private static HttpResponseMessage Ndjson(params string[] lines) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(string.Join("\n", lines) + "\n", Encoding.UTF8, "application/x-ndjson"),
    };

    private static ErpTranslateClient Client(FakeHandler handler, string? token = "tok-1",
        Func<string, CancellationToken, Task<string?>>? renew = null, TimeSpan? timeout = null) =>
        new(new HttpClient(handler), "https://erp.test/", () => token,
            renew ?? ((_, _) => Task.FromResult<string?>(null)), timeout);

    private sealed class StallingHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            await Task.Delay(Timeout.Infinite, ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }

    [Fact]
    public async Task TranslateAsync_PostsPayloadAndParsesResult()
    {
        var handler = new FakeHandler
        {
            Respond = (_, _) => Json(HttpStatusCode.OK,
                """{"translation":"世界好。","target":"zh","engine":"doubao","engineName":"豆包翻译"}"""),
        };

        var result = await Client(handler).TranslateAsync("Hello world", "doubao");

        var call = Assert.Single(handler.Calls);
        Assert.Equal("POST", call.Method);
        Assert.Equal("/Translate/Post/Translate", call.Path);
        Assert.Equal("Bearer tok-1", call.Authorization);
        Assert.False(call.HasClientVersion);
        var body = JsonNode.Parse(call.Body)!.AsObject();
        Assert.Equal("Hello world", (string?)body["text"]);
        Assert.Equal("auto", (string?)body["target"]);
        Assert.Equal("doubao", (string?)body["engine"]);
        Assert.Equal("世界好。", result.Translation);
        Assert.Equal("zh", result.Target);
        Assert.Equal("doubao", result.Engine);
        Assert.Equal("豆包翻译", result.EngineName);
    }

    [Fact]
    public async Task TranslateAsync_WithoutEngineLetsServerPickDefault()
    {
        var handler = new FakeHandler
        {
            Respond = (_, _) => Json(HttpStatusCode.OK,
                """{"translation":"你好","target":"zh","engine":"bing","engineName":"必应"}"""),
        };

        var result = await Client(handler).TranslateAsync("Hello");

        var body = JsonNode.Parse(Assert.Single(handler.Calls).Body)!.AsObject();
        Assert.False(body.ContainsKey("engine"));
        Assert.Equal("你好", result.Translation);
        Assert.Equal("bing", result.Engine);
    }

    [Fact]
    public async Task CompareAsync_OmitsEnginesForNullAndSendsListWhenGiven()
    {
        var handler = new FakeHandler
        {
            Respond = (_, _) => Json(HttpStatusCode.OK, """
                {"results":[
                  {"engine":"bing","engineName":"Bing","ok":true,"translation":"世界好","target":"zh"},
                  {"engine":"doubao","engineName":"Doubao","ok":false,"error":{"code":"engine_unavailable","message":"missing key"}},
                  "junk"
                ]}
                """),
        };
        var client = Client(handler);

        var all = await client.CompareAsync("Hello");
        var body = JsonNode.Parse(handler.Calls[0].Body)!.AsObject();
        Assert.False(body.ContainsKey("engines"));
        Assert.Equal(2, all.Count);
        Assert.True(all[0].Ok);
        Assert.Equal("bing", all[0].Engine);
        Assert.Equal("世界好", all[0].Translation);
        Assert.Equal("zh", all[0].Target);
        Assert.Equal("", all[0].ErrorCode);
        Assert.False(all[1].Ok);
        Assert.Equal("", all[1].Translation);
        Assert.Equal("engine_unavailable", all[1].ErrorCode);
        Assert.Equal("missing key", all[1].ErrorMessage);

        await client.CompareAsync("Hello", new[] { "bing", "doubao" });
        var withList = JsonNode.Parse(handler.Calls[1].Body)!.AsObject();
        Assert.Equal(new[] { "bing", "doubao" }, withList["engines"]!.AsArray().Select(n => (string)n!).ToArray());
    }

    [Fact]
    public async Task TranslateScreenshotAsync_SendsDataUrlPngAndParsesBlocks()
    {
        var handler = new FakeHandler
        {
            Respond = (_, _) => Json(HttpStatusCode.OK, """
                {"blocks":[
                  {"left":10,"top":20,"right":110,"bottom":44,"translation":"你好","fontSizePx":14.5,"bold":true},
                  {"left":0,"top":0,"right":5,"bottom":5,"text":"raw","translation":"","fontSizePx":12,"bold":false,"textColor":16777215,"backgroundColor":0},
                  7
                ]}
                """),
        };
        var png = new byte[] { 1, 2, 3, 4 };

        var blocks = await Client(handler).TranslateScreenshotAsync(png);

        var call = Assert.Single(handler.Calls);
        Assert.Equal("/Translate/Post/Screenshot", call.Path);
        var body = JsonNode.Parse(call.Body)!.AsObject();
        Assert.Equal("data:image/png;base64," + Convert.ToBase64String(png), (string?)body["image"]);
        Assert.Equal("auto", (string?)body["target"]);
        Assert.Equal(2, blocks.Count);
        Assert.Equal(10, blocks[0].Left);
        Assert.Equal(20, blocks[0].Top);
        Assert.Equal(110, blocks[0].Right);
        Assert.Equal(44, blocks[0].Bottom);
        Assert.Equal("", blocks[0].Text);
        Assert.Equal("你好", blocks[0].Translation);
        Assert.Null(blocks[0].TextColor);
        Assert.Null(blocks[0].BackgroundColor);
        Assert.Equal(14.5f, blocks[0].FontSizePx);
        Assert.True(blocks[0].Bold);
        Assert.Equal("raw", blocks[1].Text);
        Assert.Equal(16777215, blocks[1].TextColor);
        Assert.Equal(0, blocks[1].BackgroundColor);
        Assert.False(blocks[1].Bold);
    }

    [Fact]
    public void ParseTextResult_ToleratesMissingFieldsAndRejectsMalformedBodies()
    {
        var empty = ErpTranslateClient.ParseTextResult("{}");
        Assert.Equal("", empty.Translation);
        Assert.Equal("", empty.Target);
        Assert.Equal("", empty.Engine);
        Assert.Equal("", empty.EngineName);

        foreach (var bad in new[] { "not json", "[]", "null" })
        {
            var ex = Assert.Throws<TranslateApiException>(() => ErpTranslateClient.ParseTextResult(bad));
            Assert.Equal("bad_response", ex.Code);
        }
    }

    [Fact]
    public void ParseCompareResultAndBlocks_RequireTheirArrays()
    {
        Assert.Equal("bad_response",
            Assert.Throws<TranslateApiException>(() => ErpTranslateClient.ParseCompareResult("{}")).Code);
        Assert.Equal("bad_response",
            Assert.Throws<TranslateApiException>(() => ErpTranslateClient.ParseBlocks("{}")).Code);
        Assert.Equal("bad_response",
            Assert.Throws<TranslateApiException>(() => ErpTranslateClient.ParseBlocks("[]")).Code);
        Assert.Empty(ErpTranslateClient.ParseCompareResult("""{"results":[]}"""));
        Assert.Empty(ErpTranslateClient.ParseBlocks("""{"blocks":[]}"""));
    }

    [Fact]
    public async Task Unauthorized_RenewsTokenAndRetriesOnce()
    {
        var handler = new FakeHandler
        {
            Respond = (_, index) => index == 0
                ? new HttpResponseMessage(HttpStatusCode.Unauthorized)
                : Json(HttpStatusCode.OK, """{"translation":"你好","target":"zh","engine":"bing","engineName":"Bing"}"""),
        };
        var renewed = new List<string>();
        var client = Client(handler, "tok-1", (rejected, _) =>
        {
            renewed.Add(rejected);
            return Task.FromResult<string?>("tok-2");
        });

        var result = await client.TranslateAsync("Hello");

        Assert.Equal("你好", result.Translation);
        Assert.Equal(new[] { "tok-1" }, renewed);
        Assert.Equal(2, handler.Calls.Count);
        Assert.Equal("Bearer tok-1", handler.Calls[0].Authorization);
        Assert.Equal("Bearer tok-2", handler.Calls[1].Authorization);
        Assert.Equal(handler.Calls[0].Body, handler.Calls[1].Body);
    }

    [Fact]
    public async Task Unauthorized_WhenRenewReturnsNothing_ThrowsSessionExpired()
    {
        var handler = new FakeHandler { Respond = (_, _) => new HttpResponseMessage(HttpStatusCode.Unauthorized) };
        var client = Client(handler, "tok-1");

        var ex = await Assert.ThrowsAsync<TranslateApiException>(() => client.TranslateAsync("Hello"));

        Assert.Equal("unauthorized", ex.Code);
        Assert.Equal(Loc.T("The ERP sign-in has expired. Sign in again in the ERP workspace."), ex.Message);
        Assert.Single(handler.Calls);
    }

    [Fact]
    public async Task Unauthorized_WhenRetryIsAlsoUnauthorized_ThrowsSessionExpired()
    {
        var handler = new FakeHandler { Respond = (_, _) => new HttpResponseMessage(HttpStatusCode.Unauthorized) };
        var client = Client(handler, "tok-1", (_, _) => Task.FromResult<string?>("tok-2"));

        var ex = await Assert.ThrowsAsync<TranslateApiException>(() => client.TranslateAsync("Hello"));

        Assert.Equal("unauthorized", ex.Code);
        Assert.Equal(2, handler.Calls.Count);
    }

    [Fact]
    public async Task Forbidden_ReportsAccountWithoutPermission()
    {
        var handler = new FakeHandler { Respond = (_, _) => new HttpResponseMessage(HttpStatusCode.Forbidden) };

        var ex = await Assert.ThrowsAsync<TranslateApiException>(() => Client(handler).TranslateAsync("Hello"));

        Assert.Equal("forbidden", ex.Code);
        Assert.Equal(Loc.T("This ERP account cannot use translation."), ex.Message);
    }

    [Fact]
    public async Task ErrorEnvelope_IsSurfaced()
    {
        var handler = new FakeHandler
        {
            Respond = (_, _) => Json(HttpStatusCode.BadGateway,
                """{"error":{"code":"translate_failed","message":"没有识别到需要翻译的文字，请重新框选一块带文字的区域。"}}"""),
        };

        var ex = await Assert.ThrowsAsync<TranslateApiException>(() => Client(handler).TranslateAsync("Hello"));

        Assert.Equal("translate_failed", ex.Code);
        Assert.Equal("没有识别到需要翻译的文字，请重新框选一块带文字的区域。", ex.Message);
    }

    [Fact]
    public async Task ErrorWithoutEnvelope_FallsBackToHttpStatus()
    {
        var handler = new FakeHandler { Respond = (_, _) => new HttpResponseMessage(HttpStatusCode.InternalServerError) };

        var ex = await Assert.ThrowsAsync<TranslateApiException>(() => Client(handler).TranslateAsync("Hello"));

        Assert.Equal("http_500", ex.Code);
        Assert.Equal(Loc.F("The translation service returned HTTP {0}.", 500), ex.Message);
    }

    [Fact]
    public async Task MissingToken_ReportsNotSignedInWithoutCallingTheApi()
    {
        var handler = new FakeHandler();

        var ex = await Assert.ThrowsAsync<TranslateApiException>(() => Client(handler, null).TranslateAsync("Hello"));

        Assert.Equal("not_signed_in", ex.Code);
        Assert.Equal(Loc.T("Sign in to the ERP workspace first to use translation."), ex.Message);
        Assert.Empty(handler.Calls);
    }

    [Fact]
    public async Task RecognizeDimensionsAsync_PostsPageAndParsesDimensions()
    {
        var handler = new FakeHandler
        {
            Respond = (_, _) => Json(HttpStatusCode.OK, """
                {"dimensions":[
                  {"left":10,"top":20,"right":110,"bottom":44,"type":9,"typeName":"直径","isNumeric":true,
                   "nominalText":"直径","nominalValue":25.4,"upperTolerance":0.05,"lowerTolerance":0.02,
                   "inspectTool":101,"importance":2,"isActive":true,"remarks":"重点","changeLog":"","rawText":"Ø25.4"},
                  {"left":5,"top":6,"right":7,"bottom":8,"type":1,"isNumeric":false,"nominalText":"Ra3.2","rawText":"Ra3.2"},
                  "junk"
                ],"truncated":true,"elapsedMs":1234,"unit":"inch",
                 "defaultTolerance":{"kind":"ISO2768F","source":"drawing","rawText":"未注公差按 ISO 2768-f",
                   "appliedCount":3,"ranges":[
                     {"minSize":0,"maxSize":6,"upperTolerance":0.05,"lowerTolerance":0.05},
                     {"minSize":6,"maxSize":null,"upperTolerance":0.1,"lowerTolerance":0.1}
                   ]}}
                """),
        };
        var png = new byte[] { 1, 2, 3, 4 };

        var result = await Client(handler).RecognizeDimensionsAsync(png, 2, "图纸.pdf");

        var call = Assert.Single(handler.Calls);
        Assert.Equal("POST", call.Method);
        Assert.Equal("/BkCad/Post/DimensionRecognize", call.Path);
        Assert.Equal("Bearer tok-1", call.Authorization);
        Assert.False(call.HasClientVersion);
        var body = JsonNode.Parse(call.Body)!.AsObject();
        Assert.Equal("data:image/png;base64," + Convert.ToBase64String(png), (string?)body["image"]);
        Assert.Equal(2, (int?)body["page"]);
        Assert.Equal("图纸.pdf", (string?)body["fileName"]);
        Assert.True((bool?)body["stream"]);

        Assert.True(result.Truncated);
        Assert.Equal(1234, result.ElapsedMs);
        Assert.Equal("inch", result.Unit);
        Assert.Equal(2, result.Dimensions.Count);
        var first = result.Dimensions[0];
        Assert.Equal(10, first.Left);
        Assert.Equal(20, first.Top);
        Assert.Equal(110, first.Right);
        Assert.Equal(44, first.Bottom);
        Assert.Equal(9, first.Type);
        Assert.Equal("直径", first.TypeName);
        Assert.True(first.IsNumeric);
        Assert.Equal(25.4m, first.NominalValue);
        Assert.Equal(0.05m, first.UpperTolerance);
        Assert.Equal(0.02m, first.LowerTolerance);
        Assert.Equal(101, first.InspectTool);
        Assert.Equal(2, first.Importance);
        Assert.True(first.IsActive);
        Assert.Equal("重点", first.Remarks);
        Assert.Equal("Ø25.4", first.RawText);
        var second = result.Dimensions[1];
        Assert.False(second.IsNumeric);
        Assert.Equal("Ra3.2", second.NominalText);
        Assert.Equal(0m, second.NominalValue);
        Assert.True(second.IsActive);
        var tolerance = result.DefaultTolerance;
        Assert.NotNull(tolerance);
        Assert.Equal("ISO2768F", tolerance!.Kind);
        Assert.Equal("drawing", tolerance.Source);
        Assert.Equal("未注公差按 ISO 2768-f", tolerance.RawText);
        Assert.Equal(3, tolerance.AppliedCount);
        Assert.Equal(2, tolerance.Ranges.Count);
        Assert.Equal(0m, tolerance.Ranges[0].MinSize);
        Assert.Equal(6m, tolerance.Ranges[0].MaxSize);
        Assert.Equal(0.05m, tolerance.Ranges[0].UpperTolerance);
        Assert.Equal(0.05m, tolerance.Ranges[0].LowerTolerance);
        Assert.Equal(6m, tolerance.Ranges[1].MinSize);
        Assert.Null(tolerance.Ranges[1].MaxSize);
        Assert.Equal(0.1m, tolerance.Ranges[1].UpperTolerance);
        Assert.Equal(0.1m, tolerance.Ranges[1].LowerTolerance);
    }

    [Fact]
    public async Task RecognizeDimensionsAsync_StreamsProgressHintsAndParsesFinalResult()
    {
        var handler = new FakeHandler
        {
            Respond = (_, _) => Ndjson(
                """{"type":"progress","sections":[{"key":"defaultTolerance","count":0,"done":true},{"key":"surfaceRoughness","count":1,"done":true}],"dimensionCount":0,"defaultToleranceDone":true,"defaultToleranceLabel":"ISO 2768-M","elapsedMs":120}""",
                "",
                """{"type":"progress","sections":[{"key":"defaultTolerance","count":0,"done":true},{"key":"surfaceRoughness","count":1,"done":true},{"key":"hole","count":2,"done":false}],"dimensionCount":1,"defaultToleranceDone":true,"defaultToleranceLabel":"ISO 2768-M","elapsedMs":240}""",
                """{"type":"result","result":{"dimensions":[{"left":1,"top":2,"right":3,"bottom":4,"type":6,"typeName":"内径","isNumeric":true,"nominalText":"Ø10","nominalValue":10,"upperTolerance":0.1,"lowerTolerance":0.1,"inspectTool":101,"importance":1,"isActive":true,"remarks":"","changeLog":"","rawText":"Ø10"},{"left":5,"top":6,"right":7,"bottom":8,"type":1,"isNumeric":false,"nominalText":"Ra3.2","rawText":"Ra3.2"}],"truncated":false,"elapsedMs":510,"defaultTolerance":{"kind":"ISO2768M","source":"drawing","rawText":"未注公差按 ISO 2768-m","appliedCount":1,"ranges":[]}}}"""),
        };
        var hints = new List<DimensionRecognitionProgress>();

        var result = await Client(handler).RecognizeDimensionsAsync(
            new byte[] { 1 }, 3, "b.pdf", hint => hints.Add(hint));

        var body = JsonNode.Parse(Assert.Single(handler.Calls).Body)!.AsObject();
        Assert.True((bool?)body["stream"]);
        Assert.Equal(2, hints.Count);
        Assert.True(hints[0].DefaultToleranceDone);
        Assert.Equal("ISO 2768-M", hints[0].DefaultToleranceLabel);
        Assert.Equal(0, hints[0].DimensionCount);
        Assert.Equal(2, hints[0].Sections.Count);
        Assert.Equal("surfaceRoughness", hints[0].Sections[1].Key);
        Assert.Equal(1, hints[0].Sections[1].Count);
        Assert.True(hints[0].Sections[1].Done);
        Assert.Equal(120, hints[0].ElapsedMs);
        Assert.Equal(1, hints[1].DimensionCount);
        Assert.Equal("hole", hints[1].Sections[2].Key);
        Assert.Equal(2, hints[1].Sections[2].Count);
        Assert.False(hints[1].Sections[2].Done);
        Assert.Equal(240, hints[1].ElapsedMs);

        Assert.Equal(2, result.Dimensions.Count);
        Assert.Equal(6, result.Dimensions[0].Type);
        Assert.Equal(10m, result.Dimensions[0].NominalValue);
        Assert.Equal("Ra3.2", result.Dimensions[1].NominalText);
        Assert.Equal(510, result.ElapsedMs);
        Assert.Equal("metric", result.Unit);
        Assert.Equal("ISO2768M", result.DefaultTolerance!.Kind);
    }

    [Fact]
    public async Task RecognizeDimensionsAsync_StreamErrorEventBecomesApiException()
    {
        var handler = new FakeHandler
        {
            Respond = (_, _) => Ndjson(
                """{"type":"progress","sections":[],"dimensionCount":0,"defaultToleranceDone":false,"defaultToleranceLabel":"","elapsedMs":10}""",
                """{"type":"error","error":{"code":"recognize_failed","message":"大模型暂时不可用"}}"""),
        };
        var hints = 0;

        var ex = await Assert.ThrowsAsync<TranslateApiException>(() =>
            Client(handler).RecognizeDimensionsAsync(
                new byte[] { 1 }, 1, "a.pdf", _ => hints++));

        Assert.Equal("recognize_failed", ex.Code);
        Assert.Equal("大模型暂时不可用", ex.Message);
        Assert.Equal(1, hints);
    }

    [Fact]
    public async Task RecognizeDimensionsAsync_ProgressCallbackFailureDoesNotBreakRecognition()
    {
        var handler = new FakeHandler
        {
            Respond = (_, _) => Ndjson(
                """{"type":"progress","sections":[],"dimensionCount":0,"defaultToleranceDone":true,"defaultToleranceLabel":"ISO 2768-M","elapsedMs":10}""",
                """{"type":"result","result":{"dimensions":[{"type":1,"nominalText":"Ra3.2"}],"truncated":false,"elapsedMs":5}}"""),
        };

        var result = await Client(handler).RecognizeDimensionsAsync(
            new byte[] { 1 }, 1, "a.pdf", _ => throw new InvalidOperationException("hint failed"));

        var dimension = Assert.Single(result.Dimensions);
        Assert.Equal(1, dimension.Type);
        Assert.Equal("Ra3.2", dimension.NominalText);
    }

    [Fact]
    public async Task RecognizeDimensionsAsync_StreamUnauthorizedRenewsAndRetries()
    {
        var handler = new FakeHandler
        {
            Respond = (_, index) => index == 0
                ? new HttpResponseMessage(HttpStatusCode.Unauthorized)
                : Ndjson(
                    """{"type":"result","result":{"dimensions":[{"type":1,"nominalText":"Ra3.2"}],"truncated":false,"elapsedMs":5}}"""),
        };
        var client = Client(handler, "tok-1", (_, _) => Task.FromResult<string?>("tok-2"));

        var result = await client.RecognizeDimensionsAsync(new byte[] { 1 }, 1, "a.pdf");

        Assert.Single(result.Dimensions);
        Assert.Equal(2, handler.Calls.Count);
        Assert.Equal("Bearer tok-1", handler.Calls[0].Authorization);
        Assert.Equal("Bearer tok-2", handler.Calls[1].Authorization);
    }

    [Fact]
    public async Task RecalculateDimensionTolerancesAsync_PostsDimensionsAndParsesTolerances()
    {
        var handler = new FakeHandler
        {
            Respond = (_, _) => Json(HttpStatusCode.OK, """
                {"tolerances":[
                  {"index":0,"upperTolerance":0.2,"lowerTolerance":0.2},
                  {"index":5,"upperTolerance":0.05,"lowerTolerance":0.01},
                  "junk"
                ],
                 "defaultTolerance":{"kind":"ISO2768M","source":"drawing","rawText":"未注公差按 ISO 2768-m",
                   "appliedCount":2,"ranges":[]}}
                """),
        };
        var dimensions = new[]
        {
            new DimensionToleranceRecalcItem(0, 2, true, 25m, 0.5m, 0.5m),
            new DimensionToleranceRecalcItem(5, 9, true, 10m, 0.01m, 0m),
        };
        var declaration = new DimensionDefaultToleranceDeclaration(
            "ISO2768M", "未注公差按 ISO 2768-m");

        var result = await Client(handler).RecalculateDimensionTolerancesAsync(dimensions, declaration);

        var call = Assert.Single(handler.Calls);
        Assert.Equal("POST", call.Method);
        Assert.Equal("/BkCad/Post/DimensionRecalcTolerance", call.Path);
        Assert.Equal("Bearer tok-1", call.Authorization);
        Assert.False(call.HasClientVersion);
        var body = JsonNode.Parse(call.Body)!.AsObject();
        var items = body["dimensions"]!.AsArray();
        Assert.Equal(2, items.Count);
        Assert.Equal(0, (int)items[0]!["index"]!);
        Assert.Equal(2, (int)items[0]!["type"]!);
        Assert.True((bool)items[0]!["isNumeric"]!);
        Assert.Equal(25m, (decimal)items[0]!["nominalValue"]!);
        Assert.Equal(0.5m, (decimal)items[0]!["upperTolerance"]!);
        Assert.Equal(0.5m, (decimal)items[0]!["lowerTolerance"]!);
        var requestedDefault = body["drawingDefaultTolerance"]!.AsObject();
        Assert.Equal("ISO2768M", (string?)requestedDefault["kind"]);
        Assert.Equal("未注公差按 ISO 2768-m", (string?)requestedDefault["rawText"]);
        Assert.Empty(requestedDefault["ranges"]!.AsArray());

        Assert.Equal(2, result.Tolerances.Count);
        Assert.Equal(0, result.Tolerances[0].Index);
        Assert.Equal(0.2m, result.Tolerances[0].UpperTolerance);
        Assert.Equal(0.2m, result.Tolerances[0].LowerTolerance);
        Assert.Equal(5, result.Tolerances[1].Index);
        Assert.Equal(0.05m, result.Tolerances[1].UpperTolerance);
        Assert.Equal(0.01m, result.Tolerances[1].LowerTolerance);
        Assert.NotNull(result.DefaultTolerance);
        Assert.Equal("ISO2768M", result.DefaultTolerance!.Kind);
        Assert.Equal("drawing", result.DefaultTolerance.Source);
        Assert.Equal(2, result.DefaultTolerance.AppliedCount);
    }

    [Fact]
    public void ParseToleranceRecalc_HandlesRangesAndRejectsMissingArray()
    {
        var parsed = ErpTranslateClient.ParseToleranceRecalc("""
            {"tolerances":[],"defaultTolerance":{"kind":"TABLE","source":"drawing","rawText":"公差表",
             "appliedCount":0,"ranges":[{"minSize":0,"maxSize":6,"upperTolerance":0.05,"lowerTolerance":0.05},
             {"minSize":6,"maxSize":null,"upperTolerance":0.1,"lowerTolerance":0.1}]}}
            """);
        Assert.Empty(parsed.Tolerances);
        Assert.NotNull(parsed.DefaultTolerance);
        Assert.Equal(2, parsed.DefaultTolerance!.Ranges.Count);
        Assert.Equal(6m, parsed.DefaultTolerance.Ranges[0].MaxSize);
        Assert.Null(parsed.DefaultTolerance.Ranges[1].MaxSize);

        foreach (var bad in new[] { "not json", "[]", "null", "{}", """{"tolerances":{}}""" })
        {
            var ex = Assert.Throws<TranslateApiException>(() => ErpTranslateClient.ParseToleranceRecalc(bad));
            Assert.Equal("bad_response", ex.Code);
            Assert.Equal(Loc.T("The dimension recognition service returned an unexpected response."), ex.Message);
        }
    }

    [Fact]
    public void ParseDimensions_MissingOrBlankDefaultToleranceIsNull()
    {
        var missing = ErpTranslateClient.ParseDimensions("""{"dimensions":[]}""");
        Assert.Null(missing.DefaultTolerance);

        var blank = ErpTranslateClient.ParseDimensions("""
            {"dimensions":[],"defaultTolerance":{"kind":"  ","source":"drawing","ranges":[]}}
            """);
        Assert.Null(blank.DefaultTolerance);
    }

    [Fact]
    public void ParseDimensions_MalformedOrMissingArrayIsBadResponse()
    {
        foreach (var bad in new[] { "not json", "[]", "null", "{}", """{"dimensions":{}}""" })
        {
            var ex = Assert.Throws<TranslateApiException>(() => ErpTranslateClient.ParseDimensions(bad));
            Assert.Equal("bad_response", ex.Code);
            Assert.Equal(Loc.T("The dimension recognition service returned an unexpected response."), ex.Message);
        }

        var empty = ErpTranslateClient.ParseDimensions("""{"dimensions":[]}""");
        Assert.Empty(empty.Dimensions);
        Assert.False(empty.Truncated);
        Assert.Equal(0, empty.ElapsedMs);
    }

    [Fact]
    public async Task RecognizeDimensionsAsync_UsesDimensionMessagesForErrorsAndMissingSignIn()
    {
        var missing = new FakeHandler();
        var notSignedIn = await Assert.ThrowsAsync<TranslateApiException>(() =>
            Client(missing, null).RecognizeDimensionsAsync(new byte[] { 1 }, 1, "a.pdf"));
        Assert.Equal("not_signed_in", notSignedIn.Code);
        Assert.Equal(Loc.T("Sign in to the ERP workspace first to use dimension recognition."), notSignedIn.Message);

        var forbidden = new FakeHandler { Respond = (_, _) => new HttpResponseMessage(HttpStatusCode.Forbidden) };
        var noPermission = await Assert.ThrowsAsync<TranslateApiException>(() =>
            Client(forbidden).RecognizeDimensionsAsync(new byte[] { 1 }, 1, "a.pdf"));
        Assert.Equal("forbidden", noPermission.Code);
        Assert.Equal(Loc.T("This ERP account cannot use dimension recognition."), noPermission.Message);

        var failing = new FakeHandler { Respond = (_, _) => new HttpResponseMessage(HttpStatusCode.InternalServerError) };
        var http = await Assert.ThrowsAsync<TranslateApiException>(() =>
            Client(failing).RecognizeDimensionsAsync(new byte[] { 1 }, 1, "a.pdf"));
        Assert.Equal("http_500", http.Code);
        Assert.Equal(Loc.F("The dimension recognition service returned HTTP {0}.", 500), http.Message);
    }

    [Fact]
    public async Task RecognizeDimensionsAsync_ReportsTimeoutInsteadOfHanging()
    {
        var client = new ErpTranslateClient(
            new HttpClient(new StallingHandler()), "https://erp.test/", () => "tok-1",
            (_, _) => Task.FromResult<string?>(null), TimeSpan.FromMilliseconds(200));

        var ex = await Assert.ThrowsAsync<TranslateApiException>(() =>
            client.RecognizeDimensionsAsync(new byte[] { 1 }, 1, "a.pdf"));

        Assert.Equal("timeout", ex.Code);
        Assert.Equal(Loc.F("Dimension recognition timed out after {0} seconds. Please try again later.", 1), ex.Message);
    }

    [Fact]
    public void Shared_Client_UsesDefaultRequestTimeout()
    {
        var field = typeof(ErpTranslateClient).GetField("_requestTimeout",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        Assert.NotNull(field);
        Assert.Equal(TimeSpan.FromSeconds(120), (TimeSpan)field!.GetValue(ErpTranslateClient.Shared)!);
    }

    [Fact]
    public async Task RecognizeDimensionsAsync_CallerCancellationPropagates()
    {
        var client = new ErpTranslateClient(
            new HttpClient(new StallingHandler()), "https://erp.test/", () => "tok-1",
            (_, _) => Task.FromResult<string?>(null), TimeSpan.FromSeconds(30));
        using var cts = new CancellationTokenSource(50);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            client.RecognizeDimensionsAsync(new byte[] { 1 }, 1, "a.pdf", cts.Token));
    }

    // ---- Engine names and result formatting --------------------------------

    [Fact]
    public void TranslateEngines_NameOf_LocalizesKnownIdsAndFallsBackToServerName()
    {
        Assert.Equal(Loc.T("Bing Translate (free)"), TranslateEngines.NameOf("bing", "ignored"));
        Assert.Equal(Loc.T("Microsoft Translate (Azure)"), TranslateEngines.NameOf("microsoft"));
        Assert.Equal(Loc.T("Xfyun Translate (new)"), TranslateEngines.NameOf("xfyun"));
        Assert.Equal(Loc.T("Doubao (Volcano Ark)"), TranslateEngines.NameOf("doubao"));
        Assert.Equal("Custom", TranslateEngines.NameOf("custom", "Custom"));
        Assert.Equal("", TranslateEngines.NameOf("custom"));
    }

    [Fact]
    public void FormatCompare_ListsEachEngineWithTranslationOrFailure()
    {
        var items = new[]
        {
            new TranslateResultItem("bing", "B", true, "世界好", "zh", "", ""),
            new TranslateResultItem("doubao", "D", false, "", "", "engine_unavailable", "missing key"),
            new TranslateResultItem("custom", "Custom Engine", true, "Hi", "en", "", ""),
            new TranslateResultItem("mystery", "", true, "Yo", "en", "", ""),
        };

        var text = OnlineTranslateWindow.FormatCompare(items);

        var expected = string.Join("\n\n",
            $"{Loc.T("Bing Translate (free)")}\n世界好",
            $"{Loc.T("Doubao (Volcano Ark)")}\n{Loc.T("Failed")}: missing key",
            "Custom Engine\nHi",
            "mystery\nYo");
        Assert.Equal(expected, text);
    }

    [Fact]
    public void ResultStatus_NamesEngineAndTargetLanguage()
    {
        Assert.Equal($"{Loc.T("Doubao (Volcano Ark)")} → English",
            OnlineTranslateWindow.ResultStatus(new TranslateTextResult("x", "en", "doubao", "ignored")));
        Assert.Equal($"{Loc.T("Microsoft Translate (Azure)")} → 中文",
            OnlineTranslateWindow.ResultStatus(new TranslateTextResult("x", "zh", "microsoft", "")));
        Assert.Equal("Custom", OnlineTranslateWindow.ResultStatus(new TranslateTextResult("x", "", "custom", "Custom")));
        Assert.Equal("", OnlineTranslateWindow.ResultStatus(new TranslateTextResult("x", "en", "custom", "")));
    }

    [Fact]
    public void LanguageName_FormatsKnownAndCultureCodes()
    {
        Assert.Equal("", OnlineTranslateWindow.LanguageName(""));
        Assert.Equal("中文", OnlineTranslateWindow.LanguageName("zh"));
        Assert.Equal("中文", OnlineTranslateWindow.LanguageName("ZH"));
        Assert.Equal("繁體中文", OnlineTranslateWindow.LanguageName("zh-Hant"));
        Assert.Equal("English", OnlineTranslateWindow.LanguageName("en"));
        Assert.Equal(CultureInfo.GetCultureInfo("ja").NativeName, OnlineTranslateWindow.LanguageName("ja"));
    }

    // ---- ScreenTranslator --------------------------------------------------

    [Fact]
    public void ErrorText_MapsKnownExceptions()
    {
        Assert.Equal("nope", ScreenTranslator.ErrorText(new TranslateApiException("translate_failed", "nope")));
        Assert.Equal(Loc.T("The request timed out."), ScreenTranslator.ErrorText(new TaskCanceledException()));
        Assert.Equal(Loc.T("The request timed out."), ScreenTranslator.ErrorText(new OperationCanceledException()));
        Assert.Equal(Loc.T("Could not reach the translation service. Check the network connection."),
            ScreenTranslator.ErrorText(new HttpRequestException("HTTP 400")));
        Assert.Equal(Loc.T("Translation failed."), ScreenTranslator.ErrorText(new InvalidOperationException("Unexpected translation response.")));
    }

    // ---- HotkeyGesture -----------------------------------------------------

    [Fact]
    public void DefaultHotkey_IsAltD()
    {
        var def = ScreenTranslateHotkey.Default;
        Assert.Equal(HotkeyGesture.ModAlt, def.Modifiers);
        Assert.Equal(0x44u, def.Key);
        Assert.Equal("Alt+D", def.Format());
        Assert.True(def.IsValid);
        Assert.Equal(ScreenTranslateHotkey.Default, ScreenTranslateHotkey.Current);
    }

    [Theory]
    [InlineData("Alt+D", "Alt+D")]
    [InlineData("alt+d", "Alt+D")]
    [InlineData("Ctrl+Alt+T", "Ctrl+Alt+T")]
    [InlineData("shift+ctrl+s", "Ctrl+Shift+S")]
    [InlineData("Win+Space", "Win+Space")]
    [InlineData("Ctrl+Shift+Win+F12", "Ctrl+Shift+Win+F12")]
    [InlineData("Alt+F24", "Alt+F24")]
    [InlineData("Alt+Num5", "Alt+Num5")]
    [InlineData("Ctrl+;", "Ctrl+;")]
    [InlineData("Ctrl+=", "Ctrl+=")]
    [InlineData("Ctrl+PageDown", "Ctrl+PageDown")]
    [InlineData("Ctrl+Backspace", "Ctrl+Backspace")]
    public void TryParse_RoundTrips(string text, string expected)
    {
        Assert.True(HotkeyGesture.TryParse(text, out var g));
        Assert.True(g.IsValid);
        Assert.Equal(expected, g.Format());
        Assert.True(HotkeyGesture.TryParse(g.Format(), out var again));
        Assert.Equal(g, again);
    }

    [Fact]
    public void Format_OrdersModifiersCtrlAltShiftWin()
    {
        var g = new HotkeyGesture(HotkeyGesture.ModWin | HotkeyGesture.ModShift | HotkeyGesture.ModAlt | HotkeyGesture.ModControl, 0x54);
        Assert.Equal("Ctrl+Alt+Shift+Win+T", g.Format());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("D")]
    [InlineData("Shift+D")]
    [InlineData("Alt")]
    [InlineData("Alt+Alt")]
    [InlineData("Ctrl+")]
    [InlineData("Ctrl+Foo")]
    [InlineData("Meta+D")]
    [InlineData("Ctrl+F25")]
    [InlineData("Ctrl+F0")]
    public void TryParse_RejectsIncompleteOrModifierOnlyShortcuts(string? text)
    {
        Assert.False(HotkeyGesture.TryParse(text, out _));
    }

    [Theory]
    [InlineData(HotkeyGesture.ModAlt, 0x44u, true)]
    [InlineData(HotkeyGesture.ModControl | HotkeyGesture.ModShift, 0x70u, true)]
    [InlineData(HotkeyGesture.ModWin, 0x20u, true)]
    [InlineData(HotkeyGesture.ModShift, 0x41u, false)]
    [InlineData(HotkeyGesture.ModAlt, 0x12u, false)] // Alt alone is a modifier, not a key
    [InlineData(HotkeyGesture.ModAlt, 0x00u, false)]
    [InlineData(HotkeyGesture.ModAlt, 0xFFu, false)] // unknown key code
    [InlineData(0u, 0x44u, false)]
    public void IsValid_RequiresModifierAndKnownKey(uint modifiers, uint key, bool expected)
    {
        Assert.Equal(expected, new HotkeyGesture(modifiers, key).IsValid);
    }

    [Fact]
    public void CommitEdit_RejectsInvalidGestureAndAcceptsUnchangedCurrent()
    {
        Assert.False(ScreenTranslateHotkey.CommitEdit(new HotkeyGesture(HotkeyGesture.ModShift, 0x41)));
        Assert.True(ScreenTranslateHotkey.CommitEdit(ScreenTranslateHotkey.Default));
        Assert.Equal(ScreenTranslateHotkey.Default, ScreenTranslateHotkey.Current);
        Assert.True(ScreenTranslateHotkey.CurrentAvailable);
    }
}
