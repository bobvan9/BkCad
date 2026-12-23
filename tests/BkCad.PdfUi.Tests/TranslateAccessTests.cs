using System.Net;
using System.Net.Http;
using System.Text;
using BkCad.App.Translate;
using BkCad.Editor;

namespace BkCad.PdfUi.Tests;

public sealed class TranslateAccessTests
{
    private sealed class FakeHandler : HttpMessageHandler
    {
        public sealed record Call(string Method, string Path, string? Authorization, bool HasClientVersion);

        private readonly List<Call> _calls = new();

        public Func<Call, HttpResponseMessage> Respond { get; set; } =
            _ => new HttpResponseMessage(HttpStatusCode.OK);

        public IReadOnlyList<Call> Calls
        {
            get { lock (_calls) return _calls.ToList(); }
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var auth = request.Headers.Authorization;
            var call = new Call(
                request.Method.Method,
                request.RequestUri?.AbsolutePath ?? "",
                auth == null ? null : $"{auth.Scheme} {auth.Parameter}",
                request.Headers.Contains("X-Client-Version"));
            lock (_calls) _calls.Add(call);
            return Task.FromResult(Respond(call));
        }
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string json) => new(status)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json"),
    };

    private static ErpTranslateClient Client(FakeHandler handler, string? token = "tok-1") =>
        new(new HttpClient(handler), "https://erp.test/", () => token, (_, _) => Task.FromResult<string?>(null));

    private sealed class Scope : IDisposable
    {
        private readonly Lang _oldLang;
        private readonly Func<ErpTranslateClient> _oldFactory;

        public Scope()
        {
            _oldLang = Loc.Current;
            _oldFactory = TranslateAccess.ClientFactory;
            Loc.Set(Lang.En);
            TranslateAccess.Reset();
        }

        public void Dispose()
        {
            TranslateAccess.Reset();
            TranslateAccess.ClientFactory = _oldFactory;
            Loc.Set(_oldLang);
        }
    }

    [Fact]
    public async Task RefreshAsync_Enabled_AdoptsAvailableEnginesAndFiltersUnavailable()
    {
        using var scope = new Scope();
        var handler = new FakeHandler
        {
            Respond = _ => Json(HttpStatusCode.OK, """
                {"default":"doubao","engines":[
                  {"id":"bing","name":"Bing","available":true,"reason":""},
                  {"id":" BING ","name":"Bing duplicate","available":true,"reason":""},
                  {"id":"microsoft","name":"Microsoft","available":false,"reason":"Azure key missing"},
                  {"id":"custom","name":"Custom Engine","available":true,"reason":""},
                  {"id":"  ","name":"bad","available":true,"reason":""}
                ],"targets":[{"code":"zh","name":"Chinese"}]}
                """),
        };

        var result = await TranslateAccess.RefreshAsync(Client(handler));

        var call = Assert.Single(handler.Calls);
        Assert.Equal("GET", call.Method);
        Assert.Equal("/Translate/Get/Engines", call.Path);
        Assert.Equal("Bearer tok-1", call.Authorization);
        Assert.False(call.HasClientVersion);

        Assert.Equal(TranslateAccessState.Enabled, result.State);
        Assert.Equal("", result.Message);
        Assert.NotNull(result.Payload);
        Assert.Equal(TranslateAccessState.Enabled, TranslateAccess.State);
        Assert.False(TranslateAccess.IsBlocked);
        Assert.True(TranslateAccess.IsAllowed);
        Assert.NotNull(TranslateAccess.Payload);
        Assert.Equal(new[] { "bing", "custom" },
            TranslateAccess.AvailableEngines.Select(e => e.Id).ToArray());
        Assert.Equal("Bing", TranslateAccess.AvailableEngines[0].Name);
        Assert.Equal("Custom Engine", TranslateAccess.AvailableEngines[1].Name);
    }

    [Fact]
    public async Task RefreshAsync_Disabled_OnAccountRefusedErrorEnvelope()
    {
        using var scope = new Scope();
        var handler = new FakeHandler
        {
            Respond = _ => Json(HttpStatusCode.Forbidden,
                """{"error":{"code":"translate_disabled","message":"该账号未开通翻译服务，请联系管理员在「翻译服务管理」中开通。"}}"""),
        };
        var changes = 0;
        Action onChange = () => changes++;
        TranslateAccess.Changed += onChange;
        try
        {
            var result = await TranslateAccess.RefreshAsync(Client(handler));
            Assert.Equal(TranslateAccessState.Disabled, result.State);
            Assert.Equal(TranslateAccess.DisabledMessage, result.Message);
            Assert.Null(result.Payload);
            Assert.True(TranslateAccess.IsBlocked);
            Assert.False(TranslateAccess.IsAllowed);
            Assert.Equal(TranslateAccessState.Disabled, TranslateAccess.State);
            Assert.Null(TranslateAccess.Payload);
            Assert.Empty(TranslateAccess.AvailableEngines);
            Assert.Equal(1, changes);
            Assert.Equal("bing", TranslateAccess.ResolveEngine(" Bing "));
        }
        finally
        {
            TranslateAccess.Changed -= onChange;
        }
    }

    [Fact]
    public async Task RefreshAsync_ForbiddenWithoutCode_AlsoDisables()
    {
        using var scope = new Scope();
        var handler = new FakeHandler
        {
            Respond = _ => new HttpResponseMessage(HttpStatusCode.Forbidden),
        };

        var result = await TranslateAccess.RefreshAsync(Client(handler));

        Assert.Equal(TranslateAccessState.Disabled, result.State);
        Assert.Equal(Loc.T("This ERP account cannot use translation."), result.Message);
        Assert.True(TranslateAccess.IsBlocked);
    }

    [Fact]
    public async Task RefreshAsync_TransientFailures_KeepKnownEnabledStateAndReportMessage()
    {
        using var scope = new Scope();
        var payload = new TranslateEnginesPayload("bing",
            [new TranslateEngineInfo("bing", "Bing", true, "")], []);
        TranslateAccess.Adopt(payload);

        var handler = new FakeHandler
        {
            Respond = _ => new HttpResponseMessage(HttpStatusCode.InternalServerError),
        };
        var result = await TranslateAccess.RefreshAsync(Client(handler));
        Assert.Equal(TranslateAccessState.Unknown, result.State);
        Assert.Equal(Loc.F("The translation service returned HTTP {0}.", 500), result.Message);
        Assert.Equal(TranslateAccessState.Enabled, TranslateAccess.State);
        Assert.Same(payload, TranslateAccess.Payload);
        Assert.True(TranslateAccess.IsAllowed);

        // Not signed in is also not an account refusal; the cached state stays.
        var notSignedIn = await TranslateAccess.RefreshAsync(Client(handler, token: null));
        Assert.Equal(TranslateAccessState.Unknown, notSignedIn.State);
        Assert.Equal(TranslateAccessState.Enabled, TranslateAccess.State);
        Assert.Same(payload, TranslateAccess.Payload);
    }

    [Fact]
    public async Task RefreshAsync_TimeoutOrTransportFailure_ReportsVerificationMessage()
    {
        using var scope = new Scope();
        var timeout = new ThrowingHandler(() => new OperationCanceledException());
        var timeoutResult = await TranslateAccess.RefreshAsync(
            new ErpTranslateClient(new HttpClient(timeout), "https://erp.test/", () => "tok", (_, _) => Task.FromResult<string?>(null)));
        Assert.Equal(TranslateAccessState.Unknown, timeoutResult.State);
        Assert.Equal(Loc.T("Could not verify the translation service. Check the network connection and try again."),
            timeoutResult.Message);
        Assert.Equal(TranslateAccessState.Unknown, TranslateAccess.State);
        Assert.True(TranslateAccess.IsAllowed);

        var network = new ThrowingHandler(() => new HttpRequestException("offline"));
        var networkResult = await TranslateAccess.RefreshAsync(
            new ErpTranslateClient(new HttpClient(network), "https://erp.test/", () => "tok", (_, _) => Task.FromResult<string?>(null)));
        Assert.Equal(TranslateAccessState.Unknown, networkResult.State);
        Assert.Equal(Loc.T("Could not verify the translation service. Check the network connection and try again."),
            networkResult.Message);
    }

    [Fact]
    public async Task StaleRefresh_IsDroppedAfterReset()
    {
        using var scope = new Scope();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new WaitingHandler(entered, release);

        var pending = TranslateAccess.RefreshAsync(
            new ErpTranslateClient(new HttpClient(handler), "https://erp.test/", () => "tok", (_, _) => Task.FromResult<string?>(null)));
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        TranslateAccess.Reset();
        release.SetResult(Json(HttpStatusCode.OK,
            """{"default":"bing","engines":[{"id":"bing","name":"Bing","available":true,"reason":""}],"targets":[]}"""));

        var result = await pending.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(TranslateAccessState.Unknown, result.State);
        Assert.Equal(TranslateAccessState.Unknown, TranslateAccess.State);
        Assert.Null(TranslateAccess.Payload);
        Assert.Empty(TranslateAccess.AvailableEngines);
    }

    [Fact]
    public void NoteException_RefusalDisablesAndOtherErrorsDoNot()
    {
        using var scope = new Scope();
        TranslateAccess.Adopt(new TranslateEnginesPayload("bing",
            [new TranslateEngineInfo("bing", "Bing", true, "")], []));

        TranslateAccess.NoteException(new TranslateApiException("engine_unavailable", "missing key"));
        Assert.Equal(TranslateAccessState.Enabled, TranslateAccess.State);
        Assert.Single(TranslateAccess.AvailableEngines);

        TranslateAccess.NoteException(new TranslateApiException("translate_disabled", "off"));
        Assert.Equal(TranslateAccessState.Disabled, TranslateAccess.State);
        Assert.True(TranslateAccess.IsBlocked);
        Assert.Null(TranslateAccess.Payload);
        Assert.Empty(TranslateAccess.AvailableEngines);

        TranslateAccess.Reset();
        Assert.Equal(TranslateAccessState.Unknown, TranslateAccess.State);
        Assert.True(TranslateAccess.IsAllowed);
        Assert.Null(TranslateAccess.Payload);
    }

    [Fact]
    public async Task RefusalMessageAsync_AllowsWhenNotBlocked_AndRechecksCachedRefusal()
    {
        using var scope = new Scope();
        var handler = new FakeHandler
        {
            Respond = _ => Json(HttpStatusCode.OK,
                """{"default":"bing","engines":[{"id":"bing","name":"Bing","available":true,"reason":""}],"targets":[]}"""),
        };
        TranslateAccess.ClientFactory = () => Client(handler);

        Assert.Equal("", await TranslateAccess.RefusalMessageAsync());
        Assert.Empty(handler.Calls);

        TranslateAccess.NoteException(new TranslateApiException("translate_disabled", "该账号未开通翻译服务"));
        Assert.True(TranslateAccess.IsBlocked);

        Assert.Equal("", await TranslateAccess.RefusalMessageAsync());
        Assert.Single(handler.Calls);
        Assert.Equal(TranslateAccessState.Enabled, TranslateAccess.State);
    }

    [Fact]
    public async Task RefusalMessageAsync_KeepsRefusalWhenServerRefusesOrCannotBeReached()
    {
        using var scope = new Scope();
        var handler = new FakeHandler
        {
            Respond = _ => Json(HttpStatusCode.Forbidden,
                """{"error":{"code":"translate_disabled","message":"该账号未开通翻译服务"}}"""),
        };
        TranslateAccess.ClientFactory = () => Client(handler);
        TranslateAccess.NoteException(new TranslateApiException("translate_disabled", "off"));

        Assert.Equal(TranslateAccess.DisabledMessage, await TranslateAccess.RefusalMessageAsync());
        Assert.True(TranslateAccess.IsBlocked);

        var offline = new ThrowingHandler(() => new HttpRequestException("offline"));
        TranslateAccess.ClientFactory = () => new ErpTranslateClient(
            new HttpClient(offline), "https://erp.test/", () => "tok", (_, _) => Task.FromResult<string?>(null));
        Assert.Equal(Loc.T("Could not verify the translation service. Check the network connection and try again."),
            await TranslateAccess.RefusalMessageAsync());
        Assert.True(TranslateAccess.IsBlocked);
    }

    [Fact]
    public void ResolveEngine_PrefersGrantedSavedEngineThenDefaultThenFirstAvailable()
    {
        using var scope = new Scope();
        var payload = new TranslateEnginesPayload("bing",
            [
                new TranslateEngineInfo("bing", "Bing", true, ""),
                new TranslateEngineInfo("microsoft", "Microsoft", false, "off"),
                new TranslateEngineInfo("custom", "Custom", true, ""),
            ],
            []);

        Assert.Equal("custom", TranslateAccess.ResolveEngine(" CUSTOM ", payload));
        Assert.Equal("bing", TranslateAccess.ResolveEngine("", payload));
        Assert.Equal("bing", TranslateAccess.ResolveEngine("bing", payload));
        Assert.Equal("bing", TranslateAccess.ResolveEngine("microsoft", payload));
        Assert.Equal("bing", TranslateAccess.ResolveEngine(null, payload));
        Assert.Equal("bing", TranslateAccess.ResolveEngine(" MistEry ", payload));

        var onlyUnavailable = new TranslateEnginesPayload("doubao",
            [new TranslateEngineInfo("doubao", "Doubao", false, "")], []);
        Assert.Equal("custom", TranslateAccess.ResolveEngine("Custom", onlyUnavailable));
        Assert.Equal("", TranslateAccess.ResolveEngine("", onlyUnavailable));
    }

    [Fact]
    public void RefreshSync_UsesClientFactoryAndReturnsResult()
    {
        using var scope = new Scope();
        var handler = new FakeHandler
        {
            Respond = _ => Json(HttpStatusCode.OK,
                """{"default":"bing","engines":[{"id":"bing","name":"Bing","available":true,"reason":""}],"targets":[]}"""),
        };
        TranslateAccess.ClientFactory = () => Client(handler);

        var result = TranslateAccess.RefreshSync();

        Assert.Equal(TranslateAccessState.Enabled, result.State);
        Assert.Equal("bing", Assert.Single(TranslateAccess.AvailableEngines).Id);
        Assert.Single(handler.Calls);
    }

    private sealed class ThrowingHandler : HttpMessageHandler
    {
        private readonly Func<Exception> _error;

        public ThrowingHandler(Func<Exception> error) => _error = error;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromException<HttpResponseMessage>(_error());
    }

    private sealed class WaitingHandler : HttpMessageHandler
    {
        private readonly TaskCompletionSource _entered;
        private readonly TaskCompletionSource<HttpResponseMessage> _release;

        public WaitingHandler(TaskCompletionSource entered, TaskCompletionSource<HttpResponseMessage> release)
        {
            _entered = entered;
            _release = release;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            _entered.TrySetResult();
            return _release.Task;
        }
    }
}
