using System.Net;
using System.Net.Http;
using System.Text;
using BkCad.App.Translate;
using BkCad.Editor;

namespace BkCad.PdfUi.Tests;

public sealed class DimensionAccessTests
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

    private sealed class ThrowingHandler : HttpMessageHandler
    {
        private readonly Func<Exception> _error;

        public ThrowingHandler(Func<Exception> error) => _error = error;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromException<HttpResponseMessage>(_error());
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string json) => new(status)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json"),
    };

    private static ErpTranslateClient Client(HttpMessageHandler handler, string? token = "tok-1") =>
        new(new HttpClient(handler), "https://erp.test/", () => token, (_, _) => Task.FromResult<string?>(null));

    private sealed class Scope : IDisposable
    {
        private readonly Lang _oldLang;
        private readonly Func<ErpTranslateClient> _oldFactory;

        public Scope()
        {
            _oldLang = Loc.Current;
            _oldFactory = DimensionAccess.ClientFactory;
            Loc.Set(Lang.En);
        }

        public void Dispose()
        {
            DimensionAccess.ClientFactory = _oldFactory;
            Loc.Set(_oldLang);
        }
    }

    [Fact]
    public async Task RefusalMessageAsync_Allowed_ReturnsEmptyAndCallsDimensionAccessEndpoint()
    {
        using var scope = new Scope();
        var handler = new FakeHandler
        {
            Respond = _ => Json(HttpStatusCode.OK, """{"enabled":true}"""),
        };
        DimensionAccess.ClientFactory = () => Client(handler);

        Assert.Equal("", await DimensionAccess.RefusalMessageAsync());

        var call = Assert.Single(handler.Calls);
        Assert.Equal("GET", call.Method);
        Assert.Equal("/BkCad/Get/DimensionAccess", call.Path);
        Assert.Equal("Bearer tok-1", call.Authorization);
        Assert.False(call.HasClientVersion);
    }

    [Fact]
    public async Task RefusalMessageAsync_Disabled_ReturnsServerMessage()
    {
        using var scope = new Scope();
        var handler = new FakeHandler
        {
            Respond = _ => Json(HttpStatusCode.Forbidden,
                """{"error":{"code":"dimension_disabled","message":"该账号未开通尺寸识别服务，请联系管理员在「尺寸识别」中开通。"}}"""),
        };
        DimensionAccess.ClientFactory = () => Client(handler);

        Assert.Equal("该账号未开通尺寸识别服务，请联系管理员在「尺寸识别」中开通。",
            await DimensionAccess.RefusalMessageAsync());
    }

    [Fact]
    public async Task RefusalMessageAsync_NotSignedIn_ReturnsSignInMessageWithoutNetwork()
    {
        using var scope = new Scope();
        var handler = new FakeHandler();
        DimensionAccess.ClientFactory = () => Client(handler, token: null);

        Assert.Equal(Loc.T("Sign in to the ERP workspace first to use dimension recognition."),
            await DimensionAccess.RefusalMessageAsync());
        Assert.Empty(handler.Calls);
    }

    [Fact]
    public async Task RefusalMessageAsync_Offline_ReturnsVerifyHint()
    {
        using var scope = new Scope();
        var offline = new ThrowingHandler(() => new HttpRequestException("offline"));
        DimensionAccess.ClientFactory = () => Client(offline);

        Assert.Equal(
            Loc.T("Could not verify dimension recognition access. Check the network connection and try again."),
            await DimensionAccess.RefusalMessageAsync());
    }
}
