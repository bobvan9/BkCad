using System.Drawing.Imaging;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using BkCad.App.Chrome;
using BkCad.App.Translate;
using BkCad.Editor;

namespace BkCad.PdfUi.Tests;

public sealed class TranslateCoreTests
{
    private sealed class RecordingHandler : HttpMessageHandler
    {
        public sealed record Call(string Method, string Path, string? Authorization, string Body);

        private readonly List<Call> _calls = new();

        public Func<Call, int, HttpResponseMessage> Respond { get; set; } =
            (_, _) => new HttpResponseMessage(HttpStatusCode.OK);

        public IReadOnlyList<Call> Calls
        {
            get { lock (_calls) return _calls.ToList(); }
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content == null ? "" : await request.Content.ReadAsStringAsync(ct);
            var auth = request.Headers.Authorization;
            var call = new Call(
                request.Method.Method,
                request.RequestUri?.AbsolutePath ?? "",
                auth == null ? null : $"{auth.Scheme} {auth.Parameter}",
                body);
            int index;
            lock (_calls)
            {
                index = _calls.Count;
                _calls.Add(call);
            }
            return Respond(call, index);
        }
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string json) => new(status)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json"),
    };

    private static ErpTranslateClient Client(RecordingHandler handler) =>
        new(new HttpClient(handler), "https://erp.test/", () => "tok-1", (_, _) => Task.FromResult<string?>(null));

    private sealed class DataDirScope : IDisposable
    {
        private readonly string? _old;

        public DataDirScope()
        {
            _old = Environment.GetEnvironmentVariable("BKCad_DATA");
            Dir = Path.Combine(Path.GetTempPath(), "BkCad.Translate.Tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Dir);
            Environment.SetEnvironmentVariable("BKCad_DATA", Dir);
        }

        public string Dir { get; }

        public void Dispose()
        {
            Environment.SetEnvironmentVariable("BKCad_DATA", _old);
            try { Directory.Delete(Dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    // ---- ErpTranslateClient.GetEngines / ParseEngines -----------------------

    [Fact]
    public async Task GetEngines_RequestsMetadataAndParsesEnginesAndTargets()
    {
        var handler = new RecordingHandler
        {
            Respond = (_, _) => Json(HttpStatusCode.OK, """
                {
                  "default": "bing",
                  "engines": [
                    {"id":"bing","name":"Bing","available":true,"reason":""},
                    {"id":"microsoft","name":"Microsoft","available":false,"reason":"Azure key missing"},
                    {"id":"noflags","name":"No flags"},
                    {"id":"","name":"blank id"},
                    "junk"
                  ],
                  "targets": [
                    {"code":"zh","name":"Chinese"},
                    {"code":"en","name":"English"},
                    {"code":"","name":"blank code"},
                    7
                  ]
                }
                """),
        };

        var payload = await Client(handler).GetEnginesAsync();

        var call = Assert.Single(handler.Calls);
        Assert.Equal("GET", call.Method);
        Assert.Equal("/Translate/Get/Engines", call.Path);
        Assert.Equal("Bearer tok-1", call.Authorization);
        Assert.Equal("", call.Body);
        Assert.Equal("bing", payload.Default);
        Assert.Equal(3, payload.Engines.Count);
        Assert.Equal(new TranslateEngineInfo("bing", "Bing", true, ""), payload.Engines[0]);
        Assert.Equal(new TranslateEngineInfo("microsoft", "Microsoft", false, "Azure key missing"), payload.Engines[1]);
        Assert.Equal(new TranslateEngineInfo("noflags", "No flags", false, ""), payload.Engines[2]);
        Assert.Equal(2, payload.Targets.Count);
        Assert.Equal(new TranslateTargetInfo("zh", "Chinese"), payload.Targets[0]);
        Assert.Equal(new TranslateTargetInfo("en", "English"), payload.Targets[1]);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("not json")]
    [InlineData("""{"engines":{}}""")]
    [InlineData("""{"targets":[]}""")]
    [InlineData("""{"engines":[]}""")]
    public void ParseEngines_RejectsBodiesWithoutEngineAndTargetArrays(string body)
    {
        var ex = Assert.Throws<TranslateApiException>(() => ErpTranslateClient.ParseEngines(body));
        Assert.Equal("bad_response", ex.Code);
    }

    // ---- ScreenshotTranslateClient routing ---------------------------------

    [Theory]
    [InlineData("doubao", true)]
    [InlineData(" DOUBAO ", true)]
    [InlineData("Doubao", true)]
    [InlineData("bing", false)]
    [InlineData("microsoft", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    [InlineData("doubao2", false)]
    public void IsVisionEngine_MatchesDoubaoOnly(string? engine, bool expected)
    {
        Assert.Equal(expected, ScreenshotTranslateClient.IsVisionEngine(engine));
    }

    [Fact]
    public async Task Screenshot_DoubaoUploadsPngAndSkipsLocalOcr()
    {
        var handler = new RecordingHandler
        {
            Respond = (_, _) => Json(HttpStatusCode.OK,
                """{"blocks":[{"left":1,"top":2,"right":3,"bottom":4,"translation":"Hi"}]}"""),
        };
        var phases = new List<TranslateWaitPhase>();
        var recognized = 0;
        using var crop = new Bitmap(4, 4);

        var blocks = await ScreenshotTranslateClient.TranslateAsync(
            crop, " Doubao ", "en", CancellationToken.None,
            phases.Add,
            (_, _) =>
            {
                recognized++;
                return Task.FromResult("should not run");
            },
            Client(handler));

        Assert.Equal(0, recognized);
        Assert.Equal(new[] { TranslateWaitPhase.WaitingResponse }, phases);
        var call = Assert.Single(handler.Calls);
        Assert.Equal("POST", call.Method);
        Assert.Equal("/Translate/Post/Screenshot", call.Path);
        var body = JsonNode.Parse(call.Body)!.AsObject();
        var image = (string?)body["image"];
        Assert.NotNull(image);
        Assert.StartsWith("data:image/png;base64,", image);
        var png = Convert.FromBase64String(image!["data:image/png;base64,".Length..]);
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, png.Take(4).ToArray());
        Assert.Equal("en", (string?)body["target"]);
        var block = Assert.Single(blocks);
        Assert.Equal(1, block.Left);
        Assert.Equal("Hi", block.Translation);
    }

    [Fact]
    public async Task Screenshot_NonDoubaoRecognizesLocallyThenSendsOnlyText()
    {
        var handler = new RecordingHandler
        {
            Respond = (_, _) => Json(HttpStatusCode.OK,
                """{"translation":"你好","target":"zh","engine":"bing","engineName":"Bing"}"""),
        };
        var phases = new List<TranslateWaitPhase>();
        var crops = new List<Bitmap>();
        using var crop = new Bitmap(6, 5);

        var blocks = await ScreenshotTranslateClient.TranslateAsync(
            crop, " BING ", "auto", CancellationToken.None,
            phases.Add,
            (bitmap, _) =>
            {
                crops.Add(bitmap);
                return Task.FromResult("Hello");
            },
            Client(handler));

        Assert.Equal(new[] { TranslateWaitPhase.Recognizing, TranslateWaitPhase.WaitingResponse }, phases);
        Assert.Same(crop, Assert.Single(crops));
        var call = Assert.Single(handler.Calls);
        Assert.Equal("POST", call.Method);
        Assert.Equal("/Translate/Post/Translate", call.Path);
        var body = JsonNode.Parse(call.Body)!.AsObject();
        Assert.Equal("Hello", (string?)body["text"]);
        Assert.Equal("bing", (string?)body["engine"]);
        Assert.Equal("auto", (string?)body["target"]);
        var block = Assert.Single(blocks);
        Assert.Equal(new TranslateBlock(0, 0, 1000, 1000, "Hello", "你好", null, 0f, false, null), block);
    }

    [Fact]
    public async Task Screenshot_BlankEngineRoutesThroughOcrAndOmitsEngine()
    {
        var handler = new RecordingHandler
        {
            Respond = (_, _) => Json(HttpStatusCode.OK,
                """{"translation":"你好","target":"zh","engine":"doubao","engineName":"Doubao"}"""),
        };
        using var crop = new Bitmap(2, 2);

        await ScreenshotTranslateClient.TranslateAsync(
            crop, "   ", "auto", CancellationToken.None,
            recognizer: (_, _) => Task.FromResult("Hello"),
            client: Client(handler));

        var body = JsonNode.Parse(Assert.Single(handler.Calls).Body)!.AsObject();
        Assert.False(body.ContainsKey("engine"));
    }

    [Fact]
    public async Task Screenshot_OcrFailureIsReportedWithoutCallingTheApi()
    {
        var handler = new RecordingHandler();
        var phases = new List<TranslateWaitPhase>();
        using var crop = new Bitmap(2, 2);

        var ex = await Assert.ThrowsAsync<TranslateApiException>(() =>
            ScreenshotTranslateClient.TranslateAsync(
                crop, "bing", "auto", CancellationToken.None,
                phases.Add,
                (_, _) => throw new InvalidOperationException("model missing"),
                Client(handler)));

        Assert.Equal("ocr_failed", ex.Code);
        Assert.Equal(Loc.F("Local OCR failed: {0}", "model missing"), ex.Message);
        Assert.Equal(new[] { TranslateWaitPhase.Recognizing }, phases);
        Assert.Empty(handler.Calls);
    }

    [Fact]
    public async Task Screenshot_NoRecognizedTextThrowsNoTextWithoutCallingTheApi()
    {
        var handler = new RecordingHandler();
        using var crop = new Bitmap(2, 2);

        var ex = await Assert.ThrowsAsync<TranslateApiException>(() =>
            ScreenshotTranslateClient.TranslateAsync(
                crop, "microsoft", "auto", CancellationToken.None,
                recognizer: (_, _) => Task.FromResult(" \n "),
                client: Client(handler)));

        Assert.Equal("no_text", ex.Code);
        Assert.Equal(Loc.T("No text was recognized. Select the text area again."), ex.Message);
        Assert.Empty(handler.Calls);
    }

    [Fact]
    public async Task Screenshot_CancellationDuringOcrStopsBeforeCallingTheApi()
    {
        var handler = new RecordingHandler();
        using var cts = new CancellationTokenSource();
        using var crop = new Bitmap(2, 2);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ScreenshotTranslateClient.TranslateAsync(
                crop, "bing", "auto", cts.Token,
                recognizer: (_, _) =>
                {
                    cts.Cancel();
                    return Task.FromResult("Hello");
                },
                client: Client(handler)));

        Assert.Empty(handler.Calls);
    }

    [Fact]
    public async Task Screenshot_RecognizerCancellationIsRethrown()
    {
        var handler = new RecordingHandler();
        using var crop = new Bitmap(2, 2);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ScreenshotTranslateClient.TranslateAsync(
                crop, "bing", "auto", CancellationToken.None,
                recognizer: (_, _) => throw new OperationCanceledException(),
                client: Client(handler)));

        Assert.Empty(handler.Calls);
    }

    // ---- TranslateProtocol -------------------------------------------------

    [Fact]
    public void Languages_AreTheFullBobImeListInOrder()
    {
        Assert.Equal(32, TranslateProtocol.Languages.Count);
        Assert.Equal("zh", TranslateProtocol.Languages[0].Code);
        Assert.Equal("en", TranslateProtocol.Languages[1].Code);
        Assert.Equal("zh-Hant", TranslateProtocol.Languages[^1].Code);
        Assert.Equal("Chinese (Traditional)", TranslateProtocol.Languages[^1].Name);
        Assert.Equal(32, TranslateProtocol.Languages.Select(l => l.Code).Distinct().Count());
    }

    [Theory]
    [InlineData("zh", "zh")]
    [InlineData(" ZH ", "zh")]
    [InlineData("zh-hant", "zh-Hant")]
    [InlineData("FR", "fr")]
    public void NormalizeTarget_CanonicalizesKnownLanguages(string input, string expected)
    {
        Assert.Equal(expected, TranslateProtocol.NormalizeTarget(input));
        Assert.True(TranslateProtocol.IsKnownLanguage(input));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("auto")]
    [InlineData("AUTO")]
    [InlineData("xx")]
    public void NormalizeTarget_UnknownOrBlankFallsBackToAuto(string? input)
    {
        Assert.Equal(TranslateProtocol.AutoTarget, TranslateProtocol.NormalizeTarget(input));
    }

    [Fact]
    public void DisplayName_LocalizesKnownTargetsAndFallsBackToServerNameOrCode()
    {
        Assert.Equal("", TranslateProtocol.DisplayName(null));
        Assert.Equal("", TranslateProtocol.DisplayName(" "));
        Assert.Equal(Loc.T(TranslateProtocol.AutoTargetKey), TranslateProtocol.DisplayName("AUTO"));
        Assert.Equal(Loc.T("Chinese (Simplified)"), TranslateProtocol.DisplayName("zh"));
        Assert.Equal(Loc.T("English"), TranslateProtocol.DisplayName("EN"));
        Assert.Equal("Custom Lang", TranslateProtocol.DisplayName("xx", "Custom Lang"));
        Assert.Equal("xx", TranslateProtocol.DisplayName("xx"));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("你好", true)]
    [InlineData("Hello 你好", true)]
    [InlineData("こんにちは", false)]
    [InlineData("日本語です", false)]
    [InlineData("한국어", false)]
    [InlineData("你好かな", false)]
    [InlineData("你好 한국", false)]
    public void LooksChinese_RequiresHanWithoutKanaOrHangul(string? text, bool expected)
    {
        Assert.Equal(expected, TranslateProtocol.LooksChinese(text));
    }

    [Theory]
    [InlineData(null, "Hello", "zh")]
    [InlineData("auto", "Hello", "zh")]
    [InlineData("auto", "你好", "en")]
    [InlineData("auto", "你好かな", "zh")]
    [InlineData("auto", "안녕 你好", "zh")]
    [InlineData("fr", "你好", "fr")]
    [InlineData(" EN ", "Hello", "en")]
    [InlineData("bogus", "你好", "en")]
    public void ResolveTextTarget_MapsAutoAndKeepsExplicitTargets(string? target, string text, string expected)
    {
        Assert.Equal(expected, TranslateProtocol.ResolveTextTarget(target, text));
    }

    [Fact]
    public void TranslateSettings_DefaultsNormalizeAndCompare()
    {
        Assert.Equal(new TranslateSettings("", "auto", 10), TranslateSettings.Default);

        Assert.Equal(new TranslateSettings("", "auto", 10),
            new TranslateSettings("   ", "xx", 0).Normalized());
        Assert.Equal(new TranslateSettings("bing", "ja", 72),
            new TranslateSettings(" BING ", "JA", 999).Normalized());
        Assert.Equal(new TranslateSettings("xfyun", "zh-Hant", 6),
            new TranslateSettings("xfyun", "zh-Hant", 5).Normalized());
        Assert.Equal(new TranslateSettings("microsoft", "de", 10),
            new TranslateSettings("microsoft", "de", -3).Normalized());
        Assert.Equal(6, TranslateSettings.MinFontPtLimit);
        Assert.Equal(72, TranslateSettings.MaxFontPtLimit);

        Assert.True(new TranslateSettings("bing", "en", 12).SameAs(new TranslateSettings("bing", "en", 12)));
        Assert.False(new TranslateSettings("bing", "en", 12).SameAs(new TranslateSettings("bing", "en", 13)));
        Assert.False(new TranslateSettings("bing", "en", 12).SameAs(new TranslateSettings("bing", "fr", 12)));
    }

    // ---- TranslateLayout ---------------------------------------------------

    private static TranslateBlock Block(int left, int top, int right, int bottom, string text, string translation) =>
        new(left, top, right, bottom, text, translation, null, 0f, false, null);

    [Fact]
    public void FontPtHelpers_ClampAndConvert()
    {
        Assert.Equal(6, TranslateLayout.ClampOverlayFontPt(1));
        Assert.Equal(6, TranslateLayout.ClampOverlayFontPt(6));
        Assert.Equal(10, TranslateLayout.ClampOverlayFontPt(10));
        Assert.Equal(72, TranslateLayout.ClampOverlayFontPt(72));
        Assert.Equal(72, TranslateLayout.ClampOverlayFontPt(200));
        Assert.Equal(20f, TranslateLayout.OverlayFontPx(10, 144), 3);
        Assert.Equal(13.333f, TranslateLayout.OverlayFontPx(10, 96), 3);
    }

    [Fact]
    public void UndrawableReason_ReportsNoOpAndTinyBoxes()
    {
        var image = new Size(100, 100);
        var noOp = Block(0, 0, 1000, 1000, "Hello", " hello ");
        var tiny = Block(0, 0, 10, 10, "a", "ab");
        var good = Block(0, 0, 1000, 1000, "Hello", "你好");

        Assert.True(TranslateLayout.IsNoOp(noOp));
        Assert.Equal("译文同原文", TranslateLayout.UndrawableReason(noOp, image));
        Assert.False(TranslateLayout.IsDrawable(noOp, image));
        Assert.Equal("框 1×1px", TranslateLayout.UndrawableReason(tiny, image));
        Assert.False(TranslateLayout.IsDrawable(tiny, image));
        Assert.Equal("", TranslateLayout.UndrawableReason(good, image));
        Assert.True(TranslateLayout.IsDrawable(good, image));
        Assert.Equal("块1：译文同原文；块2：框 1×1px；块3：可画",
            TranslateLayout.DescribeUndrawable([noOp, tiny, good], image));
    }

    [Fact]
    public void Drawable_DropsNoOpsAndDeduplicatesPreferringLongerThenLarger()
    {
        var image = new Size(100, 100);
        var shorter = Block(0, 0, 1000, 1000, "x", "你好世界");
        var longer = Block(0, 0, 1000, 1000, "x", "你好世界！");
        var smaller = Block(0, 0, 500, 500, "y", "你好世界");
        var unrelated = Block(500, 500, 1000, 1000, "z", "再见");

        var result = TranslateLayout.Drawable([shorter, longer, smaller, unrelated], image);

        Assert.Equal(2, result.Count);
        Assert.Equal("你好世界！", result[0].Translation);
        Assert.Equal("再见", result[1].Translation);
        Assert.Single(TranslateLayout.Drawable([shorter, longer], image));
    }

    [Fact]
    public void SingleBlock_JoinsDrawableTranslationsOrReturnsNull()
    {
        var image = new Size(100, 100);
        var blocks = new[]
        {
            Block(0, 0, 400, 400, "A", " 第一段 "),
            Block(0, 0, 100, 100, "noop", "noop"),
            Block(500, 500, 1000, 1000, "B", "第二段"),
            Block(400, 0, 500, 100, "C", "   "),
        };

        var single = TranslateLayout.SingleBlock(blocks, image);

        Assert.NotNull(single);
        Assert.Equal(new TranslateBlock(0, 0, 1000, 1000, "", "第一段\n第二段", null, 0f, false, null), single);
        Assert.Null(TranslateLayout.SingleBlock([Block(0, 0, 1000, 1000, "same", "same")], image));
        Assert.Null(TranslateLayout.SingleBlock([], image));
    }

    [Fact]
    public void SampleBackground_ReturnsOpaqueDominantColorForBothPixelFormats()
    {
        using (var argb = new Bitmap(10, 10, PixelFormat.Format32bppArgb))
        {
            using (var g = Graphics.FromImage(argb)) g.Clear(Color.FromArgb(255, 200, 50, 10));
            Assert.Equal(Color.FromArgb(255, 200, 50, 10),
                TranslateLayout.SampleBackground(argb, new Rectangle(0, 0, 10, 10)));
            Assert.Null(TranslateLayout.SampleBackground(argb, new Rectangle(-50, -50, 10, 10)));
        }

        using (var rgb = new Bitmap(10, 10, PixelFormat.Format24bppRgb))
        {
            using (var g = Graphics.FromImage(rgb)) g.Clear(Color.FromArgb(255, 10, 20, 30));
            Assert.Equal(Color.FromArgb(255, 10, 20, 30),
                TranslateLayout.SampleBackground(rgb, new Rectangle(2, 2, 4, 4)));
        }
    }

    [Theory]
    [InlineData(255, 255, 255, false)]
    [InlineData(0, 0, 0, true)]
    [InlineData(140, 140, 140, false)]
    [InlineData(90, 90, 90, true)]
    public void ContrastColor_PicksBlackOnLightAndWhiteOnDark(byte r, byte g, byte b, bool white)
    {
        var expected = white ? Color.White : Color.Black;
        Assert.Equal(expected, TranslateLayout.ContrastColor(Color.FromArgb(255, r, g, b)));
    }

    [Fact]
    public void FitOverlayFontPt_FindsLargestFittingSizeWithClampedMinimum()
    {
        Assert.Equal(30, TranslateLayout.FitOverlayFontPt(10, pt => pt > 30));
        Assert.Equal(10, TranslateLayout.FitOverlayFontPt(10, _ => true));
        Assert.Equal(2048, TranslateLayout.FitOverlayFontPt(10, _ => false));
        Assert.Equal(11, TranslateLayout.FitOverlayFontPt(1, pt => pt >= 12));
    }

    private static SizeF MeasureFixed(string text, float fontPx) => new(text.Length * 5f, 10f);

    [Fact]
    public void WrapLines_WrapsWordsCjkLongTokensAndParagraphs()
    {
        Assert.Equal(["abcd", "efgh"], TranslateLayout.WrapLines("abcd efgh", 20, 10, MeasureFixed));
        Assert.Equal(["ab", "cd"], TranslateLayout.WrapLines("ab cd", 20, 10, MeasureFixed));
        string[] cjk = TranslateLayout.WrapLines("你好啊", 10, 10, MeasureFixed).ToArray();
        Assert.Equal(["你好", "啊"], cjk);
        Assert.Equal(["abcd", "efgh", "ij"], TranslateLayout.WrapLines("abcdefghij", 20, 10, MeasureFixed));
        Assert.Equal(["ab", "", "cd"], TranslateLayout.WrapLines("ab\r\n\r\ncd", 100, 10, MeasureFixed));
        Assert.Equal(["你好", "世界"], TranslateLayout.WrapLines("你好 世界", 15, 10, MeasureFixed));
    }

    [Fact]
    public void WrapLines_UsesPerLineWidthCallback()
    {
        var lines = TranslateLayout.WrapLines("abcdef", 999, 10, MeasureFixed, index => index == 0 ? 20f : 10f);
        Assert.Equal(["abcd", "ef"], lines);
    }

    [Fact]
    public void WrapAtFont_ComputesLineHeightContentHeightAndOverflow()
    {
        var fits = TranslateLayout.WrapAtFont("abcdefgh", 20, 10, 25, MeasureFixed);
        Assert.Equal(["abcd", "efgh"], fits.Lines);
        Assert.Equal(10, fits.LineHeight);
        Assert.Equal(20, fits.ContentHeight);
        Assert.False(fits.Overflows);

        var overflows = TranslateLayout.WrapAtFont("abcdefgh", 20, 10, 15, MeasureFixed);
        Assert.True(overflows.Overflows);
        Assert.Equal(20, overflows.ContentHeight);
    }

    [Fact]
    public void GrowToMinHeight_CentersAndClampsToBounds()
    {
        Assert.Equal(new RectangleF(10, 85, 100, 60),
            TranslateLayout.GrowToMinHeight(new RectangleF(10, 100, 100, 30), 60, new RectangleF(0, 0, 200, 200)));
        Assert.Equal(new RectangleF(10, 0, 100, 60),
            TranslateLayout.GrowToMinHeight(new RectangleF(10, 5, 100, 30), 60, new RectangleF(0, 0, 200, 200)));
        Assert.Equal(new RectangleF(10, 0, 100, 50),
            TranslateLayout.GrowToMinHeight(new RectangleF(10, 100, 100, 30), 80, new RectangleF(0, 0, 200, 50)));
        var same = new RectangleF(10, 100, 100, 70);
        Assert.Equal(same, TranslateLayout.GrowToMinHeight(same, 60, new RectangleF(0, 0, 200, 200)));
    }

    [Fact]
    public void WidthToFitAtFont_ReturnsNullWhenNoWiderWidthWouldHelp()
    {
        var box = new RectangleF(0, 0, 20, 10);
        var fit = TranslateLayout.WidthToFitAtFont("abcdefgh", box, 50, 10, MeasureFixed);
        Assert.NotNull(fit);
        Assert.InRange(fit!.Value, 39.9f, 40.1f);

        Assert.Null(TranslateLayout.WidthToFitAtFont("abcdefgh", box, 20, 10, MeasureFixed));
        Assert.Null(TranslateLayout.WidthToFitAtFont("abcdefgh", box, 30, 10, MeasureFixed));
        var shortFit = new RectangleF(0, 0, 40, 10);
        Assert.Null(TranslateLayout.WidthToFitAtFont("abcdefgh", shortFit, 80, 10, MeasureFixed));
        Assert.Null(TranslateLayout.WidthToFitAtFont("abcdefgh", new RectangleF(0, 0, 20, 5), 50, 10, MeasureFixed));
    }

    [Fact]
    public void BlockAt_HitTestsFromTopmostBlockDown()
    {
        var image = new Size(100, 100);
        var blocks = new[]
        {
            Block(0, 0, 1000, 1000, "a", "A"),
            Block(0, 0, 500, 500, "b", "B"),
        };

        Assert.Equal(1, TranslateLayout.BlockAt(blocks, image, new Point(10, 10)));
        Assert.Equal(0, TranslateLayout.BlockAt(blocks, image, new Point(75, 75)));
        Assert.Equal(0, TranslateLayout.BlockAt(blocks, image, new Point(50, 50)));
        Assert.Equal(-1, TranslateLayout.BlockAt(blocks, image, new Point(-1, 10)));
        Assert.Equal(-1, TranslateLayout.BlockAt([], image, new Point(1, 1)));
    }

    // ---- TranslateOverlayWindow.WaitingStatusText ---------------------------

    [Fact]
    public void WaitingStatusText_LocalizesEachPhase()
    {
        var previous = Loc.Current;
        try
        {
            Loc.Set(Lang.En);
            Assert.Equal(Loc.T("Recognizing text on this PC…"),
                TranslateOverlayWindow.WaitingStatusText(TranslateWaitPhase.Recognizing, 0, "Bing"));
            Assert.Equal(Loc.F("Sent. Waiting for {0}…", "Bing"),
                TranslateOverlayWindow.WaitingStatusText(TranslateWaitPhase.WaitingResponse, 0, "Bing"));
            Assert.Equal(Loc.F("{0} responded. Receiving translation…", "Bing"),
                TranslateOverlayWindow.WaitingStatusText(TranslateWaitPhase.Receiving, 0, "Bing"));
            Assert.Equal(Loc.F("{0} responded. Receiving translation (received {1} characters)…", "Bing", 12),
                TranslateOverlayWindow.WaitingStatusText(TranslateWaitPhase.Receiving, 12, "Bing"));

            Loc.Set(Lang.Zh);
            Assert.Contains("识别", TranslateOverlayWindow.WaitingStatusText(TranslateWaitPhase.Recognizing, 0, "必应")!);
            Assert.Contains("必应", TranslateOverlayWindow.WaitingStatusText(TranslateWaitPhase.WaitingResponse, 0, "必应")!);
            Assert.Contains("12", TranslateOverlayWindow.WaitingStatusText(TranslateWaitPhase.Receiving, 12, "必应")!);
        }
        finally
        {
            Loc.Set(previous);
        }
    }

    // ---- AppStore translate persistence and hotkeys -------------------------

    [Fact]
    public void TranslateSettings_PersistRoundTripDefaultsAndDamagedFiles()
    {
        using var scope = new DataDirScope();
        Assert.Equal(TranslateSettings.Default, AppStore.LoadTranslateSettings());

        Assert.True(AppStore.SaveTranslateSettings(new TranslateSettings(" BING ", "JA", 999)));
        var saved = AppStore.LoadTranslateSettings();
        Assert.Equal(new TranslateSettings("bing", "ja", 72), saved);
        var json = JsonNode.Parse(File.ReadAllText(Path.Combine(scope.Dir, "translate-settings.json")))!.AsObject();
        Assert.Equal("bing", (string?)json["engine"]);
        Assert.Equal("ja", (string?)json["target"]);
        Assert.Equal(72, (int)json["minFontPt"]!);

        File.WriteAllText(Path.Combine(scope.Dir, "translate-settings.json"), "{not json");
        Assert.Equal(TranslateSettings.Default, AppStore.LoadTranslateSettings());

        File.WriteAllText(Path.Combine(scope.Dir, "translate-settings.json"),
            """{"engine":"","target":"zz","minFontPt":2}""");
        Assert.Equal(new TranslateSettings("", "auto", 6), AppStore.LoadTranslateSettings());

        File.WriteAllText(Path.Combine(scope.Dir, "translate-settings.json"),
            """{"engine":5,"target":null,"minFontPt":12.6}""");
        Assert.Equal(new TranslateSettings("", "auto", 13), AppStore.LoadTranslateSettings());

        File.WriteAllText(Path.Combine(scope.Dir, "translate-settings.json"), "[1,2]");
        Assert.Equal(TranslateSettings.Default, AppStore.LoadTranslateSettings());
    }

    [Fact]
    public void TranslateEnabledSwitch_DefaultsOnAndOnlyOffDisables()
    {
        using var scope = new DataDirScope();
        Assert.True(AppStore.LoadTranslateEnabled());

        Assert.True(AppStore.SaveTranslateEnabled(false));
        Assert.False(AppStore.LoadTranslateEnabled());
        Assert.Equal("off", File.ReadAllText(Path.Combine(scope.Dir, "translate.txt")));

        File.WriteAllText(Path.Combine(scope.Dir, "translate.txt"), " OFF ");
        Assert.False(AppStore.LoadTranslateEnabled());

        Assert.True(AppStore.SaveTranslateEnabled(true));
        Assert.True(AppStore.LoadTranslateEnabled());

        File.WriteAllText(Path.Combine(scope.Dir, "translate.txt"), "anything");
        Assert.True(AppStore.LoadTranslateEnabled());
    }

    [Fact]
    public void WindowHotkey_PersistsSeparatelyFromScreenshotHotkey()
    {
        using var scope = new DataDirScope();
        Assert.Null(AppStore.LoadWindowHotkey());
        Assert.True(AppStore.SaveWindowHotkey("Ctrl+Alt+T"));
        Assert.Equal("Ctrl+Alt+T", AppStore.LoadWindowHotkey());
        Assert.Null(AppStore.LoadHotkey());
        Assert.Equal("Ctrl+Alt+T", File.ReadAllText(Path.Combine(scope.Dir, "translate-hotkey.txt")));
    }

    [Fact]
    public void ScreenshotHotkey_DefaultsToAltXAndPersistsSeparately()
    {
        using var scope = new DataDirScope();
        try
        {
            ScreenshotHotkey.Load();
            Assert.Null(AppStore.LoadScreenshotHotkey());
            Assert.Equal("Alt+X", ScreenshotHotkey.Default.Format());
            Assert.Equal(HotkeyGesture.ModAlt, ScreenshotHotkey.Default.Modifiers);
            Assert.Equal(0x58u, ScreenshotHotkey.Default.Key);
            Assert.Equal(ScreenshotHotkey.Default, ScreenshotHotkey.Current);

            var next = new HotkeyGesture(HotkeyGesture.ModControl | HotkeyGesture.ModAlt, 0x58);
            Assert.True(ScreenshotHotkey.CommitEdit(next));
            Assert.Equal("Ctrl+Alt+X", AppStore.LoadScreenshotHotkey());
            Assert.Equal("Ctrl+Alt+X", File.ReadAllText(Path.Combine(scope.Dir, "screenshot-hotkey.txt")));
            Assert.Null(AppStore.LoadHotkey());
            Assert.Null(AppStore.LoadWindowHotkey());
            Assert.Equal("Ctrl+Alt+X", ScreenshotHotkey.Current.Format());
        }
        finally
        {
            ScreenshotHotkey.CommitEdit(ScreenshotHotkey.Default);
        }
    }

    [Fact]
    public void ScreenshotShortcut_ChineseTranslationsCoverSettingsKeys()
    {
        Assert.Equal("截图快捷键", TranslationsZh.Map["Screenshot shortcut"]);
        Assert.Equal("截图翻译快捷键", TranslationsZh.Map["Screenshot translate shortcut"]);
        Assert.Equal("框选屏幕区域，复制到剪贴板并在 PIC 中打开编辑。点击输入框后按下新的快捷键组合。",
            TranslationsZh.Map["Capture an area, copy it to the clipboard and open it for editing in PIC. Click the box and press a new key combination."]);
        Assert.Equal("快捷键不能重复。", TranslationsZh.Map["The shortcuts must be different."]);
    }

    [Fact]
    public void HotkeySlots_HaveDistinctIdsAndDefaultGestures()
    {
        Assert.Equal(0x7A54, ScreenTranslateHotkey.HotkeyId);
        Assert.Equal(0x7A55, TranslateWindowHotkey.HotkeyId);
        Assert.Equal(0x7A56, ScreenshotHotkey.HotkeyId);
        Assert.Equal(ScreenTranslateHotkey.HotkeyId, ScreenTranslateHotkey.Slot.HotkeyId);
        Assert.Equal(TranslateWindowHotkey.HotkeyId, TranslateWindowHotkey.Slot.HotkeyId);
        Assert.Equal(ScreenshotHotkey.HotkeyId, ScreenshotHotkey.Slot.HotkeyId);

        var screenshotDefault = ScreenshotHotkey.Slot.Default;
        Assert.Equal(HotkeyGesture.ModAlt, screenshotDefault.Modifiers);
        Assert.Equal(0x58u, screenshotDefault.Key);
        Assert.Equal("Alt+X", screenshotDefault.Format());
        Assert.True(screenshotDefault.IsValid);

        var windowDefault = TranslateWindowHotkey.Slot.Default;
        Assert.Equal(HotkeyGesture.ModControl | HotkeyGesture.ModAlt, windowDefault.Modifiers);
        Assert.Equal(0x54u, windowDefault.Key);
        Assert.Equal("Ctrl+Alt+T", windowDefault.Format());
        Assert.True(windowDefault.IsValid);
        Assert.NotEqual(ScreenTranslateHotkey.Slot.Default, windowDefault);
        Assert.NotEqual(screenshotDefault, windowDefault);
        Assert.NotEqual(screenshotDefault, ScreenTranslateHotkey.Slot.Default);
    }

    [Fact]
    public void HotkeySlot_LoadsDefaultsCommitsChangedGesturesAndRejectsInvalid()
    {
        var saved = new List<string>();
        var slot = new HotkeySlot(0x7A60, new HotkeyGesture(HotkeyGesture.ModAlt, 0x44),
            () => null, saved.Add, "Test hotkey");
        slot.Load();
        Assert.Equal(slot.Default, slot.Current);

        Assert.True(slot.CommitEdit(slot.Current));
        Assert.Empty(saved);

        Assert.False(slot.CommitEdit(new HotkeyGesture(HotkeyGesture.ModShift, 0x41)));
        Assert.Empty(saved);
        Assert.Equal(slot.Default, slot.Current);

        var next = new HotkeyGesture(HotkeyGesture.ModControl | HotkeyGesture.ModAlt, 0x54);
        Assert.True(slot.CommitEdit(next));
        Assert.Equal(next, slot.Current);
        Assert.Equal(["Ctrl+Alt+T"], saved);

        var bad = new HotkeySlot(0x7A61, new HotkeyGesture(HotkeyGesture.ModAlt, 0x44),
            () => "Shift+D", saved.Add, "Bad hotkey");
        bad.Load();
        Assert.Equal(bad.Default, bad.Current);
    }

    [Fact]
    public void HotkeyOwnerDetector_FormatsApplicationNamesAndSkipsSystemWindows()
    {
        Assert.Equal("网易有道词典 (YoudaoDict.exe)", HotkeyOwnerDetector.FormatOwnerLabel("网易有道词典", "YoudaoDict"));
        Assert.Equal("YoudaoDict.exe", HotkeyOwnerDetector.FormatOwnerLabel("YoudaoDict", "YoudaoDict"));
        Assert.Equal("YoudaoDict.exe", HotkeyOwnerDetector.FormatOwnerLabel(null, "YoudaoDict.exe"));
        Assert.Equal("Some App", HotkeyOwnerDetector.FormatOwnerLabel("Some App", ""));
        Assert.Equal("网易有道词典", HotkeyOwnerDetector.ChooseAppName(" 网易有道词典 ", "有道", "YoudaoDict"));
        Assert.Equal("有道", HotkeyOwnerDetector.ChooseAppName("", "有道", "YoudaoDict"));
        Assert.Equal("YoudaoDict", HotkeyOwnerDetector.ChooseAppName(null, null, "YoudaoDict"));

        Assert.True(HotkeyOwnerDetector.IsCandidateProcess("YoudaoDict"));
        Assert.False(HotkeyOwnerDetector.IsCandidateProcess("TextInputHost"));
        Assert.False(HotkeyOwnerDetector.IsCandidateProcess(" "));
        Assert.True(HotkeyOwnerDetector.IsIgnoredWindowClass("tooltips_class32"));
        Assert.False(HotkeyOwnerDetector.IsIgnoredWindowClass("CabinetWClass"));

        Assert.Null(HotkeyOwnerDetector.DescribeWindow(IntPtr.Zero, 0x0003, 0, 0, Environment.ProcessId));
        Assert.Null(HotkeyOwnerDetector.DescribeProcess(Environment.ProcessId, Environment.ProcessId));
        Assert.Null(HotkeyOwnerDetector.DescribeProcess(0, Environment.ProcessId));
        var self = HotkeyOwnerDetector.DescribeProcess(Environment.ProcessId, -1);
        Assert.NotNull(self);
        Assert.Equal(Environment.ProcessId, self!.ProcessId);
        Assert.Contains(self.ProcessName + ".exe", self.Label, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void HotkeyConflict_ChineseTranslationsCoverDetectorMessages()
    {
        var keys = new[]
        {
            "This shortcut is already in use by {0}. Choose a different one.",
            "Shortcut conflict",
            "The shortcut {0} is already in use by another application.",
            "Click Detect, then press {0} once. Windows does not report which program owns a shortcut, so BkCad identifies the program from the window that responds.",
            "Detect",
            "Detect again",
            "Detecting...",
            "Dismiss",
            "Press {0} once to identify the program using it.",
            "Waiting for {0}... Press it once now.",
            "Detected: {0} is using {1}.",
            "No visible window responded to {0}. The program using it may be running in the background; check the notification area or running apps, or choose another shortcut.",
            "Detection canceled.",
            "Unknown application",
        };
        foreach (var key in keys)
        {
            Assert.True(TranslationsZh.Map.TryGetValue(key, out var zh), key);
            Assert.False(string.IsNullOrWhiteSpace(zh), key);
            _ = string.Format(zh!, "A", "B");
        }
        Assert.Equal("该快捷键已被 网易有道词典 (YoudaoDict.exe) 占用，请换一个组合。",
            string.Format(TranslationsZh.Map["This shortcut is already in use by {0}. Choose a different one."], "网易有道词典 (YoudaoDict.exe)"));
        Assert.Equal("已识别：网易有道词典 (YoudaoDict.exe) 正在使用 Alt+D。",
            string.Format(TranslationsZh.Map["Detected: {0} is using {1}."], "网易有道词典 (YoudaoDict.exe)", "Alt+D"));
    }

    [Fact]
    public void HotkeyConflictDialog_ShowsGestureAndDetectAction()
    {
        UiHost.Run(() =>
        {
            var previous = Loc.Current;
            try
            {
                Loc.Set(Lang.Zh);
                var ctor = typeof(HotkeyConflictDialog)
                    .GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic).Single();
                using var dialog = (HotkeyConflictDialog)ctor.Invoke(
                    new object[] { new HotkeyGesture(HotkeyGesture.ModAlt, 0x44) });
                var controls = dialog.Controls.Cast<Control>()
                    .SelectMany(c => Descendants(c).Prepend(c)).ToList();
                var labels = controls.OfType<Label>().Select(l => l.Text).ToList();
                Assert.Contains(labels, t => t.Contains("快捷键 Alt+D 已被其他程序占用。"));
                Assert.Contains(labels, t => t.Contains("点击“检测”，然后按一次 Alt+D"));
                var buttons = controls.OfType<Button>().Select(b => b.Text).ToList();
                Assert.Contains("检测", buttons);
                Assert.Contains("关闭", buttons);
            }
            finally
            {
                Loc.Set(previous);
            }

            static IEnumerable<Control> Descendants(Control root)
            {
                foreach (Control child in root.Controls)
                {
                    yield return child;
                    foreach (var nested in Descendants(child)) yield return nested;
                }
            }
        }, TimeSpan.FromSeconds(30));
    }

    // ---- TargetPicker ------------------------------------------------------

    [Fact]
    public void TargetPicker_SelectsCaseInsensitivelyAndFallsBackToFirstItem()
    {
        UiHost.Run(() =>
        {
            using var picker = new TargetPicker();
            var items = new[]
            {
                new LanguageChoice("Auto", TranslateProtocol.AutoTarget),
                new LanguageChoice("Chinese", "zh"),
                new LanguageChoice("English", "en"),
            };

            picker.SetItems(items, " EN ");
            Assert.Equal(2, picker.SelectedIndex);
            Assert.Equal("en", picker.SelectedCode);

            picker.SetItems(items, "missing");
            Assert.Equal(0, picker.SelectedIndex);
            Assert.Equal(TranslateProtocol.AutoTarget, picker.SelectedCode);

            picker.SetItems([], "en");
            Assert.Equal(-1, picker.SelectedIndex);
            Assert.Equal(TranslateProtocol.AutoTarget, picker.SelectedCode);
        }, TimeSpan.FromSeconds(30));
    }
}
