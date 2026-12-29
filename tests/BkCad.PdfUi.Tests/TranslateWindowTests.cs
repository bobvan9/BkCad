using System.Collections;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using BkCad.App.Chrome;
using BkCad.App.Mail;
using BkCad.App.Roam;
using BkCad.App.Translate;
using BkCad.Editor;

namespace BkCad.PdfUi.Tests;

public sealed class TranslateWindowTests
{
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    private const string MetadataAllOk = """
        {"default":"doubao","engines":[
          {"id":"bing","name":"Bing","available":true,"reason":""},
          {"id":"microsoft","name":"Microsoft","available":true,"reason":""},
          {"id":"xfyun","name":"Xfyun","available":true,"reason":""},
          {"id":"doubao","name":"Doubao","available":true,"reason":""},
          {"id":"custom","name":"Custom Engine","available":true,"reason":""}
        ],"targets":[{"code":"zh","name":"Chinese"},{"code":"en","name":"English"},{"code":"xx","name":"Custom Lang"}]}
        """;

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
            TranslateAccess.Reset();
            RoamService.Shared.SetSessionForTests("alice", "test-token");
        }

        public string Dir { get; }

        public void Dispose()
        {
            TranslateAccess.Reset();
            RoamService.Shared.ClearSessionForTests();
            Environment.SetEnvironmentVariable("BKCad_DATA", _old);
            try { Directory.Delete(Dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static T Field<T>(object target, string name)
    {
        var field = target.GetType().GetField(name, Any)
            ?? throw new MissingFieldException(target.GetType().Name, name);
        return (T)field.GetValue(target)!;
    }

    private static T Prop<T>(object target, string name)
    {
        var prop = target.GetType().GetProperty(name, Any)
            ?? throw new MissingMemberException(target.GetType().Name, name);
        return (T)prop.GetValue(target)!;
    }

    private static object? Call(object target, string method, params object?[] args)
    {
        var info = target.GetType().GetMethod(method, Any)
            ?? throw new MissingMethodException(target.GetType().Name, method);
        return info.Invoke(target, args);
    }

    private static Task CallTask(object target, string method, params object?[] args) =>
        Call(target, method, args) as Task ?? Task.CompletedTask;

    private static List<object> Entries(OnlineTranslateWindow win)
    {
        var entries = (IEnumerable)typeof(OnlineTranslateWindow).GetField("_entries", Any)!.GetValue(win)!;
        return entries.Cast<object>().ToList();
    }

    private static object Entry(OnlineTranslateWindow win, string engineId) =>
        Entries(win).Single(e => string.Equals(Prop<string>(e, "EngineId"), engineId, StringComparison.OrdinalIgnoreCase));

    private static CheckBox CheckOf(object entry) => Prop<CheckBox>(entry, "Check");

    private static CardPanel CardOf(object entry) => Prop<CardPanel>(entry, "Card");

    private static TextBox BoxOf(object entry) => Prop<TextBox>(entry, "Box");

    private static Label HintOf(object entry) => Prop<Label>(entry, "Hint");

    private static Label MetaOf(object entry) => Prop<Label>(entry, "Meta");

    private static RoundedButton CopyOf(object entry) => Prop<RoundedButton>(entry, "Copy");

    private static OnlineTranslateWindow CreateWindow(ErpTranslateClient client) =>
        new(client)
        {
            StartPosition = FormStartPosition.Manual,
            Location = new Point(40, 40),
        };

    private static void ShowWindow(OnlineTranslateWindow win) => win.Show();

    private static void CloseWindow(OnlineTranslateWindow? win)
    {
        if (win == null || win.IsDisposed || !win.Visible) return;
        try { win.Close(); } catch (InvalidOperationException) { }
    }

    private static async Task WaitUntilAsync(Func<bool> condition, string what, int timeoutMs = 5000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            if (sw.ElapsedMilliseconds > timeoutMs)
                throw new Xunit.Sdk.XunitException($"Timed out waiting for {what}");
            await Task.Delay(20);
        }
    }

    private static Task WaitForMetadataAsync(OnlineTranslateWindow win) =>
        WaitUntilAsync(() => Entries(win).Any(e => Prop<string>(e, "EngineId") == "custom"), "engine metadata");

    private static void SelectTarget(OnlineTranslateWindow win, string code)
    {
        var picker = Field<TargetPicker>(win, "_target");
        var items = Field<IReadOnlyList<LanguageChoice>>(picker, "_items");
        var index = -1;
        for (var i = 0; i < items.Count; i++)
            if (string.Equals(items[i].Code, code, StringComparison.OrdinalIgnoreCase)) index = i;
        Assert.True(index >= 0, $"Target {code} is not in the picker.");
        picker.SelectedIndex = index;
    }

    private static KeyEventArgs Press(OnlineTranslateWindow win, Keys key, bool ctrl = false)
    {
        var args = new KeyEventArgs
        {
            KeyCode = key,
            KeyData = ctrl ? key | Keys.Control : key,
        };
        var method = typeof(OnlineTranslateWindow).GetMethod("OnKeyDown", Any, null,
            new[] { typeof(KeyEventArgs) }, null)!;
        method.Invoke(win, new object[] { args });
        return args;
    }

    private static int Hit(OnlineTranslateWindow win, int x, int y) =>
        (int)typeof(OnlineTranslateWindow).GetMethod("HitTestResize", Any)!
            .Invoke(win, new object[] { new Point(x, y) })!;

    [Fact]
    public async Task Metadata_UpdatesEngineAvailabilityTargetsAndAddsServerEngines()
    {
        using var scope = new DataDirScope();
        var previousLang = Loc.Current;
        Loc.Set(Lang.En);
        OnlineTranslateWindow? win = null;
        try
        {
            AppStore.SaveTranslateSettings(new TranslateSettings("bing", "fr", 14));
            var handler = new RecordingHandler
            {
                Respond = (call, _) => call.Path == "/Translate/Get/Engines"
                    ? Json(HttpStatusCode.OK, """
                        {"default":"bing","engines":[
                          {"id":"bing","name":"Bing Translate","available":true,"reason":""},
                          {"id":"microsoft","name":"Microsoft Translator","available":false,"reason":"Azure key missing"},
                          {"id":"custom","name":"Custom Engine","available":true,"reason":""}
                        ],"targets":[
                          {"code":"zh","name":"Chinese"},
                          {"code":"en","name":"English"},
                          {"code":"xx","name":"Custom Lang"}
                        ]}
                        """)
                    : new HttpResponseMessage(HttpStatusCode.NotFound),
            };

            await UiHost.RunAsync(async () =>
            {
                try
                {
                    win = CreateWindow(Client(handler));
                    ShowWindow(win);
                    await WaitForMetadataAsync(win);

                    var get = handler.Calls.First(c => c.Path == "/Translate/Get/Engines");
                    Assert.Equal("GET", get.Method);
                    Assert.Equal("Bearer tok-1", get.Authorization);
                    Assert.Equal("", get.Body);

                    Assert.Equal(2, Entries(win).Count);
                    var bing = Entry(win, "bing");
                    var custom = Entry(win, "custom");
                    Assert.DoesNotContain(Entries(win), e =>
                        Prop<string>(e, "EngineId") is "microsoft" or "xfyun" or "doubao");

                    Assert.True(CheckOf(bing).Checked);
                    Assert.False(CheckOf(custom).Checked);
                    Assert.Equal("Custom Engine", CheckOf(custom).Text);
                    Assert.Equal("Custom Engine", Prop<Label>(custom, "Title").Text);
                    Assert.False(CardOf(custom).Visible);
                    Assert.True(CardOf(bing).Visible);

                    var picker = Field<TargetPicker>(win, "_target");
                    var items = Field<IReadOnlyList<LanguageChoice>>(picker, "_items");
                    Assert.Equal(["auto", "zh", "en", "xx"], items.Select(i => i.Code));
                    Assert.Equal(Loc.T(TranslateProtocol.AutoTargetKey), items[0].Text);
                    Assert.Equal(Loc.T("Chinese (Simplified)"), items[1].Text);
                    Assert.Equal(Loc.T("English"), items[2].Text);
                    Assert.Equal("Custom Lang", items[3].Text);
                    Assert.Equal(0, picker.SelectedIndex);
                    Assert.Equal("auto", picker.SelectedCode);

                    Assert.DoesNotContain(handler.Calls, c => c.Path == "/Translate/Post/Translate");

                    // With nothing checked, fresh metadata falls back to the server default and drops engines no longer offered.
                    CheckOf(bing).Checked = false;
                    Assert.DoesNotContain(handler.Calls, c => c.Path == "/Translate/Post/Translate");
                    var fallback = new TranslateEnginesPayload(
                        "custom",
                        [new TranslateEngineInfo("custom", "Custom Engine", true, "")],
                        []);
                    Call(win, "ApplyEngineMetadata", fallback);
                    Assert.Single(Entries(win));
                    Assert.True(CheckOf(custom).Checked);
                    Assert.True(CardOf(custom).Visible);
                    var go = Field<RoundedButton>(win, "_go");
                    Assert.True(go.Enabled);
                    Assert.DoesNotContain(handler.Calls, c => c.Path == "/Translate/Post/Translate");
                }
                finally
                {
                    CloseWindow(win);
                }
            }, TimeSpan.FromSeconds(30));
        }
        finally
        {
            Loc.Set(previousLang);
        }
    }

    [Fact]
    public async Task TranslateAll_ShowsPerEngineSuccessAndErrorCards()
    {
        using var scope = new DataDirScope();
        var previousLang = Loc.Current;
        Loc.Set(Lang.En);
        OnlineTranslateWindow? win = null;
        try
        {
            AppStore.SaveTranslateSettings(new TranslateSettings("bing", "auto", 10));
            var handler = new RecordingHandler
            {
                Respond = (call, _) =>
                {
                    if (call.Path == "/Translate/Get/Engines") return Json(HttpStatusCode.OK, MetadataAllOk);
                    if (call.Path == "/Translate/Post/Translate")
                    {
                        var body = JsonNode.Parse(call.Body)!.AsObject();
                        var engine = (string?)body["engine"] ?? "";
                        if (engine == "microsoft")
                            return Json(HttpStatusCode.ServiceUnavailable,
                                """{"error":{"code":"engine_unavailable","message":"Azure key missing"}}""");
                        return Json(HttpStatusCode.OK, new JsonObject
                        {
                            ["translation"] = "T:" + (string?)body["text"],
                            ["target"] = (string?)body["target"],
                            ["engine"] = engine,
                            ["engineName"] = engine,
                        }.ToJsonString());
                    }
                    return new HttpResponseMessage(HttpStatusCode.NotFound);
                },
            };

            await UiHost.RunAsync(async () =>
            {
                try
                {
                    win = CreateWindow(Client(handler));
                    ShowWindow(win);
                    await WaitForMetadataAsync(win);

                    var bing = Entry(win, "bing");
                    var microsoft = Entry(win, "microsoft");
                    CheckOf(microsoft).Checked = true;
                    Assert.DoesNotContain(handler.Calls, c => c.Path == "/Translate/Post/Translate");

                    var input = Field<TextBox>(win, "_input");
                    input.Text = "Hello";
                    SelectTarget(win, "en");
                    await CallTask(win, "TranslateAllAsync");

                    var posts = handler.Calls.Where(c => c.Path == "/Translate/Post/Translate").ToList();
                    Assert.Equal(2, posts.Count);
                    foreach (var post in posts)
                    {
                        Assert.Equal("POST", post.Method);
                        Assert.Equal("Bearer tok-1", post.Authorization);
                        var body = JsonNode.Parse(post.Body)!.AsObject();
                        Assert.Equal("Hello", (string?)body["text"]);
                        Assert.Equal("en", (string?)body["target"]);
                        Assert.Contains((string?)body["engine"], new[] { "bing", "microsoft" });
                    }

                    Assert.False(Prop<bool>(bing, "Failed"));
                    Assert.Equal("T:Hello", BoxOf(bing).Text);
                    Assert.Equal(TranslateUi.InkColor, BoxOf(bing).ForeColor);
                    Assert.True(CopyOf(bing).Enabled);
                    Assert.Equal(Loc.T("English"), MetaOf(bing).Text);
                    Assert.False(HintOf(bing).Visible);

                    Assert.True(Prop<bool>(microsoft, "Failed"));
                    Assert.Equal("Azure key missing", BoxOf(microsoft).Text);
                    Assert.Equal(TranslateUi.ErrorColor, BoxOf(microsoft).ForeColor);
                    Assert.False(CopyOf(microsoft).Enabled);
                    Assert.Equal("", MetaOf(microsoft).Text);
                    Assert.False(HintOf(microsoft).Visible);

                    var status = Field<Label>(win, "_status");
                    Assert.Equal(Loc.F("{0} engines failed", 1), status.Text);
                    Assert.Equal(TranslateUi.ErrorColor, status.ForeColor);
                    Assert.True(Field<RoundedButton>(win, "_go").Enabled);

                    // Unchecking the failing engine leaves one success, which reports the target language.
                    CheckOf(microsoft).Checked = false;
                    Assert.False(CardOf(microsoft).Visible);
                    Assert.Single(Entries(win), e => CheckOf(e).Checked);
                    await CallTask(win, "TranslateAllAsync");
                    Assert.Equal(3, handler.Calls.Count(c => c.Path == "/Translate/Post/Translate"));
                    Assert.Equal(Loc.F("Translated to {0}", Loc.T("English")), status.Text);
                    Assert.Equal(TranslateUi.OkColor, status.ForeColor);
                    Assert.True(Field<RoundedButton>(win, "_go").Enabled);
                }
                finally
                {
                    CloseWindow(win);
                }
            }, TimeSpan.FromSeconds(30));
        }
        finally
        {
            Loc.Set(previousLang);
        }
    }

    [Fact]
    public async Task EmptyResult_ShowsPlaceholderAndDisablesCopy()
    {
        using var scope = new DataDirScope();
        var previousLang = Loc.Current;
        Loc.Set(Lang.En);
        OnlineTranslateWindow? win = null;
        try
        {
            AppStore.SaveTranslateSettings(new TranslateSettings("bing", "auto", 10));
            var handler = new RecordingHandler
            {
                Respond = (call, _) =>
                {
                    if (call.Path == "/Translate/Get/Engines") return Json(HttpStatusCode.OK, MetadataAllOk);
                    if (call.Path == "/Translate/Post/Translate")
                        return Json(HttpStatusCode.OK,
                            """{"translation":"","target":"en","engine":"bing","engineName":"Bing"}""");
                    return new HttpResponseMessage(HttpStatusCode.NotFound);
                },
            };

            await UiHost.RunAsync(async () =>
            {
                try
                {
                    win = CreateWindow(Client(handler));
                    ShowWindow(win);
                    await WaitForMetadataAsync(win);
                    Field<TextBox>(win, "_input").Text = "Hello";
                    SelectTarget(win, "en");
                    await CallTask(win, "TranslateAllAsync");

                    var bing = Entry(win, "bing");
                    Assert.Equal("", BoxOf(bing).Text);
                    Assert.True(HintOf(bing).Visible);
                    Assert.Equal(Loc.T("Translation appears here"), HintOf(bing).Text);
                    Assert.Equal(TranslateUi.PlaceholderColor, HintOf(bing).ForeColor);
                    Assert.False(CopyOf(bing).Enabled);
                    Assert.Equal(Loc.T("English"), MetaOf(bing).Text);
                    Assert.False(Prop<bool>(bing, "Failed"));
                }
                finally
                {
                    CloseWindow(win);
                }
            }, TimeSpan.FromSeconds(30));
        }
        finally
        {
            Loc.Set(previousLang);
        }
    }

    [Fact]
    public async Task UnavailableEngine_IsNotOfferedAndTogglingAutoTranslates()
    {
        using var scope = new DataDirScope();
        var previousLang = Loc.Current;
        Loc.Set(Lang.En);
        OnlineTranslateWindow? win = null;
        try
        {
            AppStore.SaveTranslateSettings(new TranslateSettings("bing", "auto", 10));
            var handler = new RecordingHandler
            {
                Respond = (call, _) =>
                {
                    if (call.Path == "/Translate/Get/Engines")
                        return Json(HttpStatusCode.OK, """
                            {"default":"bing","engines":[
                              {"id":"bing","name":"Bing","available":true,"reason":""},
                              {"id":"microsoft","name":"Microsoft","available":false,"reason":"Azure key missing"},
                              {"id":"custom","name":"Custom Engine","available":true,"reason":""}
                            ],"targets":[]}
                            """);
                    if (call.Path == "/Translate/Post/Translate")
                    {
                        var body = JsonNode.Parse(call.Body)!.AsObject();
                        return Json(HttpStatusCode.OK, new JsonObject
                        {
                            ["translation"] = "T:" + (string?)body["text"],
                            ["target"] = "en",
                            ["engine"] = (string?)body["engine"],
                            ["engineName"] = (string?)body["engine"],
                        }.ToJsonString());
                    }
                    return new HttpResponseMessage(HttpStatusCode.NotFound);
                },
            };

            await UiHost.RunAsync(async () =>
            {
                try
                {
                    win = CreateWindow(Client(handler));
                    ShowWindow(win);
                    await WaitForMetadataAsync(win);
                    Assert.Equal(new[] { "bing", "custom" },
                        Entries(win).Select(e => Prop<string>(e, "EngineId")).ToArray());
                    var bing = Entry(win, "bing");
                    var custom = Entry(win, "custom");
                    Assert.True(CheckOf(bing).Checked);
                    Assert.False(CheckOf(custom).Checked);

                    CheckOf(bing).Checked = false;
                    Field<TextBox>(win, "_input").Text = "Hello";
                    CheckOf(custom).Checked = true;
                    await WaitUntilAsync(() => BoxOf(custom).Text == "T:Hello", "auto translation on engine check");

                    var post = Assert.Single(handler.Calls, c => c.Path == "/Translate/Post/Translate");
                    Assert.Equal("custom", (string?)JsonNode.Parse(post.Body)!["engine"]);
                    Assert.False(Prop<bool>(custom, "Failed"));
                    Assert.True(CopyOf(custom).Enabled);
                    Assert.Equal(Loc.F("Translated to {0}", Loc.T("English")), Field<Label>(win, "_status").Text);
                    Assert.Equal(TranslateUi.OkColor, Field<Label>(win, "_status").ForeColor);
                    Assert.True(Field<RoundedButton>(win, "_go").Enabled);
                }
                finally
                {
                    CloseWindow(win);
                }
            }, TimeSpan.FromSeconds(30));
        }
        finally
        {
            Loc.Set(previousLang);
        }
    }

    [Fact]
    public async Task TypingPause_AutoTranslatesDefaultEngineAndKeepsTranslateButton()
    {
        using var scope = new DataDirScope();
        var previousLang = Loc.Current;
        Loc.Set(Lang.En);
        OnlineTranslateWindow? win = null;
        try
        {
            AppStore.SaveTranslateSettings(new TranslateSettings("bing", "auto", 10));
            var handler = new RecordingHandler
            {
                Respond = (call, _) =>
                {
                    if (call.Path == "/Translate/Get/Engines") return Json(HttpStatusCode.OK, MetadataAllOk);
                    if (call.Path == "/Translate/Post/Translate")
                    {
                        var body = JsonNode.Parse(call.Body)!.AsObject();
                        return Json(HttpStatusCode.OK, new JsonObject
                        {
                            ["translation"] = "T:" + (string?)body["text"],
                            ["target"] = "en",
                            ["engine"] = (string?)body["engine"],
                            ["engineName"] = (string?)body["engine"],
                        }.ToJsonString());
                    }
                    return new HttpResponseMessage(HttpStatusCode.NotFound);
                },
            };

            await UiHost.RunAsync(async () =>
            {
                try
                {
                    win = CreateWindow(Client(handler));
                    ShowWindow(win);
                    await WaitForMetadataAsync(win);
                    var bing = Entry(win, "bing");
                    var custom = Entry(win, "custom");
                    Assert.True(CheckOf(bing).Checked);
                    Assert.False(CheckOf(custom).Checked);

                    Field<TextBox>(win, "_input").Text = "Hello";
                    await WaitUntilAsync(() => BoxOf(bing).Text == "T:Hello", "auto translation after typing pause");

                    Assert.Single(handler.Calls, c => c.Path == "/Translate/Post/Translate");
                    Assert.True(Field<RoundedButton>(win, "_go").Enabled);
                    Assert.Equal(Loc.T("Translate"), Field<RoundedButton>(win, "_go").Text);

                    CheckOf(custom).Checked = true;
                    await WaitUntilAsync(() => BoxOf(custom).Text == "T:Hello", "auto translation on second engine check");
                    var posts = handler.Calls.Where(c => c.Path == "/Translate/Post/Translate").ToList();
                    Assert.Equal(2, posts.Count);
                    Assert.Contains(posts, c => (string?)JsonNode.Parse(c.Body)!["engine"] == "bing");
                    Assert.Contains(posts, c => (string?)JsonNode.Parse(c.Body)!["engine"] == "custom");
                }
                finally
                {
                    CloseWindow(win);
                }
            }, TimeSpan.FromSeconds(30));
        }
        finally
        {
            Loc.Set(previousLang);
        }
    }

    [Fact]
    public async Task TranslateAll_RequiresTextAndAtLeastOneEngine()
    {
        using var scope = new DataDirScope();
        var previousLang = Loc.Current;
        Loc.Set(Lang.En);
        OnlineTranslateWindow? win = null;
        try
        {
            AppStore.SaveTranslateSettings(new TranslateSettings("bing", "auto", 10));
            var handler = new RecordingHandler
            {
                Respond = (call, _) => call.Path == "/Translate/Get/Engines"
                    ? Json(HttpStatusCode.OK, MetadataAllOk)
                    : new HttpResponseMessage(HttpStatusCode.NotFound),
            };

            await UiHost.RunAsync(async () =>
            {
                try
                {
                    win = CreateWindow(Client(handler));
                    ShowWindow(win);
                    await WaitForMetadataAsync(win);
                    var status = Field<Label>(win, "_status");
                    var input = Field<TextBox>(win, "_input");

                    await CallTask(win, "TranslateAllAsync");
                    Assert.Equal(Loc.T("Enter text to translate first"), status.Text);
                    Assert.Equal(TranslateUi.HintColor, status.ForeColor);

                    foreach (var entry in Entries(win)) CheckOf(entry).Checked = false;
                    input.Text = "Hi";
                    await CallTask(win, "TranslateAllAsync");
                    Assert.Equal(Loc.T("Select at least one translation engine"), status.Text);
                    Assert.Equal(TranslateUi.HintColor, status.ForeColor);
                    Assert.DoesNotContain(handler.Calls, c => c.Path == "/Translate/Post/Translate");
                    Assert.True(Field<RoundedButton>(win, "_go").Enabled);
                }
                finally
                {
                    CloseWindow(win);
                }
            }, TimeSpan.FromSeconds(30));
        }
        finally
        {
            Loc.Set(previousLang);
        }
    }

    [Fact]
    public async Task LongSingleLineTranslation_WrapsInsideCardWithoutInflatingLayout()
    {
        using var scope = new DataDirScope();
        var previousLang = Loc.Current;
        Loc.Set(Lang.En);
        OnlineTranslateWindow? win = null;
        try
        {
            const string metadata = """
                {"default":"microsoft","engines":[
                  {"id":"microsoft","name":"Microsoft","available":true,"reason":""},
                  {"id":"xfyun","name":"Xfyun","available":true,"reason":""},
                  {"id":"doubao","name":"Doubao","available":true,"reason":""}
                ],"targets":[{"code":"zh","name":"Chinese"}]}
                """;
            var longText = string.Concat(Enumerable.Repeat(
                "亲爱的团队:我有一个紧急项目，需要立即报价和执行，包括22 kV和33 kV两套设备，作为一个完整项目。", 40));
            AppStore.SaveTranslateSettings(new TranslateSettings("microsoft", "auto", 10));
            var handler = new RecordingHandler
            {
                Respond = (call, _) =>
                {
                    if (call.Path == "/Translate/Get/Engines") return Json(HttpStatusCode.OK, metadata);
                    if (call.Path == "/Translate/Post/Translate")
                    {
                        var body = JsonNode.Parse(call.Body)!.AsObject();
                        var engine = (string?)body["engine"] ?? "";
                        return Json(HttpStatusCode.OK, new JsonObject
                        {
                            ["translation"] = engine == "xfyun" ? longText : "line1\nline2",
                            ["target"] = "zh",
                            ["engine"] = engine,
                            ["engineName"] = engine,
                        }.ToJsonString());
                    }
                    return new HttpResponseMessage(HttpStatusCode.NotFound);
                },
            };

            await UiHost.RunAsync(async () =>
            {
                try
                {
                    win = CreateWindow(Client(handler));
                    ShowWindow(win);
                    await WaitUntilAsync(() => Entries(win).Count == 3, "engine metadata");
                    foreach (var entry in Entries(win)) CheckOf(entry).Checked = true;
                    Field<TextBox>(win, "_input").Text = "Hello";
                    await CallTask(win, "TranslateAllAsync");
                    Call(win, "LayoutResults");

                    var area = Screen.FromControl(win).WorkingArea;
                    var needed = 40 + 3 * 220 + 2 * 8;
                    var expectedWidth = Math.Max(640, Math.Min(needed, area.Width));
                    await WaitUntilAsync(() => win.ClientSize.Width == expectedWidth, "window width expansion");
                    Call(win, "LayoutResults");
                    var xfyun = Entry(win, "xfyun");
                    var card = CardOf(xfyun);
                    var box = BoxOf(xfyun);
                    await WaitUntilAsync(() => card.ActualWidth > 0 && box.ActualWidth > 0, "result layout");

                    var host = Field<Panel>(win, "_resultsHost");
                    var grid = Assert.Single(card.Children.Cast<System.Windows.UIElement>().OfType<TableLayoutPanel>());
                    Assert.Equal(longText, box.Text);
                    Assert.DoesNotContain('\n', box.Text);
                    Assert.True(box.TextLength > 2000);
                    Assert.True(card.Bounds.Right <= host.ClientSize.Width,
                        $"card right={card.Bounds.Right} host={host.ClientSize.Width}");
                    Assert.True(grid.ActualWidth <= card.ActualWidth,
                        $"grid width={grid.ActualWidth} card width={card.ActualWidth}");
                    Assert.True(grid.ActualHeight <= card.ActualHeight,
                        $"grid height={grid.ActualHeight} card height={card.ActualHeight}");
                    Assert.True(box.ActualWidth <= grid.ActualWidth,
                        $"box width={box.ActualWidth} grid width={grid.ActualWidth}");
                    Assert.True(box.ActualHeight <= grid.ActualHeight,
                        $"box height={box.ActualHeight} grid height={grid.ActualHeight}");

                    var edit = (System.Windows.Controls.TextBox)typeof(TextBox)
                        .GetField("_edit", Any)!.GetValue(box)!;
                    Assert.Equal(System.Windows.TextWrapping.Wrap, edit.TextWrapping);
                    Assert.Equal(System.Windows.Controls.ScrollBarVisibility.Disabled,
                        System.Windows.Controls.ScrollViewer.GetHorizontalScrollBarVisibility(edit));
                    Assert.Equal(System.Windows.Controls.ScrollBarVisibility.Auto,
                        System.Windows.Controls.ScrollViewer.GetVerticalScrollBarVisibility(edit));
                    Assert.True(edit.ActualWidth > 0 && edit.ActualWidth < box.ActualWidth,
                        $"edit width={edit.ActualWidth} box width={box.ActualWidth}");
                    Assert.True(edit.ActualHeight > 0 && edit.ActualHeight <= box.ActualHeight,
                        $"edit height={edit.ActualHeight} box height={box.ActualHeight}");
                    Assert.True(edit.LineCount > 1, $"expected wrapped lines, got {edit.LineCount}");
                }
                finally
                {
                    CloseWindow(win);
                }
            }, TimeSpan.FromSeconds(30));
        }
        finally
        {
            Loc.Set(previousLang);
        }
    }

    [Fact]
    public async Task Window_ResizesForCardsLaysOutResultsAndHandlesKeys()
    {
        using var scope = new DataDirScope();
        var previousLang = Loc.Current;
        Loc.Set(Lang.En);
        OnlineTranslateWindow? win = null;
        try
        {
            AppStore.SaveTranslateSettings(new TranslateSettings("bing", "auto", 10));
            var handler = new RecordingHandler
            {
                Respond = (call, _) =>
                {
                    if (call.Path == "/Translate/Get/Engines") return Json(HttpStatusCode.OK, MetadataAllOk);
                    if (call.Path == "/Translate/Post/Translate")
                    {
                        var body = JsonNode.Parse(call.Body)!.AsObject();
                        return Json(HttpStatusCode.OK, new JsonObject
                        {
                            ["translation"] = "T:" + (string?)body["text"],
                            ["target"] = "en",
                            ["engine"] = (string?)body["engine"],
                            ["engineName"] = (string?)body["engine"],
                        }.ToJsonString());
                    }
                    return new HttpResponseMessage(HttpStatusCode.NotFound);
                },
            };

            await UiHost.RunAsync(async () =>
            {
                try
                {
                    win = CreateWindow(Client(handler));
                    ShowWindow(win);
                    await WaitForMetadataAsync(win);
                    await WaitUntilAsync(() => win.ClientSize.Width > 0 && win.ClientSize.Height > 0, "window layout");

                    Assert.InRange(win.ClientSize.Width, 638, 642);
                    Assert.InRange(win.ClientSize.Height, 598, 602);

                    var w = win.ClientSize.Width;
                    var h = win.ClientSize.Height;
                    Assert.Equal(13, Hit(win, 0, 0));
                    Assert.Equal(14, Hit(win, w - 1, 0));
                    Assert.Equal(16, Hit(win, 0, h - 1));
                    Assert.Equal(17, Hit(win, w - 1, h - 1));
                    Assert.Equal(10, Hit(win, 0, h / 2));
                    Assert.Equal(11, Hit(win, w - 1, h / 2));
                    Assert.Equal(12, Hit(win, w / 2, 0));
                    Assert.Equal(15, Hit(win, w / 2, h - 1));
                    Assert.Equal(0, Hit(win, w / 2, h / 2));
                    Assert.Equal(0, Hit(win, 8, h / 2));

                    CheckOf(Entry(win, "microsoft")).Checked = true;
                    CheckOf(Entry(win, "xfyun")).Checked = true;
                    CheckOf(Entry(win, "doubao")).Checked = true;

                    var area = Screen.FromControl(win).WorkingArea;
                    var needed = 40 + 4 * 220 + 3 * 8;
                    var expectedWidth = Math.Max(640, Math.Min(needed, area.Width));
                    await WaitUntilAsync(() => win.ClientSize.Width == expectedWidth, "window width expansion");
                    Assert.True(win.Left >= area.Left);

                    Call(win, "LayoutResults");
                    var host = Field<Panel>(win, "_resultsHost");
                    var cards = Entries(win).Where(e => CheckOf(e).Checked).Select(CardOf).ToList();
                    Assert.Equal(4, cards.Count);
                    Assert.False(Field<Label>(win, "_resultsHint").Visible);
                    var x = 0;
                    foreach (var card in cards)
                    {
                        Assert.True(card.Visible);
                        var b = card.Bounds;
                        Assert.Equal(x, b.X);
                        Assert.Equal(0, b.Y);
                        Assert.Equal(host.ClientSize.Height, b.Height);
                        Assert.True(b.Width > 100);
                        x += b.Width + 8;
                    }
                    Assert.Equal(host.ClientSize.Width, x - 8);

                    var input = Field<TextBox>(win, "_input");
                    var enter = Press(win, Keys.Enter, ctrl: true);
                    Assert.True(enter.Handled);
                    Assert.Equal(Loc.T("Enter text to translate first"), Field<Label>(win, "_status").Text);

                    input.Text = "Hi";
                    var send = Press(win, Keys.Enter, ctrl: true);
                    Assert.True(send.Handled);
                    await WaitUntilAsync(() =>
                        handler.Calls.Count(c => c.Path == "/Translate/Post/Translate") == 4 &&
                        Entries(win).Where(e => CheckOf(e).Checked).All(e => !Prop<bool>(e, "Running")),
                        "Ctrl+Enter translation");
                    Assert.Equal(Loc.F("Translated to {0}", Loc.T("English")), Field<Label>(win, "_status").Text);
                    Assert.Equal("T:Hi", BoxOf(Entry(win, "bing")).Text);
                    Assert.All(cards, card => Assert.True(card.Visible));

                    var esc = Press(win, Keys.Escape);
                    Assert.True(esc.Handled);
                    await WaitUntilAsync(() => win.IsDisposed || !win.Visible, "Escape close");
                }
                finally
                {
                    CloseWindow(win);
                }
            }, TimeSpan.FromSeconds(30));
        }
        finally
        {
            Loc.Set(previousLang);
        }
    }

    [Fact]
    public async Task ApplySettings_UpdatesTargetAndSelectedEngineWhileOpen()
    {
        using var scope = new DataDirScope();
        var previousLang = Loc.Current;
        Loc.Set(Lang.En);
        OnlineTranslateWindow? win = null;
        try
        {
            AppStore.SaveTranslateSettings(new TranslateSettings("bing", "fr", 14));
            var handler = new RecordingHandler
            {
                Respond = (call, _) => call.Path == "/Translate/Get/Engines"
                    ? Json(HttpStatusCode.OK, MetadataAllOk)
                    : new HttpResponseMessage(HttpStatusCode.NotFound),
            };

            await UiHost.RunAsync(async () =>
            {
                try
                {
                    win = CreateWindow(Client(handler));
                    ShowWindow(win);
                    await WaitForMetadataAsync(win);
                    var picker = Field<TargetPicker>(win, "_target");
                    Assert.Equal("auto", picker.SelectedCode);
                    Assert.True(CheckOf(Entry(win, "bing")).Checked);

                    AppStore.SaveTranslateSettings(new TranslateSettings("microsoft", "en", 16));
                    Call(win, "ApplySettings");
                    Assert.Equal("en", picker.SelectedCode);
                    Assert.True(CheckOf(Entry(win, "microsoft")).Checked);
                    Assert.False(CheckOf(Entry(win, "bing")).Checked);
                    Assert.True(CardOf(Entry(win, "microsoft")).Visible);
                    Assert.False(CardOf(Entry(win, "bing")).Visible);
                    var settings = Field<TranslateSettings>(win, "_settings");
                    Assert.Equal(new TranslateSettings("microsoft", "en", 16), settings);
                    Assert.DoesNotContain(handler.Calls, c => c.Path == "/Translate/Post/Translate");
                }
                finally
                {
                    CloseWindow(win);
                }
            }, TimeSpan.FromSeconds(30));
        }
        finally
        {
            Loc.Set(previousLang);
        }
    }

    [Fact]
    public async Task TogglingEnginesWhileTranslating_ExpandsWindowAndRoundedClipTogether()
    {
        using var scope = new DataDirScope();
        var previousLang = Loc.Current;
        Loc.Set(Lang.En);
        OnlineTranslateWindow? win = null;
        try
        {
            const string metadata = """
                {"default":"microsoft","engines":[
                  {"id":"microsoft","name":"Microsoft","available":true,"reason":""},
                  {"id":"xfyun","name":"Xfyun","available":true,"reason":""},
                  {"id":"doubao","name":"Doubao","available":true,"reason":""}
                ],"targets":[{"code":"zh","name":"Chinese"},{"code":"en","name":"English"}]}
                """;
            AppStore.SaveTranslateSettings(new TranslateSettings("microsoft", "auto", 10));
            var handler = new RecordingHandler
            {
                Respond = (call, _) =>
                {
                    if (call.Path == "/Translate/Get/Engines") return Json(HttpStatusCode.OK, metadata);
                    if (call.Path == "/Translate/Post/Translate")
                    {
                        var body = JsonNode.Parse(call.Body)!.AsObject();
                        var engine = (string?)body["engine"] ?? "";
                        return Json(HttpStatusCode.OK, new JsonObject
                        {
                            ["translation"] = engine == "doubao" ? "notebook" : "Notebook",
                            ["target"] = "en",
                            ["engine"] = engine,
                            ["engineName"] = engine,
                        }.ToJsonString());
                    }
                    return new HttpResponseMessage(HttpStatusCode.NotFound);
                },
            };

            await UiHost.RunAsync(async () =>
            {
                try
                {
                    win = CreateWindow(Client(handler));
                    ShowWindow(win);
                    await WaitUntilAsync(() => Entries(win).Count == 3, "engine metadata");

                    Field<TextBox>(win, "_input").Text = "笔记本";
                    await CallTask(win, "TranslateAllAsync");
                    Assert.Equal("Notebook", BoxOf(Entry(win, "microsoft")).Text);

                    var resizes = 0;
                    win.Resize += (_, _) => resizes++;

                    CheckOf(Entry(win, "xfyun")).Checked = true;
                    await WaitUntilAsync(() => BoxOf(Entry(win, "xfyun")).Text == "Notebook", "xfyun result");
                    CheckOf(Entry(win, "doubao")).Checked = true;
                    await WaitUntilAsync(() => BoxOf(Entry(win, "doubao")).Text == "notebook", "doubao result");

                    var area = Screen.FromControl(win).WorkingArea;
                    var needed = 40 + 3 * 220 + 2 * 8;
                    var expectedWidth = Math.Max(640, Math.Min(needed, area.Width));
                    await WaitUntilAsync(() => win.ClientSize.Width == expectedWidth, "window width expansion");
                    Assert.True(resizes > 0, "Form.Resize must fire when the window expands");

                    var host = Field<Panel>(win, "_resultsHost");
                    var cards = new[] { Entry(win, "microsoft"), Entry(win, "xfyun"), Entry(win, "doubao") }
                        .Select(CardOf).ToList();
                    await WaitUntilAsync(() =>
                        cards.All(c => c.Visible && c.Bounds.Width == 220 && c.Bounds.Height == host.ClientSize.Height),
                        "cards laid out across the expanded host");
                    Assert.Equal(expectedWidth - 40, host.ClientSize.Width);
                    for (var i = 0; i < cards.Count; i++)
                    {
                        Assert.Equal(i * 228, cards[i].Bounds.X);
                        Assert.Equal(0, cards[i].Bounds.Y);
                        Assert.True(cards[i].Bounds.Right <= host.ClientSize.Width);
                    }

                    // The rounded surface clip must cover the whole expanded window, not the old 640 width.
                    var surface = (System.Windows.Forms.FormSurface)win.Content;
                    var clip = Assert.IsType<System.Windows.Media.RectangleGeometry>(surface.Clip);
                    Assert.InRange(surface.ActualWidth, expectedWidth - 0.5, expectedWidth + 0.5);
                    Assert.InRange(clip.Bounds.X, -0.5, 0.5);
                    Assert.InRange(clip.Bounds.Y, -0.5, 0.5);
                    Assert.InRange(clip.Bounds.Width, expectedWidth - 1.0, expectedWidth + 1.0);
                    Assert.InRange(clip.Bounds.Height, win.ClientSize.Height - 1.0, win.ClientSize.Height + 1.0);
                    Assert.True(surface.CornerRadius > 0);
                    Assert.Equal(surface.CornerRadius, clip.RadiusX);
                    Assert.Equal(surface.CornerRadius, clip.RadiusY);
                }
                finally
                {
                    CloseWindow(win);
                }
            }, TimeSpan.FromSeconds(30));
        }
        finally
        {
            Loc.Set(previousLang);
        }
    }

    private static void SelectCombo(ComboBox box, string value)
    {
        foreach (var item in box.Items.Cast<object>())
        {
            if (item is ComboOption option && Equals(option.Value, value))
            {
                box.SelectedItem = item;
                return;
            }
        }
        throw new Xunit.Sdk.XunitException($"Combo value {value} was not found.");
    }

    [Fact]
    public void SettingsDialog_TranslatePageReadsAndAppliesDefaultsAndShortcuts()
    {
        var root = Path.Combine(Path.GetTempPath(), "BkCad.Translate.Tests", Guid.NewGuid().ToString("N"));
        var dataDir = Path.Combine(root, "data");
        Directory.CreateDirectory(dataDir);
        var previousData = Environment.GetEnvironmentVariable("BKCad_DATA");
        var previousLang = Loc.Current;
        Environment.SetEnvironmentVariable("BKCad_DATA", dataDir);
        RoamService.Shared.SetSessionForTests("alice", "test-token");
        try
        {
            UiHost.Run(() =>
            {
                try
                {
                    Loc.Set(Lang.En);
                    TranslateAccess.Adopt(new TranslateEnginesPayload(
                        "bing",
                        [
                            new TranslateEngineInfo("bing", "Bing", true, ""),
                            new TranslateEngineInfo("microsoft", "Microsoft", true, ""),
                        ],
                        []));
                    ScreenTranslator.SetEnabled(true);
                    ScreenTranslateHotkey.CommitEdit(ScreenTranslateHotkey.Default);
                    TranslateWindowHotkey.CommitEdit(TranslateWindowHotkey.Default);

                    var calls = new List<string>();
                    var actions = new SettingsDialogActions(
                        (key, _) => calls.Add("setting:" + key),
                        _ => calls.Add("theme"),
                        _ => calls.Add("language"),
                        _ => calls.Add("drafting"),
                        new MailAccountBook(),
                        new MailStorageSettings(),
                        new MailPreferences(),
                        _ => calls.Add("mail"),
                        _ => calls.Add("mail-prefs"));
                    var ctor = typeof(SettingsDialog).GetConstructors(Any).Single();
                    using var dialog = (SettingsDialog)ctor.Invoke(
                        new object[] { new EditorSettings(), ThemeMode.System, actions });

                    var translateOn = Field<CheckBox>(dialog, "_translateOn");
                    var target = Field<ComboBox>(dialog, "_translateTarget");
                    var engine = Field<ComboBox>(dialog, "_translateEngine");
                    var font = Field<TextBox>(dialog, "_translateFont");
                    var shot = Field<HotkeyBox>(dialog, "_shotHotkey");
                    var windowKey = Field<HotkeyBox>(dialog, "_windowHotkey");

                    Assert.True(translateOn.Checked);
                    Assert.Equal(33, target.Items.Count);
                    Assert.Equal(2, engine.Items.Count);
                    Assert.Equal(TranslateProtocol.AutoTarget, Dlg.SelectedValue<string>(target));
                    Assert.Equal("bing", Dlg.SelectedValue<string>(engine));
                    Assert.Equal("10", font.Text);
                    Assert.Equal(ScreenTranslateHotkey.Default, shot.Gesture);
                    Assert.Equal(TranslateWindowHotkey.Default, windowKey.Gesture);

                    Assert.Equal(6, (int)Call(dialog, "ReadMinFontPt", "5")!);
                    Assert.Equal(10, (int)Call(dialog, "ReadMinFontPt", "abc")!);
                    Assert.Equal(72, (int)Call(dialog, "ReadMinFontPt", "999")!);

                    SelectCombo(engine, "microsoft");
                    SelectCombo(target, "ja");
                    font.Text = "200";
                    translateOn.Checked = false;
                    var shotGesture = new HotkeyGesture(HotkeyGesture.ModControl | HotkeyGesture.ModAlt, 0x53);
                    var windowGesture = new HotkeyGesture(HotkeyGesture.ModControl | HotkeyGesture.ModShift, 0x54);
                    shot.Gesture = shotGesture;
                    windowKey.Gesture = windowGesture;

                    Assert.True((bool)Call(dialog, "Apply")!);

                    Assert.Equal(new TranslateSettings("microsoft", "ja", 72), AppStore.LoadTranslateSettings());
                    Assert.Equal("""{"engine":"microsoft","target":"ja","minFontPt":72}""",
                        File.ReadAllText(Path.Combine(dataDir, "translate-settings.json")).Trim());
                    Assert.False(AppStore.LoadTranslateEnabled());
                    Assert.False(ScreenTranslator.Enabled);
                    Assert.Equal("Ctrl+Alt+S", AppStore.LoadHotkey());
                    Assert.Equal(shotGesture, ScreenTranslateHotkey.Current);
                    Assert.Equal("Ctrl+Shift+T", AppStore.LoadWindowHotkey());
                    Assert.Equal(windowGesture, TranslateWindowHotkey.Current);

                    font.Text = "5";
                    Assert.True((bool)Call(dialog, "Apply")!);
                    Assert.Equal(6, AppStore.LoadTranslateSettings().MinFontPt);
                    Assert.Equal("Ctrl+Alt+S", AppStore.LoadHotkey());
                    Assert.Equal("Ctrl+Shift+T", AppStore.LoadWindowHotkey());
                }
                finally
                {
                    TranslateAccess.Reset();
                    ScreenTranslator.SetEnabled(true);
                    ScreenTranslateHotkey.CommitEdit(ScreenTranslateHotkey.Default);
                    TranslateWindowHotkey.CommitEdit(TranslateWindowHotkey.Default);
                    Loc.Set(previousLang);
                }
            }, TimeSpan.FromSeconds(30));
        }
        finally
        {
            RoamService.Shared.ClearSessionForTests();
            Environment.SetEnvironmentVariable("BKCad_DATA", previousData);
            try { Directory.Delete(root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public async Task Metadata_WhenAccountRefused_ShowsMessageDisablesGoAndOffersNoEngines()
    {
        using var scope = new DataDirScope();
        var previousLang = Loc.Current;
        Loc.Set(Lang.En);
        OnlineTranslateWindow? win = null;
        try
        {
            var handler = new RecordingHandler
            {
                Respond = (call, _) => call.Path == "/Translate/Get/Engines"
                    ? Json(HttpStatusCode.Forbidden,
                        """{"error":{"code":"translate_disabled","message":"该账号未开通翻译服务，请联系管理员在「翻译服务管理」中开通。"}}""")
                    : new HttpResponseMessage(HttpStatusCode.NotFound),
            };

            await UiHost.RunAsync(async () =>
            {
                try
                {
                    win = CreateWindow(Client(handler));
                    var message = Field<Label>(win, "_engineMessage");
                    Assert.Equal(Loc.T("Loading engines..."), message.Text);
                    Assert.Empty(Entries(win));
                    Assert.False(Field<RoundedButton>(win, "_go").Enabled);

                    ShowWindow(win);
                    await WaitUntilAsync(() => TranslateAccess.IsBlocked && message.Visible, "refused account message");

                    Assert.Empty(Entries(win));
                    Assert.True(TranslateAccess.IsBlocked);
                    Assert.True(message.Visible);
                    Assert.Equal(TranslateAccess.DisabledMessage, message.Text);
                    Assert.Equal(TranslateUi.ErrorColor, message.ForeColor);
                    Assert.False(Field<RoundedButton>(win, "_go").Enabled);
                    var status = Field<Label>(win, "_status");
                    Assert.Equal(TranslateAccess.DisabledMessage, status.Text);
                    Assert.Equal(TranslateUi.ErrorColor, status.ForeColor);
                    Assert.DoesNotContain(handler.Calls, c => c.Path == "/Translate/Post/Translate");
                }
                finally
                {
                    CloseWindow(win);
                }
            }, TimeSpan.FromSeconds(30));
        }
        finally
        {
            Loc.Set(previousLang);
        }
    }

    [Fact]
    public async Task Metadata_WhenNoEngineIsAssigned_ShowsAdminMessage()
    {
        using var scope = new DataDirScope();
        var previousLang = Loc.Current;
        Loc.Set(Lang.En);
        OnlineTranslateWindow? win = null;
        try
        {
            var handler = new RecordingHandler
            {
                Respond = (call, _) => call.Path == "/Translate/Get/Engines"
                    ? Json(HttpStatusCode.OK, """
                        {"default":"bing","engines":[
                          {"id":"bing","name":"Bing","available":false,"reason":"not assigned"}
                        ],"targets":[]}
                        """)
                    : new HttpResponseMessage(HttpStatusCode.NotFound),
            };

            await UiHost.RunAsync(async () =>
            {
                try
                {
                    win = CreateWindow(Client(handler));
                    ShowWindow(win);
                    var message = Field<Label>(win, "_engineMessage");
                    var expected = Loc.T("No translation engine is assigned to this account. Contact your administrator.");
                    await WaitUntilAsync(() =>
                        TranslateAccess.State == TranslateAccessState.Enabled && message.Text == expected, "no-engine message");

                    Assert.Empty(Entries(win));
                    Assert.True(message.Visible);
                    Assert.Equal(TranslateUi.ErrorColor, message.ForeColor);
                    Assert.False(Field<RoundedButton>(win, "_go").Enabled);
                    Assert.DoesNotContain(handler.Calls, c => c.Path == "/Translate/Post/Translate");
                }
                finally
                {
                    CloseWindow(win);
                }
            }, TimeSpan.FromSeconds(30));
        }
        finally
        {
            Loc.Set(previousLang);
        }
    }

    [Fact]
    public async Task Metadata_WhenLoadFails_ShowsErrorAndOffersNoBuiltInEngines()
    {
        using var scope = new DataDirScope();
        var previousLang = Loc.Current;
        Loc.Set(Lang.En);
        OnlineTranslateWindow? win = null;
        try
        {
            var handler = new RecordingHandler
            {
                Respond = (call, _) => call.Path == "/Translate/Get/Engines"
                    ? new HttpResponseMessage(HttpStatusCode.InternalServerError)
                    : new HttpResponseMessage(HttpStatusCode.NotFound),
            };

            await UiHost.RunAsync(async () =>
            {
                try
                {
                    win = CreateWindow(Client(handler));
                    ShowWindow(win);
                    var message = Field<Label>(win, "_engineMessage");
                    var expected = Loc.F("The translation service returned HTTP {0}.", 500);
                    await WaitUntilAsync(() => message.Text == expected, "metadata failure message");

                    Assert.Empty(Entries(win));
                    Assert.True(message.Visible);
                    Assert.Equal(TranslateUi.ErrorColor, message.ForeColor);
                    Assert.False(Field<RoundedButton>(win, "_go").Enabled);
                }
                finally
                {
                    CloseWindow(win);
                }
            }, TimeSpan.FromSeconds(30));
        }
        finally
        {
            Loc.Set(previousLang);
        }
    }

    [Fact]
    public async Task ShowWindow_IsIgnoredWhileAccountIsRefused()
    {
        using var scope = new DataDirScope();
        await UiHost.RunAsync(async () =>
        {
            TranslateAccess.NoteException(new TranslateApiException("translate_disabled", "off"));
            OnlineTranslateWindow.ShowWindow();
            await Task.CompletedTask;
            var instance = typeof(OnlineTranslateWindow).GetField("_instance", Any)!.GetValue(null);
            Assert.Null(instance);
            Assert.True(TranslateAccess.IsBlocked);
        }, TimeSpan.FromSeconds(30));
    }

    private static SettingsDialog CreateSettingsDialog(Action<string>? notice = null)
    {
        var actions = new SettingsDialogActions(
            (_, _) => { },
            _ => { },
            _ => { },
            _ => { },
            new MailAccountBook(),
            new MailStorageSettings(),
            new MailPreferences(),
            _ => { },
            _ => { });
        var ctor = typeof(SettingsDialog).GetConstructors(Any).Single();
        var dialog = (SettingsDialog)ctor.Invoke(new object[] { new EditorSettings(), ThemeMode.System, actions });
        if (notice != null)
            typeof(SettingsDialog).GetField("_translateNotice", Any)!.SetValue(dialog, notice);
        return dialog;
    }

    [Fact]
    public async Task SettingsDialog_ShownRefreshRefusesAccountAndUnchecksTranslateBoxes()
    {
        var root = Path.Combine(Path.GetTempPath(), "BkCad.Translate.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var previousData = Environment.GetEnvironmentVariable("BKCad_DATA");
        var previousLang = Loc.Current;
        var oldFactory = TranslateAccess.ClientFactory;
        Environment.SetEnvironmentVariable("BKCad_DATA", root);
        RoamService.Shared.SetSessionForTests("alice", "test-token");
        var handler = new RecordingHandler
        {
            Respond = (call, _) => call.Path == "/Translate/Get/Engines"
                ? Json(HttpStatusCode.Forbidden,
                    """{"error":{"code":"translate_disabled","message":"off"}}""")
                : new HttpResponseMessage(HttpStatusCode.NotFound),
        };
        try
        {
            await UiHost.RunAsync(async () =>
            {
                try
                {
                    Loc.Set(Lang.En);
                    TranslateAccess.Reset();
                    TrayTools.SetKeys(Array.Empty<string>());
                    ScreenTranslator.SetEnabled(true);
                    TranslateAccess.ClientFactory = () => Client(handler);

                    using var dialog = CreateSettingsDialog();
                    var translateOn = Field<CheckBox>(dialog, "_translateOn");
                    var onlineOn = Field<CheckBox>(dialog, "_onlineTranslateOn");
                    var hint = Field<Label>(dialog, "_translateEngineHint");
                    var engine = Field<ComboBox>(dialog, "_translateEngine");
                    Assert.True(translateOn.Checked);
                    Assert.True(onlineOn.Checked);

                    await CallTask(dialog, "RefreshAccessAsync");

                    Assert.True(TranslateAccess.IsBlocked);
                    Assert.False(translateOn.Checked);
                    Assert.False(onlineOn.Checked);
                    Assert.Equal(TranslateAccess.DisabledMessage, hint.Text);
                    Assert.Equal(ThemeManager.Active.Danger, hint.ForeColor);
                    var only = Assert.Single(engine.Items.Cast<ComboOption>());
                    Assert.Equal("", only.Value);
                    Assert.Equal("No translation engine available", only.ToString());
                    Assert.Equal("", Dlg.SelectedValue<string>(engine));
                }
                finally
                {
                    TranslateAccess.Reset();
                    TranslateAccess.ClientFactory = oldFactory;
                    TrayTools.SetKeys(Array.Empty<string>());
                    ScreenTranslator.SetEnabled(true);
                }
            }, TimeSpan.FromSeconds(30));
        }
        finally
        {
            Loc.Set(previousLang);
            RoamService.Shared.ClearSessionForTests();
            Environment.SetEnvironmentVariable("BKCad_DATA", previousData);
            try { Directory.Delete(root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public void SettingsDialog_TogglingTranslateChecksServerAndRevertsWhenRefused()
    {
        var root = Path.Combine(Path.GetTempPath(), "BkCad.Translate.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var previousData = Environment.GetEnvironmentVariable("BKCad_DATA");
        var previousLang = Loc.Current;
        var oldFactory = TranslateAccess.ClientFactory;
        Environment.SetEnvironmentVariable("BKCad_DATA", root);
        RoamService.Shared.SetSessionForTests("alice", "test-token");
        var handler = new RecordingHandler
        {
            Respond = (call, _) => call.Path == "/Translate/Get/Engines"
                ? Json(HttpStatusCode.Forbidden,
                    """{"error":{"code":"translate_disabled","message":"该账号未开通翻译服务，请联系管理员在「翻译服务管理」中开通。"}}""")
                : new HttpResponseMessage(HttpStatusCode.NotFound),
        };
        try
        {
            UiHost.Run(() =>
            {
                try
                {
                    Loc.Set(Lang.En);
                    TranslateAccess.Reset();
                    TrayTools.SetKeys(Array.Empty<string>());
                    TrayTools.SetEnabled(TrayTool.OnlineTranslate, false);
                    ScreenTranslator.SetEnabled(false);
                    TranslateAccess.ClientFactory = () => Client(handler);

                    var notices = new List<string>();
                    using var dialog = CreateSettingsDialog(m => notices.Add(m));
                    var translateOn = Field<CheckBox>(dialog, "_translateOn");
                    var onlineOn = Field<CheckBox>(dialog, "_onlineTranslateOn");
                    var hint = Field<Label>(dialog, "_translateEngineHint");
                    var engine = Field<ComboBox>(dialog, "_translateEngine");
                    Assert.False(translateOn.Checked);
                    Assert.False(onlineOn.Checked);
                    Assert.Equal(Loc.T("Xfyun Translate (new)"), engine.Items[0]!.ToString());

                    translateOn.Checked = true;
                    Assert.Single(handler.Calls);
                    Assert.Equal("/Translate/Get/Engines", handler.Calls[0].Path);
                    Assert.False(translateOn.Checked);
                    Assert.Equal(new[] { TranslateAccess.DisabledMessage }, notices);
                    Assert.Equal(TranslateAccess.DisabledMessage, hint.Text);
                    Assert.Equal(ThemeManager.Active.Danger, hint.ForeColor);
                    var only = Assert.Single(engine.Items.Cast<ComboOption>());
                    Assert.Equal("No translation engine available", only.ToString());
                    Assert.Equal(Cursors.Default, dialog.Cursor);

                    onlineOn.Checked = true;
                    Assert.Equal(2, handler.Calls.Count);
                    Assert.False(onlineOn.Checked);
                    Assert.Equal(new[] { TranslateAccess.DisabledMessage, TranslateAccess.DisabledMessage }, notices);

                    // Even if a checked box slips through while the account is blocked, OK refuses to apply.
                    typeof(SettingsDialog).GetField("_suppressAccessCheck", Any)!.SetValue(dialog, true);
                    translateOn.Checked = true;
                    typeof(SettingsDialog).GetField("_suppressAccessCheck", Any)!.SetValue(dialog, false);
                    Assert.False((bool)Call(dialog, "Apply")!);
                    Assert.Equal(3, notices.Count);
                }
                finally
                {
                    TranslateAccess.Reset();
                    TranslateAccess.ClientFactory = oldFactory;
                    TrayTools.SetKeys(Array.Empty<string>());
                    ScreenTranslator.SetEnabled(true);
                }
            }, TimeSpan.FromSeconds(30));
        }
        finally
        {
            Loc.Set(previousLang);
            RoamService.Shared.ClearSessionForTests();
            Environment.SetEnvironmentVariable("BKCad_DATA", previousData);
            try { Directory.Delete(root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public void SettingsDialog_TogglingTranslateWhenEnabledLoadsOnlyServerAvailableEngines()
    {
        var root = Path.Combine(Path.GetTempPath(), "BkCad.Translate.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var previousData = Environment.GetEnvironmentVariable("BKCad_DATA");
        var previousLang = Loc.Current;
        var oldFactory = TranslateAccess.ClientFactory;
        Environment.SetEnvironmentVariable("BKCad_DATA", root);
        RoamService.Shared.SetSessionForTests("alice", "test-token");
        var handler = new RecordingHandler
        {
            Respond = (call, _) => call.Path == "/Translate/Get/Engines"
                ? Json(HttpStatusCode.OK, """
                    {"default":"doubao","engines":[
                      {"id":"bing","name":"Bing","available":true,"reason":""},
                      {"id":"microsoft","name":"Microsoft","available":false,"reason":"Azure key missing"},
                      {"id":"custom","name":"Custom Engine","available":true,"reason":""}
                    ],"targets":[]}
                    """)
                : new HttpResponseMessage(HttpStatusCode.NotFound),
        };
        try
        {
            UiHost.Run(() =>
            {
                try
                {
                    Loc.Set(Lang.En);
                    TranslateAccess.Reset();
                    TrayTools.SetKeys(Array.Empty<string>());
                    TrayTools.SetEnabled(TrayTool.OnlineTranslate, false);
                    ScreenTranslator.SetEnabled(false);
                    AppStore.SaveTranslateSettings(new TranslateSettings("microsoft", "auto", 10));
                    TranslateAccess.ClientFactory = () => Client(handler);

                    var notices = new List<string>();
                    using var dialog = CreateSettingsDialog(m => notices.Add(m));
                    var translateOn = Field<CheckBox>(dialog, "_translateOn");
                    var onlineOn = Field<CheckBox>(dialog, "_onlineTranslateOn");
                    var hint = Field<Label>(dialog, "_translateEngineHint");
                    var engine = Field<ComboBox>(dialog, "_translateEngine");
                    Assert.False(translateOn.Checked);
                    Assert.False(onlineOn.Checked);
                    Assert.Equal("microsoft", Dlg.SelectedValue<string>(engine));

                    translateOn.Checked = true;
                    Assert.True(translateOn.Checked);
                    Assert.Empty(notices);
                    Assert.Equal(
                        Loc.T("Engines are assigned to your account by the server. Only the engines enabled for this account are listed."),
                        hint.Text);
                    Assert.Equal(ThemeManager.Active.FgMuted, hint.ForeColor);
                    Assert.Equal(new[] { "bing", "custom" },
                        engine.Items.Cast<ComboOption>().Select(o => (string?)o.Value).ToArray());
                    Assert.Equal("bing", Dlg.SelectedValue<string>(engine));

                    onlineOn.Checked = true;
                    Assert.True(onlineOn.Checked);
                    Assert.Empty(notices);
                    Assert.Equal(2, handler.Calls.Count);
                    Assert.All(handler.Calls, c => Assert.Equal("/Translate/Get/Engines", c.Path));
                }
                finally
                {
                    TranslateAccess.Reset();
                    TranslateAccess.ClientFactory = oldFactory;
                    TrayTools.SetKeys(Array.Empty<string>());
                    ScreenTranslator.SetEnabled(true);
                }
            }, TimeSpan.FromSeconds(30));
        }
        finally
        {
            Loc.Set(previousLang);
            RoamService.Shared.ClearSessionForTests();
            Environment.SetEnvironmentVariable("BKCad_DATA", previousData);
            try { Directory.Delete(root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public void SettingsDialog_EnabledWithNoEnginesShowsHintAndShortPlaceholder()
    {
        var root = Path.Combine(Path.GetTempPath(), "BkCad.Translate.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var previousData = Environment.GetEnvironmentVariable("BKCad_DATA");
        var previousLang = Loc.Current;
        var oldFactory = TranslateAccess.ClientFactory;
        Environment.SetEnvironmentVariable("BKCad_DATA", root);
        RoamService.Shared.SetSessionForTests("alice", "test-token");
        var handler = new RecordingHandler
        {
            Respond = (call, _) => call.Path == "/Translate/Get/Engines"
                ? Json(HttpStatusCode.OK, """
                    {"default":"bing","engines":[
                      {"id":"bing","name":"Bing","available":false,"reason":"not assigned"}
                    ],"targets":[]}
                    """)
                : new HttpResponseMessage(HttpStatusCode.NotFound),
        };
        try
        {
            UiHost.Run(() =>
            {
                try
                {
                    Loc.Set(Lang.En);
                    TranslateAccess.Reset();
                    TrayTools.SetKeys(Array.Empty<string>());
                    TrayTools.SetEnabled(TrayTool.OnlineTranslate, false);
                    ScreenTranslator.SetEnabled(false);
                    TranslateAccess.ClientFactory = () => Client(handler);

                    var notices = new List<string>();
                    using var dialog = CreateSettingsDialog(m => notices.Add(m));
                    var translateOn = Field<CheckBox>(dialog, "_translateOn");
                    var hint = Field<Label>(dialog, "_translateEngineHint");
                    var engine = Field<ComboBox>(dialog, "_translateEngine");

                    translateOn.Checked = true;

                    Assert.True(translateOn.Checked);
                    Assert.Empty(notices);
                    Assert.Equal(
                        Loc.T("No translation engine is assigned to this account. Contact your administrator."),
                        hint.Text);
                    Assert.Equal(ThemeManager.Active.Danger, hint.ForeColor);
                    var only = Assert.Single(engine.Items.Cast<ComboOption>());
                    Assert.Equal("", only.Value);
                    Assert.Equal("No translation engine available", only.ToString());
                    Assert.Equal("", Dlg.SelectedValue<string>(engine));
                }
                finally
                {
                    TranslateAccess.Reset();
                    TranslateAccess.ClientFactory = oldFactory;
                    TrayTools.SetKeys(Array.Empty<string>());
                    ScreenTranslator.SetEnabled(true);
                }
            }, TimeSpan.FromSeconds(30));
        }
        finally
        {
            Loc.Set(previousLang);
            RoamService.Shared.ClearSessionForTests();
            Environment.SetEnvironmentVariable("BKCad_DATA", previousData);
            try { Directory.Delete(root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public void Notice_MeasuresWrapsAndPositionsLikeTheOriginal()
    {
        UiHost.Run(() =>
        {
            using var font = TranslateUi.BodyFont();
            var shortText = TranslateNoticeWindow.MeasureContent("Short notice", font);
            Assert.False(shortText.Wrap);
            Assert.True(shortText.Width > 1 && shortText.Width < TranslateNoticeWindow.MaxTextWidth);
            Assert.True(shortText.Height > 1);

            var longText = TranslateNoticeWindow.MeasureContent(new string('长', 120), font);
            Assert.True(longText.Wrap);
            Assert.Equal(TranslateNoticeWindow.MaxTextWidth, longText.Width);
            Assert.True(longText.Height > shortText.Height);

            var screen = new Rectangle(0, 0, 1920, 1080);
            Assert.Equal(new Point(140, 116),
                TranslateNoticeWindow.Place(new Rectangle(100, 100, 200, 80), new Point(0, 0), new Size(120, 40), screen));
            Assert.Equal(new Point(440, 324),
                TranslateNoticeWindow.Place(null, new Point(500, 300), new Size(120, 40), screen));
            Assert.Equal(new Point(8, 1032),
                TranslateNoticeWindow.Place(null, new Point(10, 1070), new Size(200, 40), screen));
            var virtualScreen = new Rectangle(-1920, 0, 3840, 1080);
            Assert.Equal(new Point(-1890, 66),
                TranslateNoticeWindow.Place(new Rectangle(-1900, 50, 100, 40), new Point(0, 0), new Size(80, 30), virtualScreen));
        }, TimeSpan.FromSeconds(30));
    }

    [Fact]
    public void Notice_RendersRoundedErrorPillWithText()
    {
        UiHost.Run(() =>
        {
            var notice = new TranslateNoticeWindow("Sign in first", true, null);
            try
            {
                var w = (int)Math.Ceiling(notice.NoticeWidth);
                var h = (int)Math.Ceiling(notice.NoticeHeight);
                Assert.True(w > 32 && h > 20);
                var visual = new System.Windows.Media.DrawingVisual();
                using (var dc = visual.RenderOpen()) notice.Draw(dc, w, h);
                var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(w, h, 96, 96,
                    System.Windows.Media.PixelFormats.Pbgra32);
                bmp.Render(visual);
                var px = new byte[w * h * 4];
                bmp.CopyPixels(px, w * 4, 0);
                byte A(int x, int y) => px[(y * w + x) * 4 + 3];
                byte B(int x, int y) => px[(y * w + x) * 4 + 0];
                byte G(int x, int y) => px[(y * w + x) * 4 + 1];
                byte R(int x, int y) => px[(y * w + x) * 4 + 2];

                Assert.True(A(0, 0) < 64, $"corner should stay transparent, alpha={A(0, 0)}");
                var midY = h / 2;
                Assert.True(A(2, midY) > 200 && R(2, midY) > 230 && G(2, midY) >= 225 && B(2, midY) >= 225,
                    $"error background missing at (2,{midY})");
                Assert.True(A(w - 3, midY) > 200, "right edge missing");
                Assert.True(A(w / 2, 1) > 200 && A(w / 2, h - 2) > 200, "top/bottom edges missing");
                var textPixels = 0;
                for (var x = 16; x < w - 16; x++)
                {
                    var anyDark = false;
                    for (var y = 8; y < h - 8 && !anyDark; y++)
                        if (A(x, y) > 200 && R(x, y) < 180 && G(x, y) < 120) anyDark = true;
                    if (anyDark) textPixels++;
                }
                Assert.True(textPixels > 0, "error text was not drawn");
            }
            finally
            {
                notice.Close();
            }
        }, TimeSpan.FromSeconds(30));
    }
}
